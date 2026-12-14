using System.Text.Json;
using System.Text.Json.Nodes;
using Reign.Mcp.Server;

namespace Reign.Mcp.Tests.Features.WorldSimulation;

public sealed class NegotiatedReleaseHarnessTests
{
    [Theory]
    [InlineData("discover", true)]
    [InlineData("observe", true)]
    [InlineData("leave", true)]
    [InlineData("speak", false)]
    [InlineData("release", false)]
    [InlineData("capture", false)]
    public void ProviderFreeFixtureIsLimitedToCustodyObservationAndTheStockDeparture(string stage, bool accepted)
    {
        var args = new JsonObject { ["stage"] = stage };
        if (stage != "discover") { args["prisonerId"] = "lord_2_7"; args["agreementId"] = "agreed_release_a"; }
        var item = new JsonObject { ["caseId"] = "native_release", ["phase"] = "fixture", ["kind"] = "fixture",
            ["actionId"] = "fixture.negotiated_release", ["operationId"] = "observe_a", ["arguments"] = args };
        var batch = new JsonArray(item);
        if (accepted)
        {
            var parsed = Assert.Single(StructuredActionTools.ParseCases(batch.ToJsonString()));
            Assert.True(StructuredActionTools.RequiresRecoveryCheckpoint(parsed));
        }
        else Assert.Throws<ArgumentException>(() => StructuredActionTools.ParseCases(batch.ToJsonString()));
        args["force"] = true;
        Assert.Throws<ArgumentException>(() => StructuredActionTools.ParseCases(batch.ToJsonString()));
    }

    [Theory]
    [InlineData("attach")]
    [InlineData("cooperation")]
    [InlineData("unrelated_action")]
    [InlineData("multi_clause")]
    [InlineData("wrong_id")]
    [InlineData("reused_release_id")]
    [InlineData("different_checkpoint")]
    public void OriginalNpcFirstChatRequiresOneIndependentGuestOfferAndItsOwnedCheckpoint(string mutation)
    {
        var clause = new JsonObject { ["Id"] = "invite", ["ActionId"] = "accept_temporary_party_guest",
            ["ActorId"] = "lord_2_7", ["RecipientId"] = "main_hero" };
        var clauses = new JsonArray(clause);
        var item = new JsonObject { ["caseId"] = "guest", ["actorHeroId"] = "lord_2_7", ["playerText"] = "If you wish, {action}",
            ["negotiatedReleaseAgreementId"] = "release_a", ["agreement"] = new JsonObject { ["Id"] = "guest_a", ["Clauses"] = clauses } };
        switch (mutation)
        {
            case "cooperation": item["cooperationOverride"] = true; break;
            case "unrelated_action": clause["ActionId"] = "give.gold"; break;
            case "multi_clause": clauses.Add(clause.DeepClone()); break;
            case "wrong_id": item["negotiatedReleaseAgreementId"] = "../release"; break;
            case "reused_release_id": item["negotiatedReleaseAgreementId"] = "guest_a"; break;
        }
        string json = new JsonArray(item).ToJsonString();
        if (mutation is not ("attach" or "different_checkpoint"))
        {
            Assert.Throws<ArgumentException>(() => StructuredConversationTools.ParseCases(json));
            return;
        }
        var cases = StructuredConversationTools.ParseCases(json);
        var auth = new CampaignTestAuthorization("run", "campaign", "timeline", "baseline", "ReignTest_Release", "ReignTest_Release_Current");
        var attempt = new CampaignCheckpointAttempt(Guid.NewGuid().ToString("N"), auth.CampaignTestRunId, auth.CampaignId, auth.TimelineId,
            auth.BaselineSaveName, mutation == "different_checkpoint" ? "other" : auth.CurrentSaveName, auth.CurrentSaveName,
            "", "game", "", "", "2026-12-02T10:00:00Z");
        var receipt = new CampaignCheckpointReceipt(attempt, Guid.NewGuid().ToString("N"), new string('a', 64), "2026-12-02T10:01:00Z");
        Assert.Throws<InvalidOperationException>(() => StructuredConversationTools.BuildRequest("live", "guest", cases, auth));
        if (mutation == "different_checkpoint")
        {
            Assert.Throws<InvalidOperationException>(() => StructuredConversationTools.BuildRequest("live", "guest", cases, auth, receipt));
            return;
        }
        var request = JsonSerializer.SerializeToElement(StructuredConversationTools.BuildRequest("live", "guest", cases, auth, receipt));
        var steps = request.GetProperty("steps");
        var open = steps[0];
        Assert.Equal("release_a", open.GetProperty("negotiatedReleaseAgreementId").GetString());
        Assert.Equal(receipt.SavePointId, open.GetProperty("enrollment").GetProperty("checkpointSavePointId").GetString());
        Assert.Equal(receipt.Sha256, open.GetProperty("enrollment").GetProperty("checkpointSha256").GetString());
        var send = steps.EnumerateArray().Single(s => s.GetProperty("operation").GetString() == "send");
        Assert.Equal("release_a", send.GetProperty("negotiatedReleaseAgreementId").GetString());
        Assert.False(send.GetProperty("guardedPromptOverride").GetBoolean());
    }

    [Fact]
    public void NativeReleaseChecksUseTheEnabledStockOptionAndOriginalConversation()
    {
        string root = TestOptions.FindWorkspace();
        string path = Path.Combine(root, "Reign/src/Modules/WorldSimulation/Campaign/Testing/ReignLiveInteractionNegotiatedReleaseFixture.cs");
        string fixture = File.ReadAllText(path);
        Assert.Contains("manager.CurOptions", fixture);
        Assert.Contains("o.Id == listen && o.IsClickable", fixture);
        Assert.Contains("o.Id == leave && o.IsClickable", fixture);
        Assert.Contains("manager.DoOption(line)", fixture);
        Assert.Contains("ReignIndividualChatScreenManager.ActiveViewModel", fixture);
        foreach (string forbidden in new[] { "OpenForHero(", "TakePrisonerAction", "EndCaptivityAction", "AcceptGuest(", "QueueRelease(", "CompleteNativeChoice(" })
            Assert.DoesNotContain(forbidden, fixture);
    }
}
