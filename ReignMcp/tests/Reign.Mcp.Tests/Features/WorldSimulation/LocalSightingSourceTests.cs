namespace Reign.Mcp.Tests.Features.WorldSimulation;

public sealed class LocalSightingSourceTests
{
    private static string Client(string path) => File.ReadAllText(Path.Combine(TestOptions.FindWorkspace(),
        "Reign", "src", "Modules", path));

    [Fact]
    public void PickedActionBypassesLegacyArrivalsAndDirectPreview()
    {
        string context = Client("Platform/Integration/ReignServerClient.ContextBundles.cs");
        string direct = Client("Platform/Integration/ReignServerClient.Conversations.cs");
        Assert.DoesNotContain("Whereabouts.Attach", context, StringComparison.Ordinal);
        Assert.Contains("payload == null || ReignLocalSightings.IsInquiry(payload)", context, StringComparison.Ordinal);
        Assert.Contains("!ReignLocalSightings.IsInquiry(payload)", direct, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleSpeakerAndProgressiveGroupCaptureAndAcceptAtTheirOwnBoundaries()
    {
        string single = Client("Characters/Integration/ReignWandererClient.cs");
        string group = Client("WorldSimulation/Integration/ReignSocialEventClient.cs");
        Assert.Contains("ReignLocalSightings.Capture(payload, hero, requestOwner, socialAttendance)", single, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Capture(built, speaker, owned,", group, StringComparison.Ordinal);
        Assert.Contains("session.Record.GetPresentAttendees().Contains(speaker)", group, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.PruneStale(request)", group, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Accepted(request, heroId, row)", group, StringComparison.Ordinal);
        Assert.Contains("originalFence.IsCurrent() && RequestOwnerCurrent(requestOwner)", single, StringComparison.Ordinal);
        Assert.Contains("participantRequests.OfType<JObject>().All(ReignLocalSightings.IsCurrentSample)", group, StringComparison.Ordinal);
        Assert.Contains("if (ReignLocalSightings.TranscriptOnly(response)) return;", single, StringComparison.Ordinal);
        Assert.Contains("if (!transcriptOnly && speaker != null)", group, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeSamplingRequiresDualBoundedRoutesAndRealCustody()
    {
        string capture = Client("Dialogue/Integration/ReignLocalSightings.cs");
        string geometry = Client("Dialogue/Integration/ReignLocalSightingGeometry.cs");
        Assert.Contains("Geometry.TryDistance(playerAnchor, targetAnchor, distance", capture, StringComparison.Ordinal);
        Assert.Contains("Geometry.TryDistance(speakerAnchor, targetAnchor, distance", capture, StringComparison.Ordinal);
        Assert.Contains("PlayerEncounter.EncounteredParty == witness.Carrier", capture, StringComparison.Ordinal);
        Assert.Contains("VisibleFrom(mission, observer, subject)", capture, StringComparison.Ordinal);
        Assert.Contains("GetPathDistanceBetweenAIFaces", geometry, StringComparison.Ordinal);
        Assert.Contains("holder.PrisonRoster.GetTroopCount(hero.CharacterObject) != 1", geometry, StringComparison.Ordinal);
        Assert.Contains("party.AttachedTo != leader", geometry, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyPickerAttachmentsPassTheCapabilityAndPreviewGates()
    {
        string capture = Client("Dialogue/Integration/ReignLocalSightings.cs");
        string context = Client("Platform/Integration/ReignServerClient.ContextBundles.cs");
        string direct = Client("Characters/Integration/ReignWandererClient.cs");
        string social = Client("WorldSimulation/Integration/ReignSocialEventClient.cs");
        Assert.Contains("payload[PickedSubjectField] is JValue selected", capture, StringComparison.Ordinal);
        Assert.Contains("LocalSightingInquiry.HasPickerSelection((string)selected, payload.Value<string>(\"playerText\"))", capture, StringComparison.Ordinal);
        Assert.DoesNotContain("BindFollowUp", context, StringComparison.Ordinal);
        Assert.Contains("if (sighting && !TryGetLocalSightingDistance(out _))", direct, StringComparison.Ordinal);
        Assert.Contains("participantRequests.OfType<JObject>().Any(ReignLocalSightings.IsInquiry)", social, StringComparison.Ordinal);
    }

    [Fact]
    public void TavernDiscoveryIsBoundToTheAuthorizedRoomAndSelectedSpeaker()
    {
        string tavern = Client("Characters/Integration/ReignTavernHouseClient.cs");
        Assert.Contains("view.Town == town && ReignTavernHouseScreenManager.IsOpen", tavern, StringComparison.Ordinal);
        Assert.Contains("receipt.ParticipantHeroIds.Contains(speaker.StringId)", tavern, StringComparison.Ordinal);
        Assert.Contains("Contains(speaker.StringId, StringComparer.OrdinalIgnoreCase)", tavern, StringComparison.Ordinal);
        Assert.Contains("if (restoredRetry || string.IsNullOrEmpty(requestId)", tavern, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Capture(request, speaker, sightingOwner)", tavern, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Accepted(request, speaker.StringId, response)", tavern, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.IsCurrentSample(request)", tavern, StringComparison.Ordinal);
        int plan = tavern.IndexOf("PostJsonAsync(\"/tavern-house/turn-plan\"", StringComparison.Ordinal);
        int picked = tavern.IndexOf("request[ReignLocalSightings.PickedSubjectField] = pickedLocalSightingSubjectId", StringComparison.Ordinal);
        int replay = tavern.IndexOf("if (floor.Value<bool?>(\"completedReplay\") != true)", StringComparison.Ordinal);
        Assert.True(plan >= 0 && plan < picked && picked < replay);
    }

    [Fact]
    public void RestoredTavernSightingFinishesAfterTheSavedSpeakerWithoutResendingAsOrdinarySpeech()
    {
        string vm = Client("Characters/UI/ReignTavernHouseScreenVM.cs");
        Assert.Contains("_pendingTurn[\"localSightingRestoredRetry\"] = true;", vm, StringComparison.Ordinal);
        int restore = vm.IndexOf("bool restoringRequest = _pendingRequestId != null && request.Value<bool>(\"localSightingRestoredRetry\")", StringComparison.Ordinal);
        int send = vm.IndexOf("await ReignTavernHouseClient.PostTavernHouseAsync(\"respond\"", StringComparison.Ordinal);
        int failure = vm.IndexOf("if (response.Value<bool?>(\"ok\") != true) { _statusText = Error(response); return false; }", StringComparison.Ordinal);
        int advance = vm.IndexOf("_pendingSpeakerIndex = restoringRequest && ReignLocalSightings.TranscriptOnly(response)", StringComparison.Ordinal);
        int finish = vm.IndexOf("? _pendingSpeakers.Count : index + 1;", StringComparison.Ordinal);
        int cleanup = vm.IndexOf("_pendingTurn = null;", StringComparison.Ordinal);
        Assert.True(restore >= 0 && restore < send && send < failure && failure < advance && advance < finish && finish < cleanup);
    }

    [Fact]
    public void UnknownSettingsUnverifiedSelectionAndUnconfirmedAcceptanceCannotAddEvidence()
    {
        string capture = Client("Dialogue/Integration/ReignLocalSightings.cs");
        Assert.Contains("!ReignServerClient.TryGetLocalSightingDistance(out int distance)", capture, StringComparison.Ordinal);
        Assert.Contains("subjectKey != (string)payload[PickedSubjectField]", capture, StringComparison.Ordinal);
        Assert.Contains("JToken.DeepEquals(accepted.Detail, detail)", capture, StringComparison.Ordinal);
        Assert.Contains("!PlainSpeech(speech)", capture, StringComparison.Ordinal);
        Assert.Contains("localSightingAcceptance", capture, StringComparison.Ordinal);
        Assert.Contains("LocalSightingInquiry.IsPickerQuestion(speech, display)", capture, StringComparison.Ordinal);
        Assert.Contains("Hero target = ResolvePicked(payload[PickedSubjectField], speech, out string name)", capture, StringComparison.Ordinal);
    }
}
