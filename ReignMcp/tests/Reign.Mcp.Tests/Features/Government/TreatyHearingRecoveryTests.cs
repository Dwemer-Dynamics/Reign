using System.Text.Json;
using Reign.Client.Government.Domain;
using Reign.Client.Persistence.Save;
using Reign.Core.Contracts.Government;
using Row = System.Collections.Generic.Dictionary<string, object>;

namespace Reign.Mcp.Tests.Features.Government;

public sealed class TreatyHearingRecoveryTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void OnlyACompletelyMissingCurrentLedgerCanReadLegacyKeys(bool loading, bool current, bool legacy)
    {
        List<string> calls = [];
        Assert.Equal(legacy, ReignSavePayloadCodec.SyncWorldLedger(loading, prefix =>
        {
            calls.Add(prefix);
            return prefix == "_Reign_" ? current : true;
        }));
        Assert.Equal(legacy ? new[] { "_Reign_", "_reignBeta_" } : new[] { "_Reign_" }, calls);
    }

    private const string Id = "cccccccccccccccccccccccccccccccc";
    private const string Business = "government_business_1";

    private static ReignGovernmentBusinessRecord Hearing() => new()
    {
        Kind = "world_action", ActionKindValue = (int)ReignGovernmentActionKind.Treaty,
        BusinessId = Business, ActionCorrelationId = Id, ActionPayloadJson = "{\"type\":11}",
        CreatedDay = 91094.76f, DecisionDay = 91122.5f, ResolvedDay = 91113.34f, Status = "invalidated",
        Outcome = "The originating action is no longer in the campaign queue."
    };

    [Fact]
    public void ReloadRequiresTheExactInvalidationBeforeAnyDecisionOrEffect()
    {
        var options = new JsonSerializerOptions { IncludeFields = true };
        var saved = ReignSavePayloadCodec.Encode(JsonSerializer.Serialize(Hearing(), options));
        var h = JsonSerializer.Deserialize<ReignGovernmentBusinessRecord>(ReignSavePayloadCodec.Decode(saved), options)!;
        Assert.True(ReignGovernmentNativeSafety.IsMissingTreatyHearing(h, [h]));
        Assert.False(ReignGovernmentNativeSafety.IsMissingTreatyHearing(h, [h, Hearing()]));
        Assert.False(ReignGovernmentNativeSafety.IsMissingTreatyHearing(h, [h, new() { CounterpartOfBusinessId = Business }]));
        foreach (var change in new Action<ReignGovernmentBusinessRecord>[]
        {
            r => r.Status = "queued", r => r.Status = "presented", r => r.Status = "hearing",
            r => r.Status = "awaiting_counterpart", r => r.Status = "authorized", r => r.Status = "decided",
            r => r.Outcome = "The originating action ended before government execution: Failed.",
            r => r.CounterpartBusinessId = "response", r => r.CounterpartOfBusinessId = "source",
            r => r.VotesJson = "[{}]", r => r.ExecutedOptionId = "reject", r => r.WinningOptionId = "accept",
            r => r.CrownOptionId = "accept", r => r.NativeQuarantineReason = "uncertain",
            r => r.NativeEffectStarted = true, r => r.ExecutionApplied = true, r => r.NativeEffectInvocationCount++,
            r => r.ConsequencesApplied = true, r => r.ConsequenceReceiptsJson = "[{}]"
        })
        {
            var other = Hearing();
            change(other);
            Assert.False(ReignGovernmentNativeSafety.IsMissingTreatyHearing(other, [other]));
        }
    }

    [Fact]
    public void ApprovalNeedsBothUnusedDecisionsForTheseExactTerms()
    {
        var source = Hearing();
        source.KingdomStringId = "a"; source.TargetId = "b"; source.Status = "authorized";
        source.CounterpartBusinessId = "response";
        var response = Hearing();
        response.KingdomStringId = "b"; response.TargetId = "a"; response.Status = "authorized";
        response.BusinessId = "response"; response.CounterpartOfBusinessId = source.BusinessId;
        bool Approved() => ReignGovernmentNativeSafety.HasTreatyApprovals(source, [source, response], "a", "b");
        Assert.True(Approved());
        Assert.False(ReignGovernmentNativeSafety.HasTreatyApprovals(source, [source], "a", "b"));
        response.Status = "hearing"; Assert.False(Approved());
        response.Status = "authorized"; response.ActionPayloadJson = "{}"; Assert.False(Approved());
        response.ActionPayloadJson = source.ActionPayloadJson; response.ExecutionApplied = true; Assert.False(Approved());
        response.ExecutionApplied = false; source.NativeEffectStarted = true; Assert.False(Approved());
        source.NativeEffectStarted = false; source.Status = "decided"; Assert.False(Approved());
    }

    private static (Row Receipt, Row Action, Row Event) Pending(bool trade)
    {
        string type = trade ? "DiplomacySignTradeAgreement" : "DiplomacySignDefensivePact";
        string command = trade ? "sign_trade_agreement" : "sign_defensive_pact";
        var identity = new Row { ["type"] = trade ? 8 : 11, ["terms"] = "{\"durationDays\":120}", ["termsHash"] = "",
            ["authorization"] = "", ["negotiation"] = "", ["targetSettlement"] = "" };
        var receipt = new Row { ["governmentBusinessId"] = Business, ["actionId"] = Id,
            ["governmentStatus"] = "invalidated", ["identity"] = identity, ["resolvedDay"] = 91113.34 };
        var record = new Row { ["command"] = command, ["campaignId"] = "campaign", ["correlationId"] = "correlation",
            ["type"] = type, ["source"] = TreatyHearingRecovery.Director, ["requiresAcceptance"] = false,
            ["actionId"] = Id, ["serverActionId"] = Id, ["executionPhase"] = "idle", ["executionSnapshotJson"] = "{}",
            ["termsJson"] = identity["terms"], ["termsHash"] = "", ["negotiationId"] = "", ["authorizationMode"] = "",
            ["targetSettlementStringId"] = "" };
        var ev = new Row { ["command"] = command, ["campaignId"] = "campaign", ["correlationId"] = "correlation",
            ["timelineId"] = "timeline", ["executionStatus"] = "executing", ["actionId"] = Id, ["accepted"] = true,
            ["announcementReady"] = false, ["delivered"] = false, ["acknowledged"] = false };
        foreach (string key in new[] { "actorHero", "targetHero", "actorKingdom", "targetKingdom", "actorClan", "targetClan" })
            identity[key] = record[key + "StringId"] = ev[key + "Id"] = key;
        var result = new Row { ["actionId"] = Id, ["type"] = type, ["status"] = "executing", ["attemptCount"] = 0,
            ["resultCode"] = "government_hearing_pending", ["success"] = true, ["completed"] = false, ["outcome"] = "progress",
            ["effects"] = Array.Empty<object>(), ["changedEntities"] = Array.Empty<object>(), ["diagnostics"] = new[]
            {
                new Row { ["key"] = "governmentStatus", ["value"] = trade ? "queued" : "presented" },
                new Row { ["key"] = "governmentBusinessId", ["value"] = Business },
                new Row { ["key"] = "governmentKingdomId", ["value"] = "actorKingdom" }
            } };
        var report = new Row(record) { ["timelineId"] = "timeline", ["result"] = result,
            ["attemptCount"] = 0, ["worldDay"] = 91113.30, ["status"] = "executing" };
        var action = new Row { ["id"] = Id, ["record"] = record, ["report"] = report, ["status"] = "executing",
            ["campaignId"] = "campaign", ["command"] = command, ["correlationId"] = "correlation" };
        return (receipt, action, ev);
    }

    private static bool Retire(Row receipt, Row action, Row ev) =>
        TreatyHearingRecovery.TryRetire("campaign", "timeline", receipt, action, ev, 91125.45, 1000);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothCasesCloseOnceWithoutSuccessRefusalOrAnnouncement(bool trade)
    {
        var (receipt, action, ev) = Pending(trade);
        Assert.True(TreatyHearingRecovery.IsAwaitingGovernment(action));
        Assert.True(Retire(receipt, action, ev));
        Assert.Equal("obsolete", action["status"]);
        Assert.Equal("obsolete", ev["executionStatus"]);
        Assert.Equal(false, ev["announcementReady"]);
        Assert.Equal(true, ev["accepted"]);
        var result = (Row)((Row)action["report"])["result"];
        Assert.Equal(false, result["success"]);
        Assert.Equal(0, result["attemptCount"]);
        Assert.Empty((object[])result["effects"]);
        Assert.Equal("government_hearing_invalidated", result["resultCode"]);
        Assert.False(TreatyHearingRecovery.IsAwaitingGovernment(action));
        Assert.False(Retire(receipt, action, ev));
        // A crash between the two atomic replacements leaves only the event retired.
        var interrupted = Pending(trade).Action;
        Assert.True(Retire(receipt, interrupted, ev));
        Assert.False(Retire(receipt, interrupted, ev));
    }

    [Fact]
    public void AmbiguousOrChangedEvidenceCannotRetireOrReopenAnAction()
    {
        foreach (var change in new Action<Row, Row, Row>[]
        {
            (r, _, _) => r["governmentBusinessId"] = "other", (r, _, _) => r["governmentStatus"] = "queued",
            (r, _, _) => ((Row)r["identity"])["terms"] = "{}", (r, _, _) => ((Row)r["identity"])["type"] = 8,
            (r, _, _) => ((Row)r["identity"])["actorHero"] = "successor",
            (_, a, _) => a["status"] = "completed", (_, a, _) => a["status"] = "rejected",
            (_, a, _) => ((Row)a["record"])["requiresAcceptance"] = true,
            (_, a, _) => ((Row)a["record"])["source"] = "dialogue",
            (_, a, _) => ((Row)a["report"])["attemptCount"] = 1,
            (_, a, _) => ((Row)a["report"])["timelineId"] = "prior",
            (_, a, _) => ((Row)a["report"])["executionPhase"] = "material_terms",
            (_, a, _) => ((Row)((Row)a["report"])["result"])["effects"] = new[] { "trade" },
            (_, a, _) => ((Row)((Row)a["report"])["result"])["resultCode"] = "waiting_for_acceptance",
            (_, _, e) => e["actorKingdomId"] = "other", (_, _, e) => e["executionStatus"] = "completed",
            (_, _, e) => e["executionStatus"] = "obsolete", (_, _, e) => e["consequenceRecorded"] = true,
            (_, _, e) => e["announcementReady"] = true, (_, _, e) => e["timelineId"] = "prior"
        })
        {
            var (r, a, e) = Pending(false);
            change(r, a, e);
            string original = JsonSerializer.Serialize(new[] { r, a, e });
            Assert.False(Retire(r, a, e));
            Assert.Equal(original, JsonSerializer.Serialize(new[] { r, a, e }));
        }
    }

    [Fact]
    public void HealthUsesProgressInsteadOfTheProposalAge()
    {
        Assert.False(TreatyHearingRecovery.MissingProgress(91125, 91124.8, -1));
        Assert.False(TreatyHearingRecovery.MissingProgress(91125, 91113.3, 91124.9));
        Assert.False(TreatyHearingRecovery.MissingProgress(91114.3, 91113.3, -1));
        Assert.True(TreatyHearingRecovery.MissingProgress(91125, 91113.3, -1));
    }
}
