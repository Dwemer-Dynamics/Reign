using System;
using System.Linq;
using SandBox;
using SandBox.Missions.MissionLogics;
using SandBox.Missions.MissionLogics.Arena;
using SandBox.View.Missions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.AgentOrigins;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.Missions.Handlers;
using TaleWorlds.MountAndBlade.Source.Missions;
using TaleWorlds.MountAndBlade.View;
using TaleWorlds.MountAndBlade.View.MissionViews;
using Reign.Client.Platform.Integration;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.Characters.Campaign
{
    internal sealed class ReignFieldDuelMission : MissionLogic
    {
        internal const string MissionName = "ReignFieldDuel";
        private const float NearbyPartyDistance = 4f;
        private readonly ReignDuelIntent _intent;
        private readonly Hero _opponent;
        private readonly NativeCampaign _campaign;
        private readonly MobileParty _party;
        private readonly CampaignVec2 _origin;
        private Agent _playerAgent;
        private Agent _opponentAgent;
        private bool _ready;
        private bool _closeAfterLoad;
        private string _finishReason;
        private Hero _winner;

        private ReignFieldDuelMission(ReignDuelIntent intent, Hero opponent, NativeCampaign campaign, MobileParty party)
        {
            _intent = intent;
            _opponent = opponent;
            _campaign = campaign;
            _party = party;
            _origin = party.Position;
        }

        internal static bool TryOpen(ReignDuelIntent intent, Hero opponent, MobileParty party, out string error)
        {
            var campaign = NativeCampaign.Current;
            if (campaign?.MapSceneWrapper == null || Settlement.CurrentSettlement != null
                || PlayerEncounter.Current != null || PlayerEncounter.LocationEncounter != null)
            {
                error = "finish the current encounter before starting a field duel";
                return false;
            }

            if (!party.Position.IsOnLand || party.IsCurrentlyAtSea)
            {
                error = "field duels can only start on land";
                return false;
            }

            MobileParty opponentParty = opponent.PartyBelongedTo;
            if (opponentParty != party && (opponent.CurrentSettlement != null || opponentParty?.IsActive != true
                || opponentParty.CurrentSettlement != null || opponentParty.SiegeEvent != null || opponentParty.IsCurrentlyAtSea
                || opponentParty.IsTransitionInProgress || !opponentParty.Position.IsOnLand
                || opponentParty.Position.Distance(party.Position) > NearbyPartyDistance))
            {
                error = "the opponent is no longer nearby on the campaign map";
                return false;
            }

            var field = new ReignFieldDuelMission(intent, opponent, campaign, party);
            try
            {
                var patch = campaign.MapSceneWrapper.GetMapPatchAtPosition(field._origin);
                string scene = campaign.Models.SceneModel.GetBattleSceneForMapPatch(patch, isNavalEncounter: false);
                var sceneData = GameSceneDataManager.Instance.SingleplayerBattleScenes
                    .FirstOrDefault(candidate => !candidate.IsNaval && candidate.SceneID == scene);
                if (string.IsNullOrEmpty(sceneData.SceneID))
                {
                    error = "Bannerlord could not find a field scene for this location";
                    return false;
                }

                // The native selector can fall back to an unrelated random scene.
                if (!sceneData.MapIndices.Contains(patch.sceneIndex))
                {
                    campaign.MapSceneWrapper.GetEnvironmentTerrainTypesCount(field._origin, out var terrain);
                    if (sceneData.Terrain != terrain)
                    {
                        error = "Bannerlord could not find a field scene for this terrain";
                        return false;
                    }
                }

                var initializer = SandBoxMissions.CreateSandBoxMissionInitializerRecord(scene, string.Empty, false, DecalAtlasGroup.Battle);
                initializer.SceneHasMapPatch = true;
                initializer.PatchCoordinates = patch.normalizedCoordinates;
                initializer.PatchEncounterDir = Vec2.Forward;

                ReignDuelCombatPatches.Apply();
                ReignDuelService.MarkActive(intent.ActionId);
                MissionState.OpenNew(MissionName, initializer, _ => new MissionBehavior[]
                {
                    new MissionOptionsComponent(),
                    new MissionHardBorderPlacer(),
                    new MissionBoundaryPlacer(),
                    new AgentHumanAILogic(),
                    new ArenaAgentStateDeciderLogic(),
                    new EquipmentControllerLeaveLogic(),
                    field
                });
                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                ReignDuelService.MarkInactive(intent.ActionId);
                error = "Bannerlord could not open the field duel";
                ReignLog.Warn("Field duel launch failed action=" + intent.ActionId + ": " + ex);
                return false;
            }
        }

        public override void AfterStart()
        {
            try
            {
                if (!TryFindSpawnPositions(out Vec3 playerPosition, out Vec3 opponentPosition))
                    throw new InvalidOperationException("the field scene has no suitable pair of positions on its navigation mesh");

                Mission.SetMissionMode(MissionMode.Duel, true);
                Hero player = Hero.MainHero;
                Team ally = Mission.Teams.Add(BattleSideEnum.Defender, player.MapFaction.Color, player.MapFaction.Color2, null, true, false, true);
                Team enemy = Mission.Teams.Add(BattleSideEnum.Attacker, _opponent.MapFaction.Color, _opponent.MapFaction.Color2, null, true, false, true);
                Mission.PlayerTeam = ally;
                ReignDuelMissionBehavior.EnableCombatExperience(Mission, _intent);

                Vec2 direction = (opponentPosition.AsVec2 - playerPosition.AsVec2).Normalized();
                _playerAgent = SpawnDuelist(player, ally, playerPosition, direction, _intent.PlayerHealth, AgentControllerType.Player);
                _opponentAgent = SpawnDuelist(_opponent, enemy, opponentPosition, -direction, _intent.OpponentHealth, AgentControllerType.AI);
                _opponentAgent.SetWatchState(Agent.WatchState.Alarmed);
                _opponentAgent.SetTargetAgent(_playerAgent);
                _ready = true;

                string message = ReignDuelModePolicy.IsTrainingTogether(_intent.Mode)
                    ? "Training together. Hold Tab to finish."
                    : "The duel begins here. Hold Tab to leave.";
                InformationManager.DisplayMessage(new InformationMessage("[Bannerlord Reign] " + message, Color.FromUint(0xFFFFD36A)));
                ReignLog.Info($"Field duel started action={_intent.ActionId} scene={Mission.SceneName} terrain={Mission.TerrainType} origin={_origin} player={_playerAgent.Index} opponent={_opponentAgent.Index}");
            }
            catch (Exception ex)
            {
                _closeAfterLoad = true;
                ReignLog.Warn("Field duel setup failed action=" + _intent.ActionId + ": " + ex);
                ReignDuelService.FailPendingDuel(_intent, "Could not start the field duel on this terrain.", "duel_field_setup_failed");
            }
        }

        public override void OnAfterMissionLoadingFinished()
        {
            if (_ready) Mission.OnInitialSpawnCompleted();
        }

        public override void OnMissionTick(float dt)
        {
            if (_closeAfterLoad)
            {
                Mission.EndMission();
                return;
            }

            if (!_ready || _finishReason != null || Mission.MissionEnded || _intent.Lethal
                || !_playerAgent.IsActive() || !_opponentAgent.IsActive())
                return;

            bool playerReachedStopHealth = _playerAgent.Health < _intent.PlayerHealth
                && _playerAgent.Health <= _intent.TrainingStopHealth;
            bool opponentReachedStopHealth = _opponentAgent.Health < _intent.OpponentHealth
                && _opponentAgent.Health <= _intent.TrainingStopHealth;
            if (!playerReachedStopHealth && !opponentReachedStopHealth) return;

            if (playerReachedStopHealth != opponentReachedStopHealth && !ReignDuelModePolicy.IsTrainingTogether(_intent.Mode))
                _winner = playerReachedStopHealth ? _opponent : Hero.MainHero;

            _finishReason = "field_duel_stop_health";
            Mission.EndMission();
        }

        public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow killingBlow)
        {
            if (!_ready || _finishReason != null || Mission.MissionEnded
                || (affectedAgent != _playerAgent && affectedAgent != _opponentAgent))
                return;

            _finishReason = "field_duel_agent_removed";
            Agent remaining = affectedAgent == _opponentAgent ? _playerAgent : _opponentAgent;
            if ((agentState == AgentState.Unconscious || agentState == AgentState.Killed) && remaining.IsActive()
                && !ReignDuelModePolicy.IsTrainingTogether(_intent.Mode))
                _winner = remaining == _playerAgent ? Hero.MainHero : _opponent;

            InformationManager.DisplayMessage(new InformationMessage("[Bannerlord Reign] The duel has ended. Hold Tab to return to the campaign map."));
        }

        protected override void OnEndMission()
        {
            if (!ReferenceEquals(NativeCampaign.Current, _campaign) || !ReignDuelService.IsActiveDuel(_intent.ActionId))
                return;

            try
            {
                if (_ready)
                    ReignDuelService.CompleteDuelFromMapMission(_intent, _winner, _finishReason ?? "field_duel_left");
                else
                    ReignDuelService.FailPendingDuel(_intent, "The field duel closed before the fighters were ready.", "duel_field_setup_failed");
            }
            catch (Exception ex)
            {
                ReignDuelService.Complete(_intent.ActionId);
                ReignLog.Warn("Field duel completion failed action=" + _intent.ActionId + ": " + ex);
            }
        }

        public override void OnMissionStateFinalized()
        {
            if (!ReferenceEquals(NativeCampaign.Current, _campaign) || MobileParty.MainParty != _party)
                return;

            ReignLog.Info($"Field duel returned action={_intent.ActionId} scene={Mission.SceneName} samePosition={_party.Position == _origin} position={_party.Position} settlement={_party.CurrentSettlement?.StringId ?? "none"} encounter={PlayerEncounter.Current != null}");
        }

        private Agent SpawnDuelist(Hero hero, Team team, Vec3 position, Vec2 direction, float health, AgentControllerType controller)
        {
            CharacterObject character = hero.CharacterObject;
            Equipment equipment = character.FirstBattleEquipment;
            EquipmentElement backupWeapon = ReignArenaDuelEquipmentBehavior.FindPracticeWeapon(hero.Culture?.DuelPresetEquipmentRoster?.AllEquipments);
            if (backupWeapon.IsEmpty)
                backupWeapon = ReignArenaDuelEquipmentBehavior.FindPracticeWeapon(Hero.MainHero.Culture?.DuelPresetEquipmentRoster?.AllEquipments);
            equipment = ReignArenaDuelEquipmentBehavior.WithMeleeWeapon(equipment, backupWeapon) ?? equipment;
            var data = new AgentBuildData(character)
                .Team(team).Controller(controller).InitialPosition(position).InitialDirection(direction)
                .BodyProperties(character.GetBodyPropertiesMax(false)).NoHorses(true).Equipment(equipment)
                .TroopOrigin(new DuelAgentOrigin(character));

            Agent agent = Mission.SpawnAgent(data);
            agent.BaseHealthLimit = health;
            agent.HealthLimit = health;
            agent.Health = health;
            agent.FadeIn();
            agent.WieldInitialWeapons();
            return agent;
        }

        private bool TryFindSpawnPositions(out Vec3 player, out Vec3 opponent)
        {
            player = opponent = Vec3.Invalid;
            if (Mission.IsBattleSpawnPathSelectorInitialized)
            {
                WorldFrame path = Mission.GetSpawnPathFrame(BattleSideEnum.Defender);
                if (path.Origin.IsValid && TryFindSpawnPair(path.Origin.GetGroundVec3(), path.Rotation.f.AsVec2, out player, out opponent))
                    return true;
            }

            return Mission.GetPatchSceneEncounterPosition(out Vec3 center)
                && TryFindSpawnPair(center, Vec2.Forward, out player, out opponent);
        }

        private bool TryFindSpawnPair(Vec3 center, Vec2 facing, out Vec3 player, out Vec3 opponent)
        {
            player = opponent = Vec3.Invalid;
            facing = facing.Normalized();
            if (!TryGround(center, out Vec3 ground)) return false;

            for (int index = 0; index < 4; index++)
            {
                Vec3 offset = new Vec3(facing * 4f);
                if (TryGround(ground - offset, out player) && TryGround(ground + offset, out opponent)
                    && Math.Abs(player.z - ground.z) < 1.5f && Math.Abs(opponent.z - ground.z) < 1.5f)
                {
                    var playerLocation = new WorldPosition(Mission.Scene, player);
                    var opponentLocation = new WorldPosition(Mission.Scene, opponent);
                    if (Mission.Scene.GetPathDistanceBetweenPositions(ref playerLocation, ref opponentLocation, 0f, out _))
                        return true;
                }

                facing.RotateCCW((float)Math.PI / 4f);
            }

            return false;
        }

        private bool TryGround(Vec3 position, out Vec3 ground)
        {
            ground = Vec3.Invalid;
            if (!Mission.IsPositionInsideBoundaries(position.AsVec2)) return false;
            var location = new WorldPosition(Mission.Scene, UIntPtr.Zero, position, hasValidZ: false);
            if (location.GetNavMesh() == UIntPtr.Zero) return false;
            ground = location.GetNavMeshVec3();
            return ground.IsValid;
        }

        private sealed class DuelAgentOrigin : SimpleAgentOrigin, IAgentOriginBase
        {
            internal DuelAgentOrigin(CharacterObject character) : base(character) { }

            // Only the agreed duel result may apply a campaign death or capture.
            void IAgentOriginBase.SetKilled() { }
            IBattleCombatant IAgentOriginBase.BattleCombatant => null;
        }
    }

    [ViewCreatorModule]
    public static class ReignFieldDuelViews
    {
        [ViewMethod(ReignFieldDuelMission.MissionName)]
        public static MissionView[] Create(Mission mission) => new MissionView[]
        {
            new MissionCampaignView(),
            new MissionSingleplayerViewHandler(),
            ViewCreator.CreateMissionSingleplayerEscapeMenu(CampaignOptions.IsIronmanMode),
            ViewCreator.CreateOptionsUIHandler(),
            ViewCreator.CreateMissionAgentStatusUIHandler(mission),
            ViewCreator.CreateMissionMainAgentEquipmentController(mission),
            ViewCreator.CreateMissionAgentLockVisualizerView(mission),
            ViewCreator.CreateMissionLeaveView(),
            new MissionCampaignBattleSpectatorView(),
            ViewCreator.CreatePhotoModeView()
        };
    }
}
