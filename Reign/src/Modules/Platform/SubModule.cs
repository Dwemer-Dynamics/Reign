using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AIPortraits;
using Bannerlord.UIExtenderEx;
using HarmonyLib;
using Reign.Client.Campaign;
#if !REIGN_EXCLUDE_COURT
using Reign.Client.Court;
using Reign.Client.Court.TrainingYard;
using Reign.Client.Court.WarCouncil;
#endif
using Reign.Client.Family;
using Reign.Client.Government;
using Reign.Client.PartyAgency;
using Reign.Client.UI;
using Reign.Client.UI.HiddenInformation;
using Reign.Client.World;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Reign.Client.Characters.Campaign;
using Reign.Client.Characters.Family;
using Reign.Client.Characters.UI;
using Reign.Client.Dialogue.Campaign;
using Reign.Client.Dialogue.UI;
using Reign.Client.Diplomacy.Campaign;
using Reign.Client.Diplomacy.Runtime;
using Reign.Client.Diplomacy.UI;
using Reign.Client.Government.Campaign;
using Reign.Client.Government.UI;
using Reign.Client.KingdomEvents.Campaign;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.Portraits.Integration;
using Reign.Client.Rebellion.Campaign;
using Reign.Client.Relationships.Campaign;
using Reign.Client.Relationships.Integration;
using Reign.Client.Reputation.Campaign;
using Reign.Client.WorldSimulation.Arrests;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.WorldSimulation.CampaignCommands;
using Reign.Client.WorldSimulation.Economy;
using Reign.Client.WorldSimulation.News;
using Reign.Client.WorldSimulation.PartyAgency;
using Reign.Client.WorldSimulation.Rulers;
using Reign.Client.WorldSimulation.Runtime;
using Reign.Client.WorldSimulation.UI;
using Reign.Client.WorldSimulation.World;
#if !REIGN_EXCLUDE_COURT
using Reign.Client.Court.Campaign;
using Reign.Client.Court.FamilyChambers;
using Reign.Client.Court.UI;
using Reign.Client.Spymaster.UI;
#endif

namespace Reign.Client
{
    public sealed class SubModule : MBSubModuleBase
    {
        private static readonly Dictionary<string, DateTime> LastTickFailureLogUtc =
            new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static Assembly _managedUnsafeAssembly;
        private static bool _managedDependencyResolverRegistered;
        private Harmony _portraitHarmony;
        private UIExtender _uiExtender;

        public SubModule()
        {
            Reign.Client.Platform.Compatibility.ReignRbmCompatibility.Bootstrap();
        }

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            // Admit scoped main-thread work for campaign games started from now on.
            ReignMainThread.OpenScopedIngress();
            EnsureManagedRuntimeDependencies();
            // The in-game test harness (optional Reign.Testing.dll) reaches product code only through this seam.
            ReignTestHarness.InstallFromOptionalAssembly(typeof(SubModule).Assembly);
            ReignBloodFeudPatches.Apply();
            Reign.Client.Platform.Compatibility.ReignRbmCompatibility.VerifyEarlyStartup();
            ReignEncyclopediaSafetyPatch.Apply();
            ReignMapBarInputSafetyPatch.Apply();
            ReignPregnancyPatches.Apply();
            ReignMarriagePatches.Apply();
            ReignDiplomacyPatches.Apply();
            ReignGovernmentPatches.Apply();
            ReignIndividualRelationPatches.Apply();
            ReignDungeonEscapePatches.Apply();
            ReignArrestCustodyPatches.Apply();
            ReignHiddenInformationPatches.Apply();
            ReignSaveModuleRenamePatch.Apply();
            ReignSaveSyncDeletionPatch.Apply();
            Reign.Client.WorldSimulation.Rulers.ReignRulerNativePatches.Apply();
            ReignTemporaryPartyGuestPatches.Apply();
            ReignNpcLivesPatches.Apply();
            ReignRescueConversationBehavior.Install();
            ReignWorkshopDialoguePatches.Apply();
            ReignCaravanFormationNewsPatch.Apply();
            ReignMainMenuVideoPatches.Apply();
            ReignPopupKeyboardPatches.Apply();
            ReignDeclaredTypographyPatch.Apply();
#if !REIGN_EXCLUDE_COURT
            ReignCourtNobleSafetyPatches.Apply();
#endif
            ReignRuntimeSpriteSheets.EnsureLoaded(true);
            LoadPortraitSystem();
        }

        protected override void OnBeforeInitialModuleScreenSetAsRoot()
        {
            base.OnBeforeInitialModuleScreenSetAsRoot();
            // Harmony can run Agent's static initializer, which reads the native
            // action cache. Module discovery precedes loading the action table.
            Reign.Client.WorldSimulation.Combat.ReignPlayerGodModeHealthPatch.TryApply();
            Reign.Client.WorldSimulation.Combat.ReignDragonBannerPatches.Apply();
        }

        private static void EnsureManagedRuntimeDependencies()
        {
            if (_managedUnsafeAssembly != null)
            {
                return;
            }

            // System.Memory 4.0.1.1 requests Unsafe 4.0.4.1 while the portrait
            // codec and Reign client are compiled against the compatible v6
            // implementation. Bannerlord has no application binding redirect,
            // so load the packaged implementation before ButterLib first uses
            // System.Memory instead of relying on incidental JIT order.
            string moduleDirectory = Path.GetDirectoryName(typeof(SubModule).Assembly.Location);
            string dependencyPath = Path.Combine(moduleDirectory ?? string.Empty,
                "System.Runtime.CompilerServices.Unsafe.dll");
            if (!File.Exists(dependencyPath))
            {
                throw new FileNotFoundException("The Reign managed dependency package is incomplete.", dependencyPath);
            }

            Assembly dependency = Assembly.LoadFrom(dependencyPath);
            if (!string.Equals(dependency.GetName().Name, "System.Runtime.CompilerServices.Unsafe",
                StringComparison.Ordinal))
            {
                throw new FileLoadException("The packaged Unsafe dependency has an unexpected assembly identity.",
                    dependencyPath);
            }

            _managedUnsafeAssembly = dependency;
            if (!_managedDependencyResolverRegistered)
            {
                AppDomain.CurrentDomain.AssemblyResolve += ResolveManagedRuntimeDependency;
                _managedDependencyResolverRegistered = true;
            }
        }

        private static Assembly ResolveManagedRuntimeDependency(object sender, ResolveEventArgs args)
        {
            AssemblyName requestedAssembly;
            try
            {
                requestedAssembly = new AssemblyName(args.Name);
            }
            catch (ArgumentException)
            {
                return null;
            }

            return string.Equals(requestedAssembly.Name, "System.Runtime.CompilerServices.Unsafe",
                StringComparison.OrdinalIgnoreCase)
                ? _managedUnsafeAssembly
                : null;
        }

        protected override void InitializeGameStarter(Game game, IGameStarter starterObject)
        {
            if (starterObject is CampaignGameStarter campaignStarter)
            {
                // Finance patches reference native static text fields. Installing them during
                // module discovery can poison DefaultClanFinanceModel before Game exists.
                if (Game.Current?.GameTextManager == null)
                    throw new InvalidOperationException("The native game text manager must be ready before economy hooks.");
                ReignEconomyPatches.Apply();
                Reign.Client.Platform.Compatibility.ReignCraftingOrderLoadPatches.Apply();
                Reign.Client.Platform.Compatibility.ReignCraftingStaminaPatch.Apply();
                // Open this game's scoped dispatch before any campaign behavior
                // can capture it.
                ReignMainThread.BeginGameScope(game);
                campaignStarter.AddBehavior(new ReignSaveSyncCampaignBehavior());
                campaignStarter.AddBehavior(new ReignXpCampaignBehavior());
                campaignStarter.AddModel(new ReignVillageProductionCalculatorModel());
                campaignStarter.AddModel(new ReignSettlementFoodModel());
                campaignStarter.AddModel(new ReignSettlementSecurityModel());
                campaignStarter.AddModel(new ReignSettlementLoyaltyModel());
                campaignStarter.AddModel(new ReignSettlementProsperityModel());
                campaignStarter.AddModel(new ReignBuildingConstructionModel());
                campaignStarter.AddModel(new Reign.Client.Diplomacy.ClanAccords.ReignClanAccordsFinanceModel());
                campaignStarter.AddModel(new Reign.Client.Diplomacy.ClanAccords.ReignClanAccordsWageModel());
                campaignStarter.AddBehavior(new Reign.Client.Diplomacy.ClanAccords.ReignClanAccordsCampaignBehavior());
                campaignStarter.AddBehavior(new ReignEconomyCampaignBehavior());
                campaignStarter.AddBehavior(new ReignRulerCampaignBehavior());
                campaignStarter.AddBehavior(new ReignNewsCampaignBehavior());
                campaignStarter.AddBehavior(new ReignKingdomEventsCampaignBehavior());
                campaignStarter.AddBehavior(new ReignGovernmentCampaignBehavior());
                campaignStarter.AddBehavior(new ReignCampaignPreparationCampaignBehavior());
                CampaignBehaviorBase socialBalanceHarness = ReignTestHarness.Current.CreateSocialBalanceHarnessBehavior();
                if (socialBalanceHarness != null) campaignStarter.AddBehavior(socialBalanceHarness);
                campaignStarter.AddBehavior(new ReignCharacterEditorCampaignBehavior());
                campaignStarter.AddBehavior(new ReignCharacterKnowledgeCampaignBehavior());
                campaignStarter.AddBehavior(new ReignAICampaignBehavior());
                campaignStarter.AddBehavior(new Reign.Client.WorldSimulation.Actions.ReignAgreementBehavior());
                campaignStarter.AddBehavior(new ReignPersonalItemService());
                campaignStarter.AddBehavior(new ReignGoldTransferService());
                campaignStarter.AddBehavior(new ReignCampaignCommandBehavior());
                campaignStarter.AddBehavior(new ReignWorldHistoryCampaignBehavior());
                campaignStarter.AddBehavior(new ReignTemporaryPartyGuestCampaignBehavior());
                campaignStarter.AddBehavior(new ReignFollowCampaignBehavior());
                campaignStarter.AddBehavior(new ReignRecruitedNotableCampaignBehavior());
                campaignStarter.AddBehavior(new ReignArrestCampaignBehavior());
                campaignStarter.AddBehavior(new ReignCombatReputationCampaignBehavior());
                campaignStarter.AddBehavior(new ReignRulerReputationCampaignBehavior());
                campaignStarter.AddBehavior(new ReignRebellionCampaignBehavior());
                campaignStarter.AddBehavior(new ReignWorldDiplomacyCampaignBehavior());
                campaignStarter.AddBehavior(new ReignIndividualConversationBehavior());
                campaignStarter.AddBehavior(new ReignEncounteredResidentsCampaignBehavior());
                campaignStarter.AddBehavior(new ReignTavernHouseCampaignBehavior());
                campaignStarter.AddBehavior(new ReignWhoremongerCampaignBehavior());
                campaignStarter.AddBehavior(new ReignWandererPopulationCampaignBehavior());
                campaignStarter.AddBehavior(new ReignSocialEventsCampaignBehavior());
                campaignStarter.AddBehavior(new ReignRelationshipCampaignBehavior());
                campaignStarter.AddBehavior(new ReignPlayerApproachCampaignBehavior());
                campaignStarter.AddBehavior(new ReignBanterCampaignBehavior());
                campaignStarter.AddBehavior(new ReignPartyChatHistoryBehavior());
                campaignStarter.AddBehavior(new ReignNpcLivesBehavior());
                campaignStarter.AddBehavior(new ReignRescueConversationBehavior());
                campaignStarter.AddBehavior(new ReignFamilyCampaignBehavior());
                campaignStarter.AddBehavior(new ReignCourtPersonalityReputationCampaignBehavior());
#if !REIGN_EXCLUDE_COURT
                campaignStarter.AddBehavior(new ReignWarCouncilCampaignBehavior());
                campaignStarter.AddBehavior(new ReignCourtNobleCampaignBehavior());
                campaignStarter.AddBehavior(new ReignCourtCampaignBehavior());
                campaignStarter.AddBehavior(new ReignFamilyChambersCampaignBehavior());
                campaignStarter.AddBehavior(new ReignTrainingYardCampaignBehavior());
#endif
                // Apply authored native-character ages before new-campaign household planning.
                campaignStarter.AddBehavior(new ReignNativeStartingAgeCampaignBehavior());
                // Must follow authored court-house migration, appearance and home initialization.
                campaignStarter.AddBehavior(new ReignStartingChildrenCampaignBehavior());
                campaignStarter.AddBehavior(new PreloadCampaignBehavior());
                campaignStarter.AddBehavior(new ConversationBehavior());
            }
        }

        public override void OnGameEnd(Game game)
        {
            // Cancel scoped work owned by this exact game before feature teardown.
            ReignMainThread.EndGameScope(game);
            if (game.GameType is TaleWorlds.CampaignSystem.Campaign) ReignDuelLaunchPromptService.CampaignEnded();
            ReignServices.Banter?.CampaignEnded();
            ReignServices.PartyChatHistory?.EndCampaign();
            ReignServices.TavernHouse?.CampaignEnded();
            ReignServices.WandererPopulation?.CampaignEnded();
            base.OnGameEnd(game);
        }

        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            RunTickStage("campaign shortcut input", ReignMapBarInputSafetyPatch.BeginInputFrame);
            RunTickStage("frame interval diagnostics", () => ReignLog.ObserveFrameInterval(
                TaleWorlds.CampaignSystem.Campaign.Current != null && CharacterObject.PlayerCharacter != null
                && Mission.Current == null && !ReignCampaignInitializationGate.IsPending));
            RunTickStage("runtime sprite loading", () => ReignRuntimeSpriteSheets.EnsureLoaded());
            RunTickStage("main-thread dispatch", ReignMainThread.DrainOnMainThread);
            RunTickStage("Save Sync campaign lifecycle", ReignSaveSyncCoordinator.ObserveCampaignLifecycle);

            // Bannerlord exposes Campaign.Current a few frames before it creates
            // PlayerCharacter while a new campaign is being initialized. Campaign
            // services commonly resolve Hero.MainHero, whose getter cannot be used
            // safely during that partial state.
            if (TaleWorlds.CampaignSystem.Campaign.Current != null && CharacterObject.PlayerCharacter == null)
            {
                return;
            }

            RunTickStage(
                "campaign preparation",
                () => ReignServices.CampaignPreparation?.ApplicationTick(dt));
            if (ReignCampaignInitializationGate.IsPending)
            {
                // Keep only the local control plane alive while the prerequisite
                // pass owns the campaign. It provides heartbeat, progress, save,
                // and shutdown/reload commands, but cannot start interactions.
                RunTickStage("live interaction host", () => ReignTestHarness.Current.LiveInteractionApplicationTick(dt));
                RunTickStage("notable generation popup", () => ReignNotableGenerationPopupManager.ApplicationTick(dt));
                return;
            }
            RunTickStage(
                "character editor polling",
                () => ReignServices.CharacterEditor?.ApplicationTick(dt));
            RunTickStage("paused tavern population preparation", () => ReignServices.TavernHouse?.ApplicationTick());
            RunTickStage("paused wanderer population preparation", () => ReignServices.WandererPopulation?.ApplicationTick());

            RunTickStage("continuous relationship outbox", () => ReignRelationshipRealtimeClient.RelationshipRealtimeTick(dt));
            RunTickStage("player approach options", () => ReignPlayerApproachClient.PlayerApproachOptionsTick(dt));
            RunTickStage("ruler system", () => ReignServices.Ruler?.ApplicationTick(dt));
            RunTickStage("town-crier news", () => ReignServices.News?.ApplicationTick(dt));
            RunTickStage("NPC lives", () => ReignServices.NpcLives?.ApplicationTick(dt));
            RunTickStage("continuous native relationship projection", () => ReignServices.Relationship?.ApplicationTick(dt));
            RunTickStage("continuous server action execution", () => ReignServices.AI?.ApplicationTick(dt));

            // Every subsystem is isolated. A portrait, overlay, queue, or legacy
            // audit failure must never silently stop the live-test heartbeat and
            // leave a remote run permanently unverifiable.
            RunTickStage("live interaction host", () => ReignTestHarness.Current.LiveInteractionApplicationTick(dt));
            RunTickStage("NPC dialogue audit", () => ReignNpcDialogueAuditRunner.ApplicationTick(dt));
            RunTickStage("party dialogue audit", () => ReignPartyDialogueAuditRunner.ApplicationTick(dt));
            RunTickStage("portrait encyclopedia bridge", ReignPortraitBridge.ProcessQueuedEncyclopediaOpen);
            RunTickStage("individual chat overlay", () => ReignIndividualChatScreenManager.ApplicationTick(dt));
            RunTickStage("social event overlay", () => ReignSocialEventScreenManager.ApplicationTick(dt));
            RunTickStage("party chat overlay", () => ReignPartyChatScreenManager.ApplicationTick(dt));
            RunTickStage("rumors and reputations log", Reign.Client.Reputation.UI.ReignReputationLog.Tick);
            RunTickStage("party banter", () => ReignServices.Banter?.ApplicationTick(dt));
            RunTickStage("tavern house overlay", () => ReignTavernHouseScreenManager.ApplicationTick(dt));
            RunTickStage("temporary noble guests", () => ReignServices.TemporaryPartyGuest?.ApplicationTick());
            RunTickStage("persistent follow representation", () => ReignServices.Follow?.ApplicationTick(dt));
            RunTickStage("correspondence overlay", () => ReignCorrespondenceScreenManager.ApplicationTick(dt));
            RunTickStage("duel launch prompt", ReignDuelLaunchPromptService.Tick);
            RunTickStage("diplomacy announcement overlay", () => ReignDiplomacyAnnouncementScreenManager.ApplicationTick(dt));
            RunTickStage("government overlay", () => ReignGovernmentScreenManager.ApplicationTick(dt));
#if !REIGN_EXCLUDE_COURT
            RunTickStage("court overlay", () => ReignCourtScreenManager.ApplicationTick(dt));
            RunTickStage("castle layout overlay", () => ReignCastleLayoutScreenManager.ApplicationTick(dt));
            RunTickStage("family chambers overlay", () => ReignFamilyChambersScreenManager.ApplicationTick(dt));
            RunTickStage("training yard overlay", () => ReignTrainingYardScreenManager.ApplicationTick(dt));
            RunTickStage("royal council overlay", () => ReignRoyalCouncilScreenManager.ApplicationTick(dt));
            RunTickStage("economic report overlay", () => ReignCourtEconomicReportScreenManager.ApplicationTick(dt));
            RunTickStage("clan accords overlay", () => ReignClanAccordsScreenManager.ApplicationTick(dt));
            RunTickStage("clan accords sync", () => ReignServices.ClanAccords?.ApplicationTick(dt));
            RunTickStage("war council overlay", () => ReignWarCouncilScreenManager.ApplicationTick(dt));
            RunTickStage("ambassador overlay", () => ReignAmbassadorScreenManager.ApplicationTick(dt));
            RunTickStage("spymaster overlay", () => ReignSpymasterScreenManager.ApplicationTick(dt));
#endif
            RunTickStage("portrait queue", PortraitQueue.DrainOnMainThread);
            RunTickStage("memory queue", MemoryQueue.DrainOnMainThread);
            RunTickStage("diagnostics", DiagnosticsRunner.Tick);
            RunTickStage("action gauntlet", () => ReignTestHarness.Current.ActionGauntletApplicationTick(dt));
            RunTickStage("action sentence builder", ReignActionBuilder.ApplicationTick);
        }

        private static void RunTickStage(string stage, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                DateTime now = DateTime.UtcNow;
                if (!LastTickFailureLogUtc.TryGetValue(stage, out DateTime last)
                    || now - last >= TimeSpan.FromSeconds(15))
                {
                    LastTickFailureLogUtc[stage] = now;
                    ReignLog.Exception("Application tick stage failed: " + stage, ex);
                }
            }
        }

        public override void OnMissionBehaviorInitialize(Mission mission)
        {
            base.OnMissionBehaviorInitialize(mission);
            Reign.Client.WorldSimulation.Combat.ReignPlayerGodMode.Attach(mission);
            mission.AddMissionBehavior(new ReignDuelMissionBehavior());
            mission.AddMissionBehavior(new ReignSceneActionMissionBehavior());
            mission.AddMissionBehavior(new ReignEncounteredResidentMissionBehavior());
            mission.AddMissionBehavior(new Reign.Client.WorldSimulation.Campaign.ReignSharedActivityMissionBehavior());
            mission.AddMissionBehavior(new Reign.Client.Characters.Campaign.NpcStoryMissionWitness());
        }

        protected override void OnSubModuleUnloaded()
        {
            // Reject later scoped admissions and settle pending scoped work
            // before patch cleanup. Legacy queued work is unchanged.
            ReignMainThread.CloseScopedIngress();
            base.OnSubModuleUnloaded();
            Reign.Client.Platform.Compatibility.ReignRbmCompatibility.Unload();
            Reign.Client.Platform.Compatibility.ReignCraftingOrderLoadPatches.Unapply();
            Reign.Client.Platform.Compatibility.ReignCraftingStaminaPatch.Unapply();
            ReignDuelCombatPatches.Unapply();
            Reign.Client.WorldSimulation.Combat.ReignPlayerGodModeHealthPatch.Unapply();
            Reign.Client.WorldSimulation.Combat.ReignDragonBannerPatches.Unapply();
            _portraitHarmony?.UnpatchAll(_portraitHarmony.Id);
            ReignPregnancyPatches.Unapply();
            ReignNpcLivesPatches.Unapply();
            ReignMarriagePatches.Unapply();
            ReignDiplomacyPatches.Unapply();
            ReignGovernmentPatches.Unapply();
            ReignIndividualRelationPatches.Unapply();
            ReignBloodFeudPatches.Unapply();
            ReignDungeonEscapePatches.Unapply();
            ReignArrestCustodyPatches.Unapply();
            ReignHiddenInformationPatches.Unapply();
            ReignSaveSyncDeletionPatch.Unapply();
            ReignSaveModuleRenamePatch.Unapply();
            ReignEconomyPatches.Unapply();
            Reign.Client.WorldSimulation.Rulers.ReignRulerNativePatches.Unapply();
            ReignCaravanFormationNewsPatch.Unapply();
            ReignWorkshopDialoguePatches.Unapply();
            ReignMainMenuVideoPatches.Unapply();
            ReignPopupKeyboardPatches.Unapply();
            ReignDeclaredTypographyPatch.Unapply();
            ReignMapBarInputSafetyPatch.Unapply();
#if !REIGN_EXCLUDE_COURT
            ReignCourtNobleSafetyPatches.Unapply();
#endif
        }

        public override void OnGameInitializationFinished(Game game)
        {
            base.OnGameInitializationFinished(game);
            Reign.Client.Platform.Compatibility.ReignRbmCompatibility.AfterGameLoad(game);
            ReignLog.Info("Bannerlord Reign initialized through Reign module id.");
            InformationManager.DisplayMessage(new InformationMessage("Bannerlord Reign AI world foundation loaded.", Color.FromUint(0xFFFFD36A)));
        }

        private void LoadPortraitSystem()
        {
            try
            {
                PortraitCache.EnsureRootDirectory();
				PortraitDerivativeService.StartBackgroundSharedValidation();
                _portraitHarmony = new Harmony("com.bannerlordreign.reign.portraits");
                PatchPortraitHarmony(typeof(NativePortraitIdentityPatch.CampaignCodePatch), true);
                PatchPortraitHarmony(typeof(NativePortraitIdentityPatch.CharacterCodePatch), true);
                PatchPortraitHarmony(typeof(NativePortraitIdentityPatch.PartyCodePatch), true);
                PatchPortraitHarmony(typeof(NativePortraitIdentityPatch.ImageIdentifierPatch), true);
                PatchPortraitHarmony(typeof(PortraitPatch.TextureSetterPatch), true);
                PatchPortraitHarmony(typeof(PortraitPatch.CharacterTableauRenderPatch), true);
                PatchPortraitHarmony(typeof(PortraitPatch.OnRenderPatch), true);
                PatchPortraitHarmony(typeof(PortraitZoomButtonPatch), true);
                PatchPortraitHarmony(typeof(MovieDiagnosticsPatch), false);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Portrait Harmony setup failed: " + ex);
                InformationManager.DisplayMessage(new InformationMessage("[Bannerlord Reign] Portrait patches could not load: " + ex.Message, Color.FromUint(0xFFFF6600)));
            }

            try
            {
                _uiExtender = UIExtender.Create("Reign");
                _uiExtender.Register(typeof(SubModule).Assembly);
                _uiExtender.Enable();
            }
            catch (Exception ex)
            {
                ReignLog.Warn("UIExtender setup failed: " + ex.Message);
                InformationManager.DisplayMessage(new InformationMessage("[Bannerlord Reign] Conversation portrait UI disabled because UIExtenderEx is not available.", Color.FromUint(0xFFFF6600)));
            }
        }

        private void PatchPortraitHarmony(Type patchType, bool required)
        {
            try
            {
                _portraitHarmony.CreateClassProcessor(patchType).Patch();
                ReignLog.Info("Portrait Harmony patch loaded: " + patchType.FullName);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Portrait Harmony patch failed for " + patchType.FullName + ": " + ex);
                if (required)
                {
                    InformationManager.DisplayMessage(new InformationMessage("[Bannerlord Reign] Portrait patch failed: " + patchType.Name + ". See rgl_log.txt.", Color.FromUint(0xFFFF6600)));
                }
            }
        }

    }
}
