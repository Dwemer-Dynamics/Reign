using Reign.Client.Characters.Campaign;

namespace Reign.Mcp.Tests;

public sealed class DuelModePolicyTests
{
    [Theory]
    [InlineData("player", "companion", true)]
    [InlineData("companion", "player", true)]
    [InlineData("player", "bystander", false)]
    [InlineData("bystander", "player", false)]
    [InlineData("companion", "bystander", false)]
    [InlineData("player", "player", false)]
    [InlineData("companion", "companion", false)]
    [InlineData(null, "player", false)]
    [InlineData("companion", null, false)]
    public void DuelExperienceBelongsOnlyToHitsBetweenBothParticipants(string? attacker, string? target, bool expected)
    {
        Assert.Equal(expected, ReignDuelModePolicy.IsExperiencePair("player", "companion", attacker!, target!));
        Assert.False(ReignDuelModePolicy.IsExperiencePair("player", "player", attacker!, target!));
        Assert.False(ReignDuelModePolicy.IsExperiencePair("player", "", attacker!, target!));
        Assert.False(ReignDuelModePolicy.IsExperiencePair(null!, "companion", attacker!, target!));
    }

    [Theory]
    [InlineData("challenge", "reviewed", "opponent", true)]
    [InlineData("another-challenge", "reviewed", "opponent", false)]
    [InlineData("challenge", "different-terms", "opponent", false)]
    [InlineData("challenge", "reviewed", "bystander", false)]
    [InlineData("", "", "", false)]
    public void PartyChatDuelAuthorityRequiresTheExactAgreementAndChosenSpeaker(
        string agreementId, string termsHash, string opponent, bool expected)
    {
        Assert.Equal(expected, ReignDuelModePolicy.MatchesPartyChatAgreement(
            "challenge", "reviewed", "opponent", agreementId, termsHash, opponent));
        Assert.False(ReignDuelModePolicy.MatchesPartyChatAgreement("", "", "", "", "", ""));
    }

    [Fact]
    public void EveryDuelLaunchEnablesTrainingWithOneNativeExperienceAward()
    {
        string root = TestOptions.FindWorkspace();
        string mission = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelMissionBehavior.cs"));
        string launch = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Dialogue/Campaign/ReignDuelLaunchPromptService.cs"));
        string service = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelService.cs"));
        string field = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignFieldDuelMission.cs"));
        Assert.Contains("ReignDuelMissionBehavior.EnableCombatExperience(duelMission, intent);", launch);
        Assert.Contains("ReignDuelMissionBehavior.EnableCombatExperience(Mission, _intent);", field);
        Assert.Equal(2, mission.Split("EnableCombatExperience(Mission, intent);").Length - 1);
        string hit = mission.Substring(mission.IndexOf("public override void OnScoreHit", StringComparison.Ordinal));
        hit = hit.Substring(0, hit.IndexOf("public static bool TryStartFromCurrentMission", StringComparison.Ordinal));
        Assert.Contains("if (!OwnsCombatHit(affectedAgent, affectorAgent)) return;", hit);
        Assert.Contains("BlockedReferenceDamage(attacker, affectedAgent", hit);
        Assert.Contains("out movementSpeedDamageModifier)", hit);
        Assert.Contains("movementSpeedDamageModifier, shotDifficulty, attackerWeapon,", hit);
        Assert.Contains("new ReignDuelCombatPatches.ExperienceScope(attackingCharacter.HeroObject, isBlocked)", hit);
        Assert.Contains("ReignDuelCombatPatches.Apply();", mission);
        Assert.Contains("ReignDuelService.IsActiveDuel(_experienceIntent.ActionId)", mission);
        Assert.Contains("CombatXpModel.MissionTypeEnum.Battle", hit);
        Assert.Equal(1, hit.Split("SkillLevelingManager.OnCombatHit(").Length - 1);
        Assert.DoesNotContain("MissionTypeEnum.PracticeFight", hit);
        Assert.DoesNotContain("AddSkillXp(", hit);
        Assert.DoesNotContain("IsPractice(", hit);
        Assert.Contains("Active.Contains(actionId) && Pending.ContainsKey(actionId)", service);
    }

    [Fact]
    public void OpenLandDuelUsesTheNativeFieldSceneWithoutCreatingAnEncounter()
    {
        string root = TestOptions.FindWorkspace();
        string source = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Dialogue/Campaign/ReignDuelLaunchPromptService.cs"));
        string field = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignFieldDuelMission.cs"));
        Assert.Contains("Settlement settlement = party.CurrentSettlement;", source);
        Assert.Contains("return ReignFieldDuelMission.TryOpen(intent, opponent, party, out error);", source);
        Assert.Contains("PlayerEncounter.LocationEncounter?.Settlement != settlement", source);
        Assert.DoesNotContain("Settlement.All", source);
        Assert.Contains("GetMapPatchAtPosition(field._origin)", field);
        Assert.Contains("GetBattleSceneForMapPatch(patch, isNavalEncounter: false)", field);
        Assert.Contains("MissionState.OpenNew(MissionName, initializer", field);
        Assert.Contains("[ViewMethod(ReignFieldDuelMission.MissionName)]", field);
        Assert.Contains("location.GetNavMesh() == UIntPtr.Zero", field);
        Assert.Contains("!candidate.IsNaval && candidate.SceneID == scene", field);
        Assert.Contains("!sceneData.MapIndices.Contains(patch.sceneIndex)", field);
        Assert.Contains("sceneData.Terrain != terrain", field);
        Assert.Contains("Mission.Scene.GetPathDistanceBetweenPositions(ref playerLocation, ref opponentLocation", field);
        Assert.Contains("_playerAgent = SpawnDuelist", field);
        Assert.Contains("_opponentAgent = SpawnDuelist", field);
        Assert.Contains("new DuelAgentOrigin(character)", field);
        Assert.Contains("void IAgentOriginBase.SetKilled() { }", field);
        Assert.Contains("IAgentOriginBase.BattleCombatant => null", field);
        foreach (string mutation in new[] { "StartSettlementEncounter", "PlayerEncounter.Finish(", "LeaveSettlementAction", "SetPositionAfterMapChange", "StartBattle" })
        {
            Assert.DoesNotContain(mutation, source);
            Assert.DoesNotContain(mutation, field);
        }
    }

    [Fact]
    public void AnUnresolvedFieldDuelCannotAwardVictoryDeathOrCapture()
    {
        string root = TestOptions.FindWorkspace();
        string source = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelService.cs"));
        string completion = source.Split("public static void CompleteDuelFromMapMission")[1].Split("internal static void RecordDuelSocialOutcome")[0];
        int cancel = completion.IndexOf("CancelDuel(intent, finishReason);", StringComparison.Ordinal);
        Assert.Contains("bool playerWon = winnerHero != null && winnerHero == Hero.MainHero;", completion);
        Assert.Contains("bool opponentWon = winnerHero != null && winnerHero == opponent;", completion);
        Assert.Contains("string outcome = playerWon ? \"won\" : opponentWon ? \"lost\" : \"withdrawn\";", completion);
        Assert.Contains("if (!playerWon && !opponentWon)", completion);
        Assert.True(cancel >= 0 && cancel < completion.IndexOf("ApplyLethalOutcome", StringComparison.Ordinal));
        Assert.True(cancel < completion.IndexOf("CompleteArrestDuel", StringComparison.Ordinal));
        Assert.Contains("RestoreArrestAfterUnresolvedDuel(intent);", source);

        string field = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignFieldDuelMission.cs"));
        Assert.Contains("(_ready", field);
        Assert.Contains("Mission.MissionEnded", field);
        Assert.Contains("CompleteDuelFromMapMission(_intent, _winner", field);
        Assert.Contains("agentState == AgentState.Unconscious || agentState == AgentState.Killed", field);
    }

    [Fact]
    public void FieldDuelStopsAtAgreedHealthOnlyAfterDamageInNonlethalModes()
    {
        string root = TestOptions.FindWorkspace();
        string field = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignFieldDuelMission.cs"));
        string tick = field.Split("public override void OnMissionTick")[1].Split("public override void OnAgentRemoved")[0];
        Assert.Contains("Mission.MissionEnded || _intent.Lethal", tick);
        Assert.Contains("_playerAgent.Health < _intent.PlayerHealth", tick);
        Assert.Contains("_opponentAgent.Health < _intent.OpponentHealth", tick);
        Assert.Contains("_playerAgent.Health <= _intent.TrainingStopHealth", tick);
        Assert.Contains("_opponentAgent.Health <= _intent.TrainingStopHealth", tick);
        Assert.Contains("playerReachedStopHealth != opponentReachedStopHealth && !ReignDuelModePolicy.IsTrainingTogether", tick);
        int finalized = tick.IndexOf("_finishReason = \"field_duel_stop_health\";", StringComparison.Ordinal);
        Assert.True(finalized >= 0 && tick.IndexOf("Mission.EndMission();", finalized, StringComparison.Ordinal) > finalized);
    }

    [Theory]
    [InlineData(100, false, 15)]
    [InlineData(100, true, 5)]
    [InlineData(1, false, 0.15)]
    [InlineData(1, true, 0.05)]
    [InlineData(0, false, 0)]
    [InlineData(-100, true, 0)]
    public void ExperienceUsesTheNormalAwardOnceAndRetainsSmallGains(float normalXp, bool blocked, float expected)
        => Assert.Equal(expected, ReignDuelModePolicy.ScaleExperience(normalXp, blocked), 4);

    [Theory]
    [InlineData(100, 0, 100, 95)]
    [InlineData(100, 90, 10, 99.5)]
    [InlineData(100, 99, 1, 99.95)]
    [InlineData(3, 0, 100, 0)]
    [InlineData(5, 0, 100, 0)]
    [InlineData(6, 0, 100, 1)]
    [InlineData(100, 100, 100, 100)]
    [InlineData(100, 105, 100, 105)]
    [InlineData(100, 90, 0, 90)]
    public void DamageIsFivePercentBeforeTheHealthCapWithoutIntegerRounding(
        float health, float nativeNextHealth, float normalDamage, float expected)
        => Assert.Equal(expected, ReignDuelModePolicy.HealthAfterHit("training_together", health, nativeNextHealth, normalDamage), 4);

    [Fact]
    public void MalformedExperienceNeverProducesANonfiniteAward()
    {
        foreach (float value in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            Assert.Equal(0, ReignDuelModePolicy.ScaleExperience(value, false));
    }

    [ValidatedDuelClientFact]
    public async Task CompiledNativeHooksPreserveTheHealthBoundaryAndIsolateXpScopes()
    {
        string client = MapBarInputSafetyTests.CurrentClientArtifact()!;
        string game = Environment.GetEnvironmentVariable("REIGN_BANNERLORD_PATH")!;
        string evidence = Path.Combine(new DirectoryInfo(AppContext.BaseDirectory).Parent!.FullName,
            "duel-combat-probe", Guid.NewGuid().ToString("N"));
        string shellRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0");
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(shellRoot, "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["PSModulePath"] = Path.Combine(shellRoot, "Modules");
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(TestOptions.FindWorkspace(), "ReignMcp/tests/Reign.Mcp.Tests/Features/WorldSimulation/DuelCombatHookProbe.ps1"),
            "-ClientAssembly", client, "-BannerlordPath", game, "-EvidenceDirectory", evidence })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(true); throw new TimeoutException("Duel combat probe timed out: " + evidence); }
        Assert.True(process.ExitCode == 0, (await output) + (await error));
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "report.json")));
        Assert.True(report.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(5, report.RootElement.GetProperty("boundHooks").GetInt32());
        Assert.Equal(6, report.RootElement.GetProperty("scopeChecks").GetInt32());
        Assert.Equal(8, report.RootElement.GetProperty("noticeChecks").GetInt32());
        Assert.True(report.RootElement.GetProperty("transpilerPreservedNativeInstructions").GetBoolean());
        Assert.True(report.RootElement.GetProperty("collisionCopyOnly").GetBoolean());
        Assert.True(report.RootElement.GetProperty("unpatched").GetBoolean());
    }

    private sealed class ValidatedDuelClientFactAttribute : FactAttribute
    {
        public ValidatedDuelClientFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || MapBarInputSafetyTests.CurrentClientArtifact() == null
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("REIGN_BANNERLORD_PATH")))
                Skip = "Requires the same-run client artifact and licensed Bannerlord assemblies.";
        }
    }

    [Theory]
    [InlineData("practice", false)]
    [InlineData("practice", true)]
    [InlineData(" PRACTICE ", true)]
    public void PracticeCannotEscalateThroughLegacyDeathTerms(string requested, bool staleLethal)
    {
        string mode = ReignDuelModePolicy.Resolve(requested, staleLethal);
        Assert.Equal("practice", mode);
        Assert.True(ReignDuelModePolicy.IsPractice(mode));
        Assert.False(ReignDuelModePolicy.IsLethal(mode));
        Assert.Equal("practice duel", ReignDuelModePolicy.DisplayName(mode));
    }

    [Fact]
    public void TrainingTogetherIsSelectableAlongsidePracticeHonorAndLethal()
    {
        var mode = Assert.Single(Reign.Core.Contracts.Actions.ReignActionCatalog.Find("duel_player")!.Parameters);
        Assert.Equal("terms.duelMode", mode.Key);
        Assert.Equal(new[] { "practice", "training_together", "honor", "lethal" }, mode.Choices);
    }

    [Fact]
    public void BothMissionCompletionPathsExcludePracticeFromSocialHistory()
    {
        string root = TestOptions.FindWorkspace();
        string service = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelService.cs"));
        string mission = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelMissionBehavior.cs"));
        string social = service.Substring(service.IndexOf("internal static void RecordDuelSocialOutcome", StringComparison.Ordinal));
        social = social.Substring(0, social.IndexOf("public static bool HasPendingForOpponent", StringComparison.Ordinal));
        Assert.Contains("if (intent == null || ReignDuelModePolicy.IsPrivate(intent.Mode)) return;", social);
        Assert.True(social.IndexOf("IsPrivate(intent.Mode)", StringComparison.Ordinal) < social.IndexOf("RecordSocialOutcome(", StringComparison.Ordinal));
        Assert.Contains("RecordDuelSocialOutcome(intent, resolvedWinner, loserHero, finishReason)", service);
        Assert.Contains("RecordDuelSocialOutcome(finished, winnerHero, loserHero, finishReason)", mission);
        Assert.Contains("? \"practice\" : ResolvePurpose", service);
        foreach (string consumer in new[] { service, mission })
        {
            Assert.Contains("\"practice_duel_completed\"", consumer);
            Assert.Contains("in a private practice duel.", consumer);
        }
    }

    [Theory]
    [InlineData("practice", 1f, 70f, true)]
    [InlineData("training_together", 0.05f, 98.5f, true)]
    [InlineData("training", 1f, 70f, false)]
    [InlineData("honor", 1f, 70f, false)]
    [InlineData("lethal", 1f, 70f, false)]
    [InlineData("unrecognized", 1f, 70f, false)]
    public void OnlyTrainingTogetherReducesHealthDamage(string mode, float multiplier, float health, bool isPrivate)
    {
        Assert.Equal(multiplier, ReignDuelModePolicy.HealthMultiplier(mode));
        Assert.Equal(health, ReignDuelModePolicy.HealthAfterHit(mode, 100f, 70f, 30f), 4);
        Assert.Equal(isPrivate, ReignDuelModePolicy.IsPrivate(mode));
    }

    [Theory]
    [InlineData("training_together")]
    [InlineData("Training Together")]
    [InlineData("training-together")]
    public void TrainingTogetherCannotEscalateAndDoesNotReuseArrestMode(string input)
    {
        var mode = ReignDuelModePolicy.Resolve(input, true);
        Assert.Equal("training_together", mode);
        Assert.True(ReignDuelModePolicy.IsTrainingTogether(mode));
        Assert.Equal(0.05f, ReignDuelModePolicy.HealthMultiplier(mode));
        Assert.False(ReignDuelModePolicy.IsLethal(mode));
        Assert.Equal("training together", ReignDuelModePolicy.DisplayName(mode));
        Assert.False(ReignDuelModePolicy.IsTrainingTogether("training"));
    }

    [Theory]
    [InlineData("honor", 100f, 0f, 500f)]
    [InlineData("honor", 100f, 100f, 50f)]
    [InlineData("honor", 100f, 90.25f, 20f)]
    [InlineData("practice", 100f, 90.25f, 20f)]
    [InlineData("lethal", 100f, 90.25f, 20f)]
    [InlineData("training", 100f, 90.25f, 20f)]
    public void FullDamageModesPreserveTheNativeHealthDecision(string mode, float health, float next, float damage)
        => Assert.Equal(next, ReignDuelModePolicy.HealthAfterHit(mode, health, next, damage));

    [Fact]
    public void TrainingStopUsesPrivateReceiptWithoutInventingWinnerAndNativeCallbackCannotCompleteTwice()
    {
        var root = TestOptions.FindWorkspace();
        string service = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelService.cs"));
        string stop = service.Split("internal static void CompleteTrainingTogether")[1].Split("public static void CompleteDuelFromMapMission")[0];
        Assert.Contains("!IsActiveDuel(intent.ActionId)", stop);
        Assert.Contains("Neither fighter won or lost.", stop);
        Assert.Contains("practice_duel_completed", stop);
        Assert.DoesNotContain("RecordDuelSocialOutcome", stop);
        Assert.DoesNotContain("AddOutcomeDiagnostics", stop);
        Assert.True(stop.IndexOf("Complete(intent.ActionId)") < stop.IndexOf("CompleteActionFromMissionHook"));
        string callback = service.Split("public static void CompleteDuelFromMapMission")[1].Split("internal static void RecordDuelSocialOutcome")[0];
        Assert.Contains("!Pending.TryGetValue(intent.ActionId, out ReignDuelIntent current)", callback);
        Assert.Contains("!ReferenceEquals(current, intent) || !Active.Contains(intent.ActionId)", callback);
        string mission = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelMissionBehavior.cs"));
        Assert.Contains("if (_trainingStopped) return true;", mission);
        Assert.Contains("TryStopTraining(\"training_mission_ended\")", mission);
        string patches = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelCombatPatches.cs"));
        string leave = patches.Split("private static bool TrainingEndRequest")[1].Split("private static bool NativeBattleHit")[0];
        Assert.Contains("behavior?.CanLeaveTraining != true", leave);
        Assert.Contains("canPlayerLeave = true;", leave);
        Assert.DoesNotContain("TryStopTraining(", leave);
        Assert.DoesNotContain("CompleteTrainingTogether(", leave);
        string server = TestSourceLocator.ServerProgramText(root);
        Assert.Contains("exactly the same consent, private memory, nonlethal purpose and social rules as practice", server);
    }

    [Theory]
    [InlineData("honor", false)]
    [InlineData("honor", true)]
    [InlineData("honour", false)]
    [InlineData(" HONOUR ", true)]
    public void AgreedHonorNeverEscalatesToDeath(string requested, bool staleLethal)
    {
        string mode = ReignDuelModePolicy.Resolve(requested, staleLethal);
        Assert.Equal("honor", mode);
        Assert.False(ReignDuelModePolicy.IsLethal(mode));
        Assert.Equal("duel of honor", ReignDuelModePolicy.DisplayName(mode));
    }

    [Theory]
    [InlineData("lethal", true)]
    [InlineData("lethal", false)]
    [InlineData("death", false)]
    [InlineData("to_the_death", false)]
    [InlineData("TO THE DEATH", false)]
    [InlineData("to-the-death", false)]
    public void DeathModeCannotBypassViolenceGateWithFalseLegacyFlag(string requested, bool legacy)
    {
        string mode = ReignDuelModePolicy.Resolve(requested, legacy);
        Assert.Equal("lethal", mode);
        Assert.True(ReignDuelModePolicy.IsLethal(mode));
        Assert.Equal("duel to the death", ReignDuelModePolicy.DisplayName(mode));
    }

    [Theory]
    [InlineData(null, false, "training")]
    [InlineData("", false, "training")]
    [InlineData("unknown", false, "training")]
    [InlineData(null, true, "lethal")]
    [InlineData("", true, "lethal")]
    [InlineData("training", true, "training")]
    public void LegacyDefaultsPreserveExplicitNonlethalTerms(string? requested, bool legacy, string expected)
    {
        Assert.Equal(expected, ReignDuelModePolicy.Resolve(requested!, legacy));
    }

    [Fact]
    public void CivilianArenaEquipmentFallbackIsLimitedToLiveDuelAgents()
    {
        string root = TestOptions.FindWorkspace();
        string launch = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Dialogue/Campaign/ReignDuelLaunchPromptService.cs"));
        string equipment = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignArenaDuelEquipmentBehavior.cs"));
        Assert.Contains("duelMission = (Mission)CampaignMission.OpenArenaDuelMission(", launch);
        Assert.Contains("duelMission.AddMissionBehavior(new ReignArenaDuelEquipmentBehavior(", launch);
        Assert.Contains("DuelPresetEquipmentRoster?.AllEquipments", launch);
        Assert.Contains("Mission.GetMissionBehavior<ArenaDuelMissionController>()", equipment);
        Assert.Contains("agent.Character == _opponent", equipment);
        Assert.Contains("source[(EquipmentIndex)slot].Item?.PrimaryWeapon?.IsMeleeWeapon == true", equipment);
        Assert.Contains("equipment.FillFrom(source)", equipment);
        Assert.Contains("agent.UpdateSpawnEquipmentAndRefreshVisuals(equipment)", equipment);
        foreach (string forbidden in new[] { "BattleEquipment.FillFrom", "CivilianEquipment.FillFrom", ".Health =", "SetMissionMode(", "CompleteDuel" })
        {
            Assert.DoesNotContain(forbidden, equipment);
        }
    }

    [Fact]
    public void ArenaRemovalEvidenceObservesOnlyTheTwoDuelistsWithoutCompletingOrDamagingThem()
    {
        string source = File.ReadAllText(Path.Combine(TestOptions.FindWorkspace(),
            "Reign/src/Modules/Characters/Campaign/Duels/ReignArenaDuelEquipmentBehavior.cs"));
        string observer = source.Substring(source.IndexOf("public override void OnAgentRemoved", StringComparison.Ordinal));
        observer = observer.Substring(0, observer.IndexOf("internal ReignArenaDuelEquipmentBehavior", StringComparison.Ordinal));
        Assert.Contains("_removals.Count >= 2", observer);
        Assert.Contains("affectedAgent.Character != CharacterObject.PlayerCharacter && affectedAgent.Character != _opponent", observer);
        Assert.Contains("State = agentState.ToString()", observer);
        Assert.Contains("Health = affectedAgent.Health", observer);
        Assert.Contains("affectorAgent?.Character?.StringId", observer);
        foreach (string forbidden in new[] { ".Health =", "RegisterBlow(", "CompleteDuel", "EndMission(", "SetMissionMode(" })
            Assert.DoesNotContain(forbidden, observer);
    }

    [Fact]
    public void CompletedArenaExitKeepsNativeVetoAndExactDisposableIdentityGates()
    {
        string source = File.ReadAllText(Path.Combine(TestOptions.FindWorkspace(),
            "Reign/src/Modules/Characters/Campaign/Testing/ReignEncounteredResidentNativeTestHost.cs"));
        Assert.Contains("leave && missionKind == \"completed_arena_duel\"", source);
        Assert.Contains("Unknown native scene operation kind", source);
        Assert.Contains("leave completed arena duel on enrolled disposable save", source);
        Assert.Contains("(!arenaExit && (Agent.Main == null || !Agent.Main.IsActive()))", source);
        Assert.Contains("GetMissionBehavior<SandBox.Missions.MissionLogics.Arena.ArenaDuelMissionController>() == null", source);
        Assert.Contains("GetMissionBehavior<ReignArenaDuelEquipmentBehavior>() == null", source);
        Assert.Contains("logic.OnEndMissionRequest(out bool canLeave)", source);
        Assert.Contains("if (!canLeave || inquiry != null)", source);
        Assert.True(source.IndexOf("if (!canLeave || inquiry != null)", StringComparison.Ordinal)
            < source.IndexOf("Mission.Current.EndMission()", StringComparison.Ordinal));
        foreach (string gate in new[] { "_armed", "expectedGameInstanceId", "IsReadyForCampaign", "IsAlignmentPending", "save != baseline", "campaign.TimeControlMode != CampaignTimeControlMode.Stop", "IsConversationInProgress", "MapEvent != null" })
            Assert.Contains(gate, source);
        Assert.DoesNotContain("CompleteDuel", source);
        Assert.DoesNotContain("RegisterBlow", source);
    }

    [Fact]
    public void ProposalAndExecutionUseTheSamePolicyAndKeepNonlethalDeathRiskZero()
    {
        string root = TestOptions.FindWorkspace();
        string service = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/Characters/Campaign/Duels/ReignDuelService.cs"));
        string validator = File.ReadAllText(Path.Combine(root, "Reign/src/Modules/WorldSimulation/World/Actions/ReignActionValidator.cs"));
        foreach (string consumer in new[] { service, validator })
        {
            Assert.Contains("ReignDuelModePolicy.Resolve(", consumer);
            Assert.Contains("ReignDuelModePolicy.IsLethal(mode)", consumer);
            Assert.DoesNotContain("mode == \"honor\" || mode == \"honour\"", consumer);
        }
        Assert.Contains("AllowPlayerDeath = lethal &&", service);
        Assert.Contains("TargetDeathRiskPercent = lethal ?", service);
        Assert.Contains("PlayerDeathRiskPercent = lethal ?", service);
        Assert.Contains("public const int LethalDuelPlayerRelationThreshold = -80;", validator);
    }
}
