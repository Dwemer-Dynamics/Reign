using Reign.Core.Contracts.Government;
using System.Text.Json;

namespace Reign.Mcp.Tests;

public sealed class CapitalAmbassadorScenarioContractTests
{
    [Fact]
    public void ManifestAndMcpExposeEveryPreparedBranch()
    {
        string root = TestOptions.FindWorkspace();
        string manifestPath = Path.Combine(root, "ReignServer", "tests", "ReignLiveTest", "scenarios", "capital-ambassador-manifest.json");
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.Equal(2, manifest.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.True(manifest.RootElement.GetProperty("preparedOnly").GetBoolean());
        Assert.Equal("reign_start_capital_ambassador_test", manifest.RootElement.GetProperty("entryPoint").GetString());
        string[] profiles = manifest.RootElement.GetProperty("profiles").EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty).ToArray();
        Assert.Equal(new[]
        {
            "preflight", "prepare_ownership", "deterministic", "server_matrix", "prepare_travel", "prepare_resident", "observe",
            "lifecycle_a", "move_capital", "simulate_loss", "simulate_war", "lifecycle_b_transition", "save_prepare", "save_verify", "ui",
            "official_dialogue", "official_dialogue_corpus", "cleanup_marker"
        }, profiles);
        Assert.Equal(6, manifest.RootElement.GetProperty("baselineBranches").GetArrayLength());
        Assert.Equal(2, manifest.RootElement.GetProperty("passOnce").GetArrayLength());

        string mcp = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "ReignMcp"), "TestingTools.Court.cs"));
        Assert.Contains("reign_get_capital_ambassador_test_manifest", mcp, StringComparison.Ordinal);
        Assert.Contains("reign_start_capital_ambassador_test", mcp, StringComparison.Ordinal);
        Assert.Contains("start Reign capital ambassador test on disposable save", mcp, StringComparison.Ordinal);
        Assert.Contains("prepare Reign capital ambassador disposable fixture", mcp, StringComparison.Ordinal);
        Assert.Contains("grant Reign capital fixture town on disposable save", mcp, StringComparison.Ordinal);
        Assert.Contains("official_dialogue_corpus", mcp, StringComparison.Ordinal);
        Assert.Contains("bounded ninth natural exchange", mcp, StringComparison.Ordinal);
        Assert.Contains("bounded ninth grant follow-up", manifest.RootElement.GetProperty("releaseGate").GetString(), StringComparison.Ordinal);
        Assert.Contains("lifecycle_a", mcp, StringComparison.Ordinal);
        Assert.Contains("lifecycle_b_transition", mcp, StringComparison.Ordinal);
        Assert.DoesNotContain("Reign_CapitalAmbassador_Roundtrip_A", mcp, StringComparison.Ordinal);
        Assert.DoesNotContain("operation = \"save_checkpoint\"", mcp, StringComparison.Ordinal);
    }

    [Fact]
    public void ServerAndGameAdaptersUseExplicitProductionBoundaries()
    {
        string root = TestOptions.FindWorkspace();
        string liveServer = TestSourceLocator.ServerFileGroupText(TestSourceLocator.Unique(Path.Combine(root, "ReignServer"), "LiveInteractionTest.cs", "/src/"));
        Assert.Contains("\"capital_ambassador_test\"", liveServer, StringComparison.Ordinal);
        Assert.Contains("\"ambassador_official\"", liveServer, StringComparison.Ordinal);

        Assert.True(TestSourceLocator.ServerDeclaresRoute(TestSourceLocator.ServerRouterText(root), "/court/foreign-ambassadors/test"),
            "The server does not declare /court/foreign-ambassadors/test.");
        string serverMatrix = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "ReignServer"), "CapitalAmbassadorTestSystem.cs", "/src/"));
        Assert.Contains("run Reign capital ambassador server matrix", serverMatrix, StringComparison.Ordinal);
        Assert.Contains("cleanup", serverMatrix, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("server_provider_failure_class_once", serverMatrix, StringComparison.Ordinal);
        Assert.Contains("server_transport_failure_class_once", serverMatrix, StringComparison.Ordinal);
        Assert.Contains("server_retry_exhaustion_class_once", serverMatrix, StringComparison.Ordinal);

        string fixture = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "Reign"), "ReignCapitalAmbassadorInGameTests.cs", "/src/"));
        Assert.Contains("EstablishForeignAmbassadorAsync", fixture, StringComparison.Ordinal);
        Assert.Contains("ProcessForeignAmbassadorTick", fixture, StringComparison.Ordinal);
        Assert.Contains("HandleCapitalLoss", fixture, StringComparison.Ordinal);
        Assert.Contains("OnAmbassadorWarDeclared", fixture, StringComparison.Ordinal);
        Assert.Contains("RunCapitalLifecycleAFixture", fixture, StringComparison.Ordinal);
        Assert.Contains("RunAmbassadorLifecycleBTransitionFixture", fixture, StringComparison.Ordinal);
        Assert.Contains("fixture_preexisting_posting_replaced", fixture, StringComparison.Ordinal);
        Assert.Contains("EndForeignAmbassadorAsync(blockingPosting, \"test_fixture_replaced\")", fixture, StringComparison.Ordinal);
        Assert.Contains("ChangeRelationAction.ApplyRelationChangeBetweenHeroes(Hero.MainHero, ruler", fixture, StringComparison.Ordinal);
        Assert.Contains("-30 - beforeRelation", fixture, StringComparison.Ordinal);
        Assert.Contains("fixture_origin_relation_boundary", fixture, StringComparison.Ordinal);
        Assert.Contains("occupiedOriginDiagnostics", fixture, StringComparison.Ordinal);
        Assert.Contains("Foreign ambassador posting was not found.", fixture, StringComparison.Ordinal);
        Assert.Contains("serverPostingAbsent", fixture, StringComparison.Ordinal);
        Assert.Contains("EndForeignAmbassador(blockingPosting, \"ended\"", fixture, StringComparison.Ordinal);
        Assert.Contains("blockingPosting.EndReason = \"test_fixture_replaced\"", fixture, StringComparison.Ordinal);
        Assert.Contains("CapitalAmbassadorOwnershipFixtureConfirmation", fixture, StringComparison.Ordinal);
        Assert.Contains("ChangeOwnerOfSettlementAction.ApplyByGift", fixture, StringComparison.Ordinal);
        Assert.Contains("Reload the exact verified disposable baseline", fixture, StringComparison.Ordinal);
        Assert.DoesNotContain("DeclareWarAction.Apply", fixture, StringComparison.Ordinal);

        string host = TestSourceLocator.PartialTypeSourceText(TestSourceLocator.Unique(Path.Combine(root, "Reign"), "ReignLiveInteractionTestHost.cs", "/src/"));
        Assert.Contains("TryBuildOfficialAmbassadorContext", host, StringComparison.Ordinal);
        Assert.Contains("ambassador_official", host, StringComparison.Ordinal);
        string ui = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "Reign"), "ReignLiveInteractionUiCalibrationHost.cs", "/src/"));
        Assert.Contains("ReignAmbassadorScreenManager.TryExecuteAutomationAction", ui, StringComparison.Ordinal);
        string liveTest = TestSourceLocator.ServerFileGroupText(Path.Combine(root, "ReignServer", "tests", "ReignLiveTest", "Program.cs"));
        Assert.Contains("[\"value\"] = Value(args, \"--value\", \"\")", liveTest, StringComparison.Ordinal);
        Assert.Contains("ambassador|economic-report|spymaster|war-council", liveTest, StringComparison.Ordinal);
    }

    [Fact]
    public void FixtureLedgerIsSaveRegisteredAndServerTestHookIsIsolated()
    {
        string root = TestOptions.FindWorkspace();
        string saveDefiner = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "Reign"), "ReignSaveDefiner.cs", "/src/"));
        Assert.Contains("CapitalAmbassadorTestLedger", saveDefiner, StringComparison.Ordinal);
        string behavior = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "Reign"), "ReignCourtCampaignBehavior.cs", "/src/"));
        Assert.Contains("_reignCourt_capitalAmbassadorTestLedgers", behavior, StringComparison.Ordinal);
        Assert.Contains("CompactCapitalAmbassadorTestLedgers();", behavior, StringComparison.Ordinal);
        string fixture = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "Reign"), "ReignCapitalAmbassadorInGameTests.cs", "/src/"));
        Assert.Contains("capital_harness_save_payload_bounded", fixture, StringComparison.Ordinal);
        Assert.Contains("CapitalAmbassadorLedgerMaxStoredJsonChars", fixture, StringComparison.Ordinal);

        string foreign = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(root, "ReignServer"), "ForeignAmbassadorSystem.cs", "/src/"));
        Assert.Contains("forcedTestClassification", foreign, StringComparison.Ordinal);
        Assert.Contains("string forcedTestClassification = \"\"", foreign, StringComparison.Ordinal);
        Assert.Contains("forced_test_hook", foreign, StringComparison.Ordinal);
        string docs = File.ReadAllText(Path.Combine(root, "ReignServer", "docs", "server", "CapitalAmbassadorTesting.md"));
        Assert.Contains("two compact end-to-end native lifecycles", docs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sixteen player/NPC turns", docs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never creates a fixed", docs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PlayerCapitalRequiresPersistedChoiceAndNpcCapitalsRemainIndependent()
    {
        string court = ClientSource("Court/Campaign/ReignCourtCapitalAmbassadors.cs");
        string courtDomain = ClientSource("Court/Campaign/ReignCourtDomain.cs");
        string rulers = ClientSource("WorldSimulation/Rulers/ReignRulerCampaignBehavior.cs");
        string lookup = Section(court, "internal KingdomCapitalDesignation CurrentCapitalDesignation()",
            "internal static bool IsCapitalDesignationEligible(");
        Assert.Contains("[SaveableField(7)] public string DesignatingHeroId", courtDomain);
        Assert.Contains("record?.EverDesignated == true", lookup);
        Assert.Contains("record.DesignatingHeroId == Hero.MainHero.StringId", lookup);
        Assert.DoesNotContain("ApplyCapitalDesignation(", lookup);
        Assert.DoesNotContain("ReignServices.Ruler", lookup);

        string designation = Section(court, "internal void DesignateCapital(", "internal KingdomCapitalDesignation CurrentCapitalDesignation()");
        Assert.Contains("record.DesignatingHeroId = Hero.MainHero.StringId", designation);
        Assert.Contains("ReignServices.Ruler?.DesignateCapital(kingdom, settlement)", designation);

        string authority = Section(rulers, "internal static bool PlayerRules(", "internal Settlement Capital(");
        Assert.Contains("clan.Kingdom == kingdom", authority);
        Assert.Contains("kingdom.RulingClan == clan", authority);
        Assert.Contains("kingdom.Leader == player", authority);
        string routing = Section(rulers, "internal Settlement Capital(", "private static Settlement RecordedCapital(");
        int playerBranch = routing.IndexOf("if (PlayerRules(kingdom))", StringComparison.Ordinal);
        int npcSelection = routing.IndexOf("SelectNpcCapital(kingdom)", StringComparison.Ordinal);
        Assert.True(playerBranch >= 0 && playerBranch < npcSelection,
            "The player's designation must be authoritative before the NPC selection route.");
        string government = Section(rulers, "internal static Settlement GovernmentSeat(", "internal void DesignateCapital(");
        Assert.Contains("ReignServices.CourtWorld?.CurrentCapital", government);
        Assert.DoesNotContain("State.Capitals.Add(", government);
        Assert.DoesNotContain("State.Returns[", government);
    }

    [Fact]
    public void ASingleSafeTownStillRequiresTheRulersConfirmation()
    {
        string court = ClientSource("Court/Campaign/ReignCourtCapitalAmbassadors.cs");
        string offer = Section(court, "public void OfferPlayerCapitalChoice()", "private KingdomCapitalDesignation CapitalRecord(");
        Assert.Contains("town.IsTown && !town.IsUnderSiege && town.OwnerClan?.Kingdom == kingdom", offer);
        Assert.Contains("towns.Count == 0", offer);
        Assert.Contains("towns, true, 1, 1", offer);
        Assert.Contains("FindCurrentCapital() == null", offer);
        Assert.Contains("Clan.PlayerClan?.Kingdom == kingdom", offer);
        Assert.DoesNotContain("DesignateCapital(", Section(offer, "public void OfferPlayerCapitalChoice()", "selected =>"));
        string answer = Section(offer, "selected =>", "_ =>");
        Assert.Contains("StillOwnsChoice()", answer);
        Assert.Contains("DesignateCapital(Settlement.Find(id))", answer);
    }

    [Fact]
    public void GovernmentSessionsRecordTheirSafeHostAndObservePlayerAttendance()
    {
        string attendance = ClientSource("Government/Campaign/Sessions/ReignGovernmentAttendance.cs");
        string resolutions = ClientSource("Government/Campaign/Decisions/ReignGovernmentResolutions.cs");
        string domain = ClientSource("Government/Domain/ReignGovernmentDomain.cs");
        string venue = Section(attendance, "internal Settlement GovernmentCapital(", "internal bool PlayerAttendsGovernment(");
        Assert.Contains("ReignRulerCampaignBehavior.GovernmentSeat(kingdom)", venue);
        Assert.Contains("IsFortification", venue);
        Assert.Contains("!capital.IsUnderSiege && capital.OwnerClan?.Kingdom == kingdom", venue);
        Assert.DoesNotContain("Settlement.All", venue);

        string player = Section(attendance, "internal bool PlayerAttendsGovernment(", "private string GovernmentAttendanceBlock(");
        Assert.Contains("ReignRulerCampaignBehavior.PlayerRules(kingdom)", player);
        Assert.DoesNotContain("kingdom?.Leader", player);
        Assert.Contains("Hero.MainHero.CurrentSettlement == capital", player);
        Assert.Contains("GovernmentAttendanceBlock(Hero.MainHero, false)", player);
        string manual = Section(resolutions, "public ReignGovernmentMeetingRecord HoldPlayerMeeting(",
            "public async Task<int> GeneratePlayerMeetingSpeakerStatementsAsync(");
        Assert.Contains("PlayerAttendsGovernment(kingdom, GovernmentCapital(kingdom))", manual);

        string sitting = Section(resolutions, "internal ReignGovernmentMeetingRecord RunSeasonalMeeting(",
            "private SpeakerStatementRequest ReserveNextSpeakerStatement(");
        Assert.Contains("GovernmentCapital(kingdom)", sitting);
        Assert.Contains("if (capital == null", sitting);
        Assert.Contains("HostSettlementStringId = capital.StringId", sitting);
        Assert.Contains("PlayerAttended = PlayerAttendsGovernment(kingdom, capital)", sitting);
        Assert.Contains("[SaveableField(12)] public string HostSettlementStringId", domain);
        Assert.Contains("float day = CurrentDay()", sitting);
        Assert.Contains("float next = NextGovernmentSessionDay(day)", sitting);
        Assert.Contains("state.NextMeetingDay = next", sitting);

        string knowledge = ClientSource("Government/Campaign/ReignGovernmentKnowledge.cs");
        string publicSnapshot = Section(knowledge, "public JObject BuildPublicSnapshot(", "[\"kingdomName\"] =");
        Assert.Contains("ReignRulerCampaignBehavior.GovernmentSeat(kingdom)", publicSnapshot);
        Assert.Contains("_meetings.Where(x => Same(x.KingdomStringId, kingdom.StringId))", publicSnapshot);
        Assert.Contains(".OrderByDescending(x => x.MeetingDay).FirstOrDefault()", publicSnapshot);
        Assert.Contains("[\"capitalSettlementId\"] = capital?.StringId ?? string.Empty", publicSnapshot);
        Assert.Contains("[\"capitalSettlementName\"] = capital?.Name?.ToString() ?? string.Empty", publicSnapshot);
        Assert.Contains("[\"capitalUnderSiege\"] = capital?.IsUnderSiege == true", publicSnapshot);
        Assert.Contains("[\"lastMeeting\"] = lastMeeting == null ? null : new JObject", publicSnapshot);
        Assert.Contains("[\"meetingId\"] = lastMeeting.MeetingId", publicSnapshot);
        Assert.Contains("[\"meetingDay\"] = lastMeeting.MeetingDay", publicSnapshot);
        Assert.Contains("[\"hostSettlementId\"] = lastMeeting.HostSettlementStringId ?? string.Empty", publicSnapshot);
        Assert.Contains("[\"playerAttended\"] = lastMeeting.PlayerAttended", publicSnapshot);

        string fixture = ClientSource("Government/Testing/ReignGovernmentInGameTests.cs");
        string snapshotProfile = Section(fixture, "private static JObject GovernmentSnapshot(", "result[\"townCrimeTargets\"] =");
        Assert.Contains("government.BuildPublicSnapshot(kingdom)", snapshotProfile);
        Assert.Contains("result[\"governments\"] = snapshots", snapshotProfile);
    }

    [Fact]
    public void LossReleasesGovernmentAttendanceAndDoesNotAuthorizeTheOldSeat()
    {
        string court = ClientSource("Court/Campaign/ReignCourtCapitalAmbassadors.cs");
        string ownership = Section(court, "private void OnCapitalSettlementOwnerChanged(", "internal void HandleCapitalLoss(");
        Assert.Contains("settlement.OwnerClan?.Kingdom == ours", ownership);
        Assert.Contains("HandleCapitalLoss(record, true)", ownership);
        string loss = Section(court, "internal void HandleCapitalLoss(", "internal void OnAmbassadorWarDeclared(");
        Assert.Contains("ClearCapitalDesignation(record", loss);
        Assert.Contains("ReignServices.Government?.RefreshCapitalAttendance(", loss);

        string attendance = ClientSource("Government/Campaign/Sessions/ReignGovernmentAttendance.cs");
        string reserved = Section(attendance, "public bool IsGovernmentAttendanceReserved(", "private static bool NeedsGovernmentAttendance(");
        Assert.Contains("IsCurrentAttendanceReservation(", reserved);
        string attendees = Section(attendance, "public IReadOnlyList<Hero> GetAttendingGovernmentHeroes(", "private void RegisterGovernmentAttendanceEvents(");
        Assert.Contains("GovernmentCapital(kingdom) != settlement", attendees);
        Assert.Contains("AttendanceSeatBelongsToKingdom(", attendees);
        Assert.Contains("IsCurrentAttendanceReservation(", attendees);
        string binding = Section(attendance, "private bool AttendanceBindingMatches(", "private bool IsCurrentAttendanceReservation(");
        Assert.Contains("record.KingdomStringId, kingdom.StringId", binding);
        Assert.Contains("lease.HostSettlementStringId, capital.StringId", binding);
        Assert.Contains("seat.SettlementStringId, lease.ConstituencySettlementStringId", binding);
        Assert.Contains("AttendanceSeatBelongsToKingdom(", binding);
    }

    [Fact]
    public void ReopenedHearingsReturnInvalidAttendanceBeforeRebindingWithoutAddingOldLeases()
    {
        string attendance = ClientSource("Government/Campaign/Sessions/ReignGovernmentAttendance.cs");
        Assert.Contains("CampaignEvents.OnSiegeEventEndedEvent.AddNonSerializedListener(this, OnGovernmentAttendanceSiegeEnded)", attendance);
        string siege = Section(attendance, "private void OnGovernmentAttendanceSiegeEnded(", "internal void RefreshCapitalAttendance(");
        Assert.Contains("GovernmentCapital(kingdom) == settlement", siege);
        Assert.Contains("RefreshCapitalAttendance(kingdom)", siege);

        string tick = Section(attendance, "private void TickGovernmentAttendance(Kingdom onlyKingdom)", "private void PruneReleasedGovernmentAttendance(");
        Assert.Contains("ReturnGovernmentAttendee(lease)", tick);
        Assert.Contains("_business.Where(record => NeedsGovernmentAttendance(record)", tick);
        Assert.Contains("OnAttendanceBusinessChanged(record)", tick);
        Assert.True(tick.IndexOf("ReturnGovernmentAttendee(lease)", StringComparison.Ordinal)
            < tick.IndexOf("OnAttendanceBusinessChanged(record)", StringComparison.Ordinal));

        string summon = Section(attendance, "private void OnAttendanceBusinessChanged(", "private void OnGovernmentCanMoveToSettlement(");
        Assert.Contains("!IsCurrentAttendanceReservation(lease, kingdom, capital)", summon);
        Assert.Contains("prior.Released && Same(prior.BusinessId, record.BusinessId)", summon);
        Assert.Contains("Same(prior.HeroStringId, hero.StringId)", summon);
        Assert.Contains("GovernmentAttendanceBlock(hero)", summon);
        string returnPath = attendance[attendance.IndexOf("private void ReturnGovernmentAttendee(", StringComparison.Ordinal)..];
        Assert.Contains("GovernmentAttendanceReturnPolicy.Decide", returnPath);
        Assert.Contains("GovernmentAttendanceReturnAction.Defer", returnPath);
    }

    [Theory]
    [InlineData(46.75, 60.5)]
    [InlineData(94.5, 108.5)]
    [InlineData(249.0, 249.5)]
    public void ADeferredSittingSchedulesTheNextSessionFromTheDayItCanMeet(double resumedDay, double expectedNext)
    {
        const double originalDueDay = 14;
        Assert.True(GovernmentSessionRules.NextSession(originalDueDay) < resumedDay);
        Assert.Equal(expectedNext, GovernmentSessionRules.NextSession(resumedDay));
    }

    private static string ClientSource(string path) =>
        File.ReadAllText(Path.Combine(TestOptions.FindWorkspace(), "Reign", "src", "Modules", path));

    private static string Section(string source, string start, string end)
    {
        int first = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0, $"Source section missing: {start}");
        int last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        Assert.True(last > first, $"Source section boundary missing: {end}");
        return source[first..last];
    }
}
