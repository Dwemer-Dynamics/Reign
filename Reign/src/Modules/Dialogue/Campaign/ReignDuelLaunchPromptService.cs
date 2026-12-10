using System;
using Reign.Client.Characters.Campaign;
using Reign.Client.Dialogue.UI;
using Reign.Client.Platform.Integration;
using Reign.Client.UI;
using Reign.Client.WorldSimulation.UI;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;

namespace Reign.Client.Dialogue.Campaign
{
    internal static class ReignDuelLaunchPromptService
    {
        private static string _promptActionId;

        internal static void CampaignEnded()
        {
            _promptActionId = null;
            ReignDuelService.CampaignEnded();
        }

        public static void Tick()
        {
            if (_promptActionId != null || !ReignDuelService.HasPendingDuel || !CanPromptOnCampaignMap())
                return;

            if (ReignDuelService.TryGetFirstPendingDuel(out ReignDuelIntent intent))
                ShowStartInquiry(intent);
        }

        private static bool CanPromptOnCampaignMap()
        {
            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
            var party = MobileParty.MainParty;
            if (campaign == null || Hero.MainHero == null || party == null || Mission.Current != null
                || party.IsTransitionInProgress || party.MapEvent != null
                || (party.CurrentSettlement == null && (PlayerEncounter.Current != null || PlayerEncounter.LocationEncounter != null)))
                return false;

            if (ReignIndividualChatScreenManager.IsOpen || ReignPartyChatScreenManager.IsOpen || ReignSocialEventScreenManager.IsOpen
                || CharacterObject.OneToOneConversationCharacter != null || campaign.ConversationManager?.IsConversationInProgress == true)
                return false;

            string topName = ScreenManager.TopScreen?.GetType().Name ?? string.Empty;
            return topName.IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void ShowStartInquiry(ReignDuelIntent intent)
        {
            _promptActionId = intent.ActionId;
            string mode = ReignDuelModePolicy.DisplayName(intent.Mode);
            string text = intent.OpponentName + " has accepted a " + mode + ". Start the duel now?";
            ReignLog.Info("Showing duel launch prompt action=" + intent.ActionId + " opponent=" + intent.OpponentHeroStringId + " mode=" + intent.Mode);

            InformationManager.ShowInquiry(new InquiryData(
                "Bannerlord Reign Duel", text, true, true, "Start Duel", "Cancel",
                () => ResolveInquiry(intent, true),
                () => ResolveInquiry(intent, false),
                string.Empty, 0f, null, null), true);
        }

        private static void ResolveInquiry(ReignDuelIntent intent, bool start)
        {
            if (_promptActionId != intent.ActionId
                || !ReignDuelService.TryGetPendingDuel(intent.ActionId, out ReignDuelIntent current)
                || !ReferenceEquals(current, intent))
                return;

            _promptActionId = null;
            if (!start)
            {
                ReignDuelService.CancelPendingDuel(intent.ActionId);
                return;
            }

            if (!TryLaunchDuel(intent, out string error))
                ReignDuelService.FailPendingDuel(intent, "Could not start the duel: " + error, "duel_launch_failed");
        }

        internal static bool TryLaunchDuel(ReignDuelIntent intent, out string error)
        {
            Hero opponent = intent.OpponentHero;
            Hero player = Hero.MainHero;
            MobileParty party = MobileParty.MainParty;
            if (player == null || player.IsPrisoner || player.IsWounded || party == null || party.MapEvent != null
                || party.SiegeEvent != null || party.BesiegerCamp != null || party.IsTransitionInProgress || Mission.Current != null)
            {
                error = "you cannot duel while wounded, captive, or occupied by another encounter";
                return false;
            }

            if (opponent?.CharacterObject == null || opponent == player || !opponent.IsAlive
                || opponent.IsPrisoner || opponent.IsWounded || opponent.PartyBelongedTo?.MapEvent != null)
            {
                error = "the opponent is no longer available to duel";
                return false;
            }

            Settlement settlement = party.CurrentSettlement;
            if (settlement == null)
                return ReignFieldDuelMission.TryOpen(intent, opponent, party, out error);

            Location arena = settlement.IsTown ? settlement.LocationComplex?.GetLocationWithId("arena") : null;
            if (arena == null || PlayerEncounter.LocationEncounter?.Settlement != settlement || settlement.IsUnderSiege)
            {
                error = "this settlement has no available arena. You can also duel on open land";
                return false;
            }

            if (opponent.CurrentSettlement != settlement && opponent.PartyBelongedTo != party)
            {
                error = "the opponent is no longer here";
                return false;
            }

            return TryLaunchTownArenaDuel(intent, opponent, settlement, arena, out error);
        }

        private static bool TryLaunchTownArenaDuel(ReignDuelIntent intent, Hero opponent, Settlement settlement, Location arena, out string error)
        {
            error = string.Empty;
            string scene = arena.GetSceneName(settlement.Town.GetWallLevel());
            if (string.IsNullOrWhiteSpace(scene))
            {
                error = "the arena scene was empty for " + settlement.Name;
                return false;
            }

            Mission duelMission = null;
            try
            {
                ReignDuelCombatPatches.Apply();
                ReignDuelService.MarkActive(intent.ActionId);
                float health = Math.Max(intent.PlayerHealth, intent.OpponentHealth);
                duelMission = (Mission)CampaignMission.OpenArenaDuelMission(
                    scene, arena, opponent.CharacterObject, false, false,
                    character => OnNativeArenaDuelEnded(intent, character), health);
                ReignDuelMissionBehavior.EnableCombatExperience(duelMission, intent);
                duelMission.AddMissionBehavior(new ReignArenaDuelEquipmentBehavior(
                    opponent.CharacterObject, settlement.Culture?.DuelPresetEquipmentRoster?.AllEquipments));

                if (ReignDuelModePolicy.IsTrainingTogether(intent.Mode))
                    InformationManager.DisplayMessage(new InformationMessage("[Bannerlord Reign] Training together: press Tab to stop training."));

                InformationManager.DisplayMessage(new InformationMessage("[Bannerlord Reign] The duel begins in the arena at " + settlement.Name + ".", Color.FromUint(0xFFFFD36A)));
                ReignLog.Info("Native arena duel launched action=" + intent.ActionId + " opponent=" + opponent.StringId + " settlement=" + settlement.StringId + " scene=" + scene);
                return true;
            }
            catch (Exception ex)
            {
                ReignDuelService.MarkInactive(intent.ActionId);
                duelMission?.EndMission();
                error = ex.Message;
                ReignLog.Warn("Native arena duel launch failed action=" + intent.ActionId + ": " + ex);
                return false;
            }
        }

        private static void OnNativeArenaDuelEnded(ReignDuelIntent intent, CharacterObject callbackCharacter)
        {
            try
            {
                Hero callbackHero = callbackCharacter?.HeroObject;
                ReignLog.Info("Native arena duel callback action=" + intent.ActionId + " callbackHero=" + (callbackHero?.StringId ?? "null"));
                ReignDuelService.CompleteDuelFromMapMission(intent, callbackHero, "native_arena_duel_callback");
            }
            catch (Exception ex)
            {
                ReignDuelService.Complete(intent.ActionId);
                ReignLog.Warn("Native arena duel callback failed action=" + intent.ActionId + ": " + ex);
            }
        }
    }
}
