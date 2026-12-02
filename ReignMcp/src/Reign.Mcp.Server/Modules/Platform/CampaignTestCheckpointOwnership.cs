using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reign.Mcp.Server;

public sealed record CampaignCheckpointAttempt(string Id, string RunId, string CampaignId,
    string TimelineId, string BaselineSaveName, string SaveName, string SourceSaveName,
    string SourcePointId, string GameInstanceId, string PreviousDestinationPointId,
    string PreviousDestinationSha256, string StartedUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PartyAgencyCheckpointStage? PartyAgencyStage { get; init; }
}

public sealed record PartyAgencyCheckpointStage(string CertificationRunId, string CaseId,
    string Variant, string LiveRunId, string CommandId, string ReceiptId, string GameInstanceId,
    string ExecutionLeaseId, int RetryGeneration, PartyAgencyCheckpointAgreement Agreement);

public sealed record PartyAgencyCheckpointAgreement(string AgreementId, int AgreementRevision,
    string HeroId, string OriginalClanId, string OriginalKingdomId, string SourcePartyId, string Phase);

public sealed record CampaignCheckpointReceipt(CampaignCheckpointAttempt Attempt, string SavePointId,
    string Sha256, string CompletedUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CampaignRegisteredPointEvidence? RegisteredPointEvidence { get; init; }
}

public sealed record CampaignRegisteredPointEvidence(string Schema, string CampaignId, string TimelineId,
    string SavePointId, long NativeSaveSequence, long WorldHistorySequence, string NativeHistoryHeadEventId);

internal static class CampaignTestCheckpointOwnership
{
    internal static bool SameName(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal static void RequireDistinctBaseline(string baseline, string destination)
    {
        if (SameName(baseline, destination))
            throw new InvalidOperationException("A campaign-test checkpoint cannot use the protected baseline name.");
    }

    internal static void RequireResolved(CampaignTestState state)
    {
        if (state.PendingCheckpoint is { } pending)
            throw new InvalidOperationException(
                $"Checkpoint attempt {pending.Id} for {pending.SaveName} has no conclusive receipt. " +
                "Preserve both saves and inspect the campaign-test report. This enrollment cannot authorize another mutation.");
    }

    internal static CampaignCheckpointReceipt? Find(CampaignTestState state, string name)
    {
        if (string.IsNullOrWhiteSpace(state.SavePrefix)
            || !name.StartsWith(state.SavePrefix + "_", StringComparison.OrdinalIgnoreCase)
            || SameName(name, state.BaselineSaveName)
            || !state.Checkpoints.Any(checkpoint => SameName(checkpoint, name)))
            return null;

        return state.CheckpointReceipts.SingleOrDefault(receipt =>
            receipt.Attempt.RunId == state.RunId && receipt.Attempt.CampaignId == state.CampaignId
            && receipt.Attempt.TimelineId == state.TimelineId
            && SameName(receipt.Attempt.BaselineSaveName, state.BaselineSaveName)
            && SameName(receipt.Attempt.SaveName, name)
            && Guid.TryParseExact(receipt.Attempt.Id, "N", out _)
            && Guid.TryParseExact(receipt.SavePointId, "N", out _)
            && receipt.Sha256.Length == 64 && receipt.Sha256.All(char.IsAsciiHexDigit));
    }

    internal static void ReservePartyAgencyStageReceipt(CampaignTestState state, CampaignCheckpointAttempt attempt)
    {
        if (attempt.PartyAgencyStage is not { } stage) return;
        if (!SameName(attempt.SaveName, state.CurrentSaveName)
            || !SameName(attempt.SourceSaveName, state.CurrentSaveName)
            || string.IsNullOrWhiteSpace(stage.GameInstanceId)
            || stage.GameInstanceId != attempt.GameInstanceId)
            throw new InvalidOperationException("The Party Agency stage did not run in the native instance of the loaded run-owned Current checkpoint.");
        if (string.IsNullOrWhiteSpace(stage.ReceiptId) || !state.PartyAgencyCheckpointStageReceiptIds.Add(stage.ReceiptId))
            throw new InvalidOperationException("The Party Agency stage receipt is missing or already bound to a checkpoint attempt.");
    }

    internal static void RequireVacant(string name, string? nativeHash, bool registered)
    {
        if (nativeHash is not null || registered)
            throw new InvalidOperationException(UnownedDestinationMessage(name));
    }

    private static string UnownedDestinationMessage(string name) =>
        $"The checkpoint destination {name} already exists without a current run-owned receipt. Preserve it and choose a different run id.";

    internal static CampaignCheckpointReceipt ReadCompletion(CampaignCheckpointAttempt attempt, ControllerCall call)
    {
        if (!call.Ok || call.Data is not { ValueKind: JsonValueKind.Object } result || !IsTrue(result, "ok")
            || !IsTrue(result, "postSaveRuntimeQuiesced")
            || !TryObject(result, "save", out var save) || !IsTrue(save, "ok"))
            throw new InvalidOperationException("The checkpoint controller did not confirm a completed, quiesced save.");
        return ReadNativeCompletion(attempt, save);
    }

    internal static CampaignCheckpointReceipt ReadNativeCompletion(CampaignCheckpointAttempt attempt, JsonElement save)
    {
        if (!SameName(Text(save, "saveName"), attempt.SaveName)
            || !save.TryGetProperty("nativeSave", out var native) || native.ValueKind != JsonValueKind.Object
            || !IsTrue(native, "succeeded") || !SameName(Text(native, "saveName"), attempt.SaveName)
            || !save.TryGetProperty("saveFinalization", out var final) || final.ValueKind != JsonValueKind.Object
            || !IsTrue(final, "succeeded") || !SameName(Text(final, "completedSaveName"), attempt.SaveName)
            || !save.TryGetProperty("checkpointOwnership", out JsonElement ownership)
            || ownership.ValueKind != JsonValueKind.Object
            || Text(ownership, "id") != attempt.Id || Text(ownership, "runId") != attempt.RunId
            || Text(ownership, "gameInstanceId") != attempt.GameInstanceId
            || !SameName(Text(ownership, "saveName"), attempt.SaveName))
            throw new InvalidOperationException("The controller did not return a successful native receipt for this exact checkpoint attempt.");

        if (attempt.PartyAgencyStage is { } stage
            && (!ownership.TryGetProperty("partyAgencyStage", out var nativeStage)
                || !JsonElement.DeepEquals(nativeStage, JsonSerializer.SerializeToElement(stage, JsonSerializerOptions.Web))))
            throw new InvalidOperationException("The native checkpoint receipt did not echo the exact Party Agency stage and agreement.");

        string pointId = Text(ownership, "savePointId");
        string sha256 = Text(ownership, "sha256");
        if (!Guid.TryParseExact(pointId, "N", out _) || pointId == attempt.SourcePointId
            || pointId == attempt.PreviousDestinationPointId
            || sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("The checkpoint receipt did not identify newly committed native bytes and a new Save Sync point.");

        return new CampaignCheckpointReceipt(attempt, pointId, sha256, DateTime.UtcNow.ToString("O"));
    }

    internal static CampaignRegisteredPointEvidence? ReadNativeRegisteredPoint(CampaignCheckpointReceipt receipt, JsonElement save)
    {
        var attempt = receipt.Attempt;
        if (!TryObject(save, "nativeSave", out var native)
            || !TryObject(save, "checkpointOwnership", out var ownership)
            || !TryObject(ownership, "nativeRegisteredPoint", out var observed)
            || Text(observed, "schema") != "reign-campaign-test-native-registered-point-v1"
            || Text(observed, "campaignId") != attempt.CampaignId || Text(observed, "timelineId") != attempt.TimelineId
            || Text(observed, "savePointId") != receipt.SavePointId
            || !TryInt64(observed, "nativeSaveSequence", out long sequence) || sequence <= 0
            || !TryInt64(native, "sequence", out long started) || started != sequence
            || !TryInt64(native, "completedSequence", out long completed) || completed != sequence
            || !TryInt64(observed, "worldHistorySequence", out long history) || history < 0
            || !observed.TryGetProperty("nativeHistoryHeadEventId", out var headValue)
            || headValue.ValueKind != JsonValueKind.String)
            return null;

        string head = headValue.GetString()!;
        if (!ValidHistoryHead(history, head))
            return null;

        return new CampaignRegisteredPointEvidence("reign-campaign-test-registered-point-evidence-v1",
            attempt.CampaignId, attempt.TimelineId, receipt.SavePointId, sequence, history, head);
    }

    private static bool ValidHistoryHead(long sequence, string? head) =>
        sequence >= 0 && head is not null && head == head.Trim() && !head.Any(char.IsControl)
        && (sequence == 0) == (head.Length == 0);

    internal static bool HasNativeRegisteredPoint(CampaignCheckpointReceipt receipt) =>
        receipt.RegisteredPointEvidence is { Schema: "reign-campaign-test-registered-point-evidence-v1" } observed
        && observed.CampaignId == receipt.Attempt.CampaignId && observed.TimelineId == receipt.Attempt.TimelineId
        && observed.SavePointId == receipt.SavePointId && Guid.TryParseExact(observed.SavePointId, "N", out _)
        && receipt.Sha256 is { Length: 64 } && receipt.Sha256.All(char.IsAsciiHexDigit)
        && observed.NativeSaveSequence > 0 && ValidHistoryHead(observed.WorldHistorySequence, observed.NativeHistoryHeadEventId);

    internal static bool MatchesRegisteredHistory(CampaignCheckpointReceipt receipt, JsonElement point, string ledgerCampaign) =>
        HasNativeRegisteredPoint(receipt) && ledgerCampaign == receipt.Attempt.CampaignId
        && Text(point, "timelineId") == receipt.Attempt.TimelineId && Text(point, "savePointId") == receipt.SavePointId
        && TryInt64(point, "worldHistorySequence", out long sequence) && sequence == receipt.RegisteredPointEvidence!.WorldHistorySequence;

    internal static (CampaignCheckpointAttempt Attempt, JsonElement Controller, DateTimeOffset RecordedUtc)
        ReadCompletedCheckpointIntent(CampaignTestState state)
    {
        var attempt = state.PendingCheckpoint;
        var prior = Find(state, state.CurrentSaveName);
        if (!state.Armed || state.Status != "checkpoint_uncertain" || attempt is null || prior is null
            || !Guid.TryParseExact(attempt.Id, "N", out _) || attempt.PartyAgencyStage is not null
            || attempt.RunId != state.RunId || attempt.CampaignId != state.CampaignId || attempt.TimelineId != state.TimelineId
            || attempt.BaselineSaveName != state.BaselineSaveName || state.CurrentSaveName != state.SavePrefix + "_Current"
            || attempt.SaveName != state.CurrentSaveName || attempt.SourceSaveName != state.CurrentSaveName
            || attempt.SourcePointId != prior.SavePointId || attempt.PreviousDestinationPointId != prior.SavePointId
            || !SameName(attempt.PreviousDestinationSha256, prior.Sha256) || string.IsNullOrWhiteSpace(attempt.GameInstanceId)
            || state.Events.Count < 2 || state.Events[^2].Operation != "checkpoint_intent"
            || state.Events[^1].Operation != "checkpoint_uncertain")
            throw new InvalidOperationException("Recovery requires the unresolved ordinary overwrite of this armed Current checkpoint.");

        var intent = JsonSerializer.SerializeToElement(state.Events[^2].Evidence, JsonSerializerOptions.Web);
        var controller = JsonSerializer.SerializeToElement(state.Events[^1].Evidence, JsonSerializerOptions.Web);
        if (!JsonElement.DeepEquals(intent, JsonSerializer.SerializeToElement(attempt, JsonSerializerOptions.Web))
            || !IsTrue(controller, "ok") || !controller.TryGetProperty("timedOut", out var timedOut) || timedOut.ValueKind != JsonValueKind.False
            || Text(controller, "status") != "completed" || Text(controller, "activeSaveName") != attempt.SaveName
            || !controller.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.String || error.GetString() != ""
            || !IsCompletedRegistrationReadbackFailure(state.Events[^1], controller, attempt)
            || !DateTimeOffset.TryParse(attempt.StartedUtc, out var started) || !DateTimeOffset.TryParse(state.Events[^2].Utc, out var intended)
            || !DateTimeOffset.TryParse(state.Events[^1].Utc, out var recorded) || started > intended || intended > recorded)
            throw new InvalidOperationException("The durable intent and its completed, quiesced controller result must identify the same save in order.");
        return (attempt, controller, recorded);
    }

    private static bool IsCompletedRegistrationReadbackFailure(CampaignTestEvent outcome, JsonElement controller,
        CampaignCheckpointAttempt attempt)
    {
        if (controller.TryGetProperty("checkpointFailureStage", out _))
            return Text(controller, "checkpointFailureStage") == "registration_readback"
                && Text(controller, "checkpointAttemptId") == attempt.Id && IsTrue(controller, "postSaveRuntimeQuiesced")
                && Guid.TryParseExact(Text(controller, "completedSavePointId"), "N", out _)
                && Text(controller, "completedNativeSha256") is { Length: 64 } sha && sha.All(char.IsAsciiHexDigit);
        // The legacy finish path could emit this exact occupancy rejection only after
        // ReadCompletion accepted post-save quiescence and VerifyBytes matched the native file.
        return outcome.Message == UnownedDestinationMessage(attempt.SaveName)
            && !controller.TryGetProperty("checkpointAttemptId", out _);
    }

    internal static JsonElement ReadCompletedCheckpointReport(CampaignCheckpointAttempt attempt, string liveRunId,
        ApiEnvelope report, JsonElement controller, DateTimeOffset recordedUtc)
    {
        if (!report.Ok || report.Data is not { ValueKind: JsonValueKind.Object } run)
            throw new InvalidOperationException("The completed native checkpoint report is unavailable.");
        var command = ReadSingleCompletedCommand(run, liveRunId, attempt, "individual_chat", "save_checkpoint");
        var save = command.GetProperty("result");
        if (!TryObject(command, "checkpointOwnership", out var authorization)
            || !JsonElement.DeepEquals(authorization, JsonSerializer.SerializeToElement(attempt, JsonSerializerOptions.Web))
            || Text(command, "saveName") != attempt.SaveName || Text(save, "saveName") != attempt.SaveName
            || !TryObject(save, "checkpointOwnership", out var ownership) || ownership.TryGetProperty("partyAgencyStage", out _)
            || (controller.TryGetProperty("checkpointFailureStage", out _)
                && (Text(ownership, "savePointId") != Text(controller, "completedSavePointId")
                    || !string.Equals(Text(ownership, "sha256"), Text(controller, "completedNativeSha256"), StringComparison.OrdinalIgnoreCase)))
            || Text(save, "gameInstanceId") != attempt.GameInstanceId || Text(save, "timelineId") != attempt.TimelineId
            || !IsTrue(save, "saveSyncAligned") || !TryObject(save, "saveFinalization", out var final)
            || !TryInt64(final, "inFlight", out var inFlight) || inFlight != 0 || Text(final, "requestedSaveName") != attempt.SaveName
            || !TryObject(save, "nativeSave", out var native) || Text(native, "stage") != "native_save_completed"
            || !TryWorldDay(save, out var savedDay)
            || !double.TryParse(Text(controller, "worldDay"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var controllerDay) || controllerDay != savedDay
            || !DateTimeOffset.TryParse(attempt.StartedUtc, out var intended)
            || !DateTimeOffset.TryParse(Text(run, "startedUtc"), out var started)
            || !DateTimeOffset.TryParse(Text(command, "completedUtc"), out var completed)
            || !DateTimeOffset.TryParse(Text(run, "completedUtc"), out var finished)
            || intended > started || started > completed || completed > finished || finished > recordedUtc)
            throw new InvalidOperationException("The completed native save report does not match the durable authorization and controller result.");
        return save;
    }

    internal static void RequireCompletedCheckpointSnapshot(CampaignCheckpointReceipt receipt, JsonElement saved,
        ControllerCall snapshot)
    {
        if (!snapshot.Ok || snapshot.Data is not { ValueKind: JsonValueKind.Object } run)
            throw new InvalidOperationException("Checkpoint recovery requires a fresh native snapshot.");
        var attempt = receipt.Attempt;
        var command = ReadSingleCompletedCommand(run, Text(run, "runId"), attempt, "passive_world", "world_snapshot");
        var current = command.GetProperty("result");
        if (Text(current, "campaignId") != attempt.CampaignId || Text(current, "timelineId") != attempt.TimelineId
            || Text(current, "checkpointGameInstanceId") != attempt.GameInstanceId || Text(current, "checkpointSavePointId") != receipt.SavePointId
            || Text(current, "activeSaveName") != attempt.SaveName || Text(current, "timeMode") != "Stop"
            || !IsTrue(current, "safeSettlement") || !IsTrue(current, "saveSyncReady")
            || !current.TryGetProperty("saveSyncAlignmentPending", out var aligning) || aligning.ValueKind != JsonValueKind.False
            || !TryWorldDay(current, out var day) || !TryWorldDay(saved, out var savedDay) || day != savedDay)
            throw new InvalidOperationException("The paused, aligned native campaign is no longer at the completed checkpoint.");
    }

    private static bool TryWorldDay(JsonElement data, out double day)
    {
        day = default;
        return data.TryGetProperty("worldDay", out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out day) && double.IsFinite(day) && day >= 0;
    }

    private static JsonElement ReadSingleCompletedCommand(JsonElement run, string runId, CampaignCheckpointAttempt attempt,
        string mode, string operation)
    {
        if (string.IsNullOrWhiteSpace(runId) || Text(run, "runId") != runId || !IsTrue(run, "ok") || !IsTrue(run, "found")
            || Text(run, "campaignId") != attempt.CampaignId || Text(run, "gameInstanceId") != attempt.GameInstanceId
            || Text(run, "mode") != mode || Text(run, "presentation") != "headless" || Text(run, "effects") != "guarded"
            || Text(run, "status") != "completed" || !TryInt64(run, "commandCount", out var count) || count != 1
            || !TryInt64(run, "completedCommands", out var completed) || completed != 1
            || !TryInt64(run, "failedCommands", out var failed) || failed != 0
            || !run.TryGetProperty("failures", out var failures) || failures.ValueKind != JsonValueKind.Array || failures.GetArrayLength() != 0
            || !run.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array || commands.GetArrayLength() != 1)
            throw new InvalidOperationException($"Recovery requires a single completed {operation} in the exact native run.");
        var command = commands[0];
        if (Text(command, "runId") != runId || string.IsNullOrWhiteSpace(Text(command, "commandId"))
            || Text(command, "campaignId") != attempt.CampaignId || Text(command, "gameInstanceId") != attempt.GameInstanceId
            || Text(command, "mode") != mode || Text(command, "presentation") != "headless" || Text(command, "effects") != "guarded"
            || Text(command, "operation") != operation || Text(command, "status") != "completed" || !TryObject(command, "result", out _))
            throw new InvalidOperationException($"The native {operation} command does not identify the completed run.");
        return command;
    }

    private static bool TryObject(JsonElement item, string key, out JsonElement child)
    {
        child = default;
        return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out child)
            && child.ValueKind == JsonValueKind.Object;
    }

    private static bool TryInt64(JsonElement item, string key, out long number)
    {
        number = default;
        return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number);
    }

    internal static string ReadRestartedGameInstance(CampaignCheckpointReceipt checkpoint, JsonElement evidence)
    {
        string before = Text(evidence, "checkpointGameInstanceId");
        string after = Text(evidence, "reloadedGameInstanceId");
        if (Text(evidence, "restartEvidenceSchema") != "reign-campaign-checkpoint-restart-v1"
            || !SameName(Text(evidence, "saveName"), checkpoint.Attempt.SaveName)
            || Text(evidence, "savePointId") != checkpoint.SavePointId
            || Text(evidence, "checkpointAttemptId") != checkpoint.Attempt.Id
            || !string.Equals(Text(evidence, "checkpointSha256"), checkpoint.Sha256, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(before) || before != checkpoint.Attempt.GameInstanceId
            || string.IsNullOrWhiteSpace(after) || after == before)
            throw new InvalidOperationException("The recorded restart does not establish a different native load of this exact checkpoint.");
        return after;
    }

    // This binds a read-only witness across the diagnostic and structured commands.
    // It is not authority for an action or evidence that a restart occurred.
    internal static JsonElement ReadPausedActionDiagnosticOwner(CampaignTestState state, CampaignCheckpointReceipt checkpoint,
        ControllerCall snapshot)
    {
        if (!state.Armed || state.PendingCheckpoint is not null || Find(state, state.CurrentSaveName) != checkpoint
            || state.CurrentSaveName != state.SavePrefix + "_Current" || SameName(state.CurrentSaveName, state.BaselineSaveName)
            || !snapshot.Ok || snapshot.Data is not { ValueKind: JsonValueKind.Object } run || !IsTrue(run, "found")
            || Text(run, "campaignId") != state.CampaignId || Text(run, "mode") != "passive_world"
            || Text(run, "status") != "completed"
            || !run.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array
            || commands.GetArrayLength() != 1 || commands[0].ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The exact Current diagnostic did not complete.");

        JsonElement command = commands[0];
        string runId = Text(run, "runId"), instance = Text(run, "gameInstanceId");
        if (runId.Length == 0 || instance.Length == 0 || Text(command, "runId") != runId
            || Text(command, "commandId").Length == 0 || Text(command, "campaignId") != state.CampaignId
            || Text(command, "gameInstanceId") != instance || Text(command, "operation") != "world_snapshot"
            || Text(command, "status") != "completed" || Text(command, "snapshotMode") != "post_arm_current_diagnostic"
            || !command.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
            || Text(result, "snapshotMode") != "post_arm_current_diagnostic"
            || Text(result, "campaignId") != state.CampaignId || Text(result, "timelineId") != state.TimelineId
            || Text(result, "activeSaveName") != state.CurrentSaveName || Text(result, "checkpointSavePointId") != checkpoint.SavePointId
            || Text(result, "checkpointGameInstanceId") != instance || Text(result, "timeMode") != "Stop"
            || !IsTrue(result, "saveSyncReady") || !result.TryGetProperty("saveSyncAlignmentPending", out var aligning)
            || aligning.ValueKind != JsonValueKind.False
            || !result.TryGetProperty("verifiedCurrentLoadObservation", out var current) || current.ValueKind != JsonValueKind.Object
            || Text(current, "schema") != "reign-native-verified-current-observation-v1"
            || Text(current, "campaignId") != state.CampaignId || Text(current, "timelineId") != state.TimelineId
            || Text(current, "saveName") != state.CurrentSaveName || Text(current, "savePointId") != checkpoint.SavePointId
            || Text(current, "gameInstanceId") != instance || Text(current, "loadResult") is not ("no_op" or "rolled_back")
            || !Uri.TryCreate(Text(current, "origin"), UriKind.Absolute, out var origin) || !origin.IsLoopback
            || origin.Scheme != Uri.UriSchemeHttp || origin.GetLeftPart(UriPartial.Authority) != Text(current, "origin")
            || !current.TryGetProperty("nativeProcessId", out var process) || process.ValueKind != JsonValueKind.Number
            || !process.TryGetInt32(out int processId) || processId < 1
            || !Guid.TryParseExact(Text(current, "clientProcessInstanceId"), "N", out _)
            || !current.TryGetProperty("coordinatorGeneration", out var generation) || generation.ValueKind != JsonValueKind.Number
            || !generation.TryGetInt32(out int coordinatorGeneration) || coordinatorGeneration < 1
            || !IsDigest(current, "loadSessionSha256") || !IsDigest(current, "restoreGenerationSha256"))
            throw new InvalidOperationException("The exact Current diagnostic lacks its idle, verified native load owner.");

        return current.Clone();

        static bool IsDigest(JsonElement owner, string key) => Text(owner, key) is { Length: 64 } text && text.All(char.IsAsciiHexDigit);
    }

    // Diagnostic observation only. Campaign mutations must never accept it as authorization.
    internal static object? ReadPostArmCurrentObservation(CampaignTestState state, CampaignCheckpointReceipt checkpoint,
        ControllerCall restart, ControllerCall snapshot, string beforeInstance, string afterInstance)
    {
        if (!state.Armed || state.PendingCheckpoint is not null || Find(state, state.CurrentSaveName) != checkpoint
            || state.CurrentSaveName != state.SavePrefix + "_Current" || SameName(state.CurrentSaveName, state.BaselineSaveName)
            || beforeInstance.Length == 0 || afterInstance.Length == 0 || beforeInstance == afterInstance
            || beforeInstance != checkpoint.Attempt.GameInstanceId || !snapshot.Ok
            || snapshot.Data is not { ValueKind: JsonValueKind.Object } run || !IsTrue(run, "found")
            || Text(run, "campaignId") != state.CampaignId || Text(run, "gameInstanceId") != afterInstance
            || Text(run, "mode") != "passive_world" || Text(run, "status") != "completed"
            || !run.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array
            || commands.GetArrayLength() != 1 || commands[0].ValueKind != JsonValueKind.Object)
            return null;

        JsonElement command = commands[0];
        string runId = Text(run, "runId"), commandId = Text(command, "commandId");
        if (runId.Length == 0 || commandId.Length == 0 || Text(command, "runId") != runId
            || Text(command, "campaignId") != state.CampaignId || Text(command, "gameInstanceId") != afterInstance
            || Text(command, "operation") != "world_snapshot" || Text(command, "status") != "completed"
            || Text(command, "snapshotMode") != "post_arm_current_diagnostic"
            || !command.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
            || Text(result, "campaignId") != state.CampaignId || Text(result, "timelineId") != state.TimelineId
            || Text(result, "activeSaveName") != state.CurrentSaveName || Text(result, "checkpointSavePointId") != checkpoint.SavePointId
            || Text(result, "checkpointGameInstanceId") != afterInstance || Text(result, "timeMode") != "Stop"
            || Text(result, "snapshotMode") != "post_arm_current_diagnostic"
            || !IsTrue(result, "saveSyncReady") || !result.TryGetProperty("saveSyncAlignmentPending", out var aligning)
            || aligning.ValueKind != JsonValueKind.False
            || !result.TryGetProperty("verifiedCurrentLoadObservation", out var current) || current.ValueKind != JsonValueKind.Object)
            return null;

        string origin = Text(current, "origin"), loadResult = Text(current, "loadResult");
        string loadSessionDigest = Text(current, "loadSessionSha256"), restoreDigest = Text(current, "restoreGenerationSha256");
        string processInstance = Text(current, "clientProcessInstanceId");
        if (!current.TryGetProperty("nativeProcessId", out var process) || process.ValueKind != JsonValueKind.Number
            || !process.TryGetInt32(out int nativeProcessId) || nativeProcessId < 1
            || !Guid.TryParseExact(processInstance, "N", out _)
            || !MatchesReadyRestartProcess(state, restart, afterInstance, nativeProcessId, processInstance)
            || Text(current, "schema") != "reign-native-verified-current-observation-v1"
            || Text(current, "campaignId") != state.CampaignId || Text(current, "timelineId") != state.TimelineId
            || Text(current, "saveName") != state.CurrentSaveName || Text(current, "savePointId") != checkpoint.SavePointId
            || Text(current, "gameInstanceId") != afterInstance || loadResult is not ("no_op" or "rolled_back")
            || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || !uri.IsLoopback || uri.Scheme != Uri.UriSchemeHttp
            || origin != uri.GetLeftPart(UriPartial.Authority)
            || loadSessionDigest.Length != 64 || !loadSessionDigest.All(char.IsAsciiHexDigit)
            || restoreDigest.Length != 64 || !restoreDigest.All(char.IsAsciiHexDigit)
            || !current.TryGetProperty("coordinatorGeneration", out var generation) || generation.ValueKind != JsonValueKind.Number
            || !generation.TryGetInt32(out int coordinatorGeneration) || coordinatorGeneration < 1)
            return null;

        return new
        {
            schema = "reign-campaign-post-arm-current-observation-v1", diagnosticOnly = true,
            enrollmentRunId = state.RunId, campaignId = state.CampaignId, timelineId = state.TimelineId,
            protectedBaselineSaveName = state.BaselineSaveName, saveName = state.CurrentSaveName,
            checkpointAttemptId = checkpoint.Attempt.Id, checkpointSha256 = checkpoint.Sha256,
            savePointId = checkpoint.SavePointId, checkpointGameInstanceId = beforeInstance, reloadedGameInstanceId = afterInstance,
            liveRunId = runId, liveCommandId = commandId, nativeProcessId,
            origin, loadResult, coordinatorGeneration, loadSessionSha256 = loadSessionDigest, restoreGenerationSha256 = restoreDigest
        };
    }

    private static bool MatchesReadyRestartProcess(CampaignTestState state, ControllerCall restart, string gameInstanceId,
        int nativeProcessId, string processInstance)
    {
        if (!restart.Ok || restart.Data is not { ValueKind: JsonValueKind.Object } response
            || Text(response, "status") != "restarted" || !IsTrue(response, "running")
            || Text(response, "saveName") != state.CurrentSaveName
            || !response.TryGetProperty("processIds", out var processes) || processes.ValueKind != JsonValueKind.Array
            || processes.GetArrayLength() is < 1 or > 16
            || !response.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.Object
            || !IsTrue(runtime, "ok") || !IsTrue(runtime, "gameOnline")
            || !runtime.TryGetProperty("runtime", out var heartbeat) || heartbeat.ValueKind != JsonValueKind.Object
            || Text(heartbeat, "campaignId") != state.CampaignId || Text(heartbeat, "gameInstanceId") != gameInstanceId
            || Text(heartbeat, "activeSaveName") != state.CurrentSaveName
            || !heartbeat.TryGetProperty("saveSync", out var sync) || sync.ValueKind != JsonValueKind.Object
            || !IsTrue(sync, "ready") || !sync.TryGetProperty("alignmentPending", out var pending)
            || pending.ValueKind != JsonValueKind.False || Text(sync, "timelineId") != state.TimelineId
            || !heartbeat.TryGetProperty("executionIdentity", out var identity) || identity.ValueKind != JsonValueKind.Object
            || Text(identity, "clientProcessInstanceId") != processInstance)
            return false;

        var seen = new HashSet<int>();
        foreach (var candidate in processes.EnumerateArray())
            if (candidate.ValueKind != JsonValueKind.Number || !candidate.TryGetInt32(out int pid) || pid < 1 || !seen.Add(pid))
                return false;
        return seen.Contains(nativeProcessId);
    }

    internal static string? NativeHash(string name, string? saveDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64
            || name.Any(character => !char.IsLetterOrDigit(character) && character is not '_' and not '-' and not ' '))
            throw new InvalidOperationException("A valid native save name is required to check checkpoint bytes.");

        string directory = saveDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "Game Saves");
        string path = Path.Combine(directory, name + ".sav");
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("A linked native save cannot prove campaign-test ownership.");
            return Convert.ToHexString(SHA256.HashData(input));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal static void VerifyBytes(CampaignCheckpointReceipt receipt, string? actualHash)
    {
        if (!string.Equals(receipt.Sha256, actualHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"The native bytes for {receipt.Attempt.SaveName} are missing or differ from the run-owned checkpoint receipt.");
    }

    internal static bool IsTrue(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    internal static string Text(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
