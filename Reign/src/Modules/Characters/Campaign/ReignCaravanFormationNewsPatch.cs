using System;
using HarmonyLib;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;

namespace Reign.Client.Characters.Campaign
{
    internal static class ReignCaravanFormationNewsPatch
    {
        private static Harmony _harmony;
        [ThreadStatic] private static FundingAttempt _current;

        private sealed class FundingAttempt
        {
            internal FundingAttempt(Hero buyer, FundingAttempt previous)
            {
                Buyer = buyer;
                OpeningGold = buyer.Gold;
                Previous = previous;
            }

            internal Hero Buyer { get; }
            internal int OpeningGold { get; }
            internal FundingAttempt Previous { get; }
            internal MobileParty Caravan { get; set; }
            internal Settlement Town { get; set; }
            internal Hero Captain { get; set; }
        }

        internal static void Apply()
        {
            if (_harmony != null) return;
            var confirmation = AccessTools.Method(typeof(CaravanConversationsCampaignBehavior),
                "conversation_magistrate_form_a_caravan_accept_on_consequence", Type.EmptyTypes);
            var formation = AccessTools.Method(typeof(CaravanPartyComponent), nameof(CaravanPartyComponent.CreateCaravanParty),
                new[] { typeof(Hero), typeof(Settlement), typeof(PartyTemplateObject), typeof(bool), typeof(Hero), typeof(ItemRoster), typeof(bool) });
            if (confirmation?.ReturnType != typeof(void) || formation?.ReturnType != typeof(MobileParty))
            {
                ReignLog.Warn("Native player caravan funding binding unavailable. Caravan formation news is disabled.");
                return;
            }

            var harmony = new Harmony("com.bannerlordreign.caravan_formation_news");
            var patches = typeof(ReignCaravanFormationNewsPatch);
            harmony.Patch(confirmation,
                prefix: new HarmonyMethod(patches, nameof(BeginFunding)),
                postfix: new HarmonyMethod(patches, nameof(CompleteFunding)),
                finalizer: new HarmonyMethod(patches, nameof(EndFailedFunding)));
            harmony.Patch(formation, postfix: new HarmonyMethod(patches, nameof(CaptureNativeFormation)));
            _harmony = harmony;
        }

        internal static void Unapply()
        {
            _harmony?.UnpatchAll(_harmony.Id);
            _harmony = null;
        }

        private static void BeginFunding(out FundingAttempt __state)
        {
            var buyer = Hero.MainHero;
            __state = buyer == null ? null : new FundingAttempt(buyer, _current);
            if (__state != null) _current = __state;
        }

        private static void CaptureNativeFormation(Hero __0, Settlement __1, Hero __4, MobileParty __result)
        {
            var attempt = _current;
            if (attempt == null || attempt.Caravan != null || attempt.Buyer != __0 || __1?.Town == null
                || __4 == null || __4.Clan != __0.Clan || __result?.LeaderHero != __4) return;
            attempt.Caravan = __result;
            attempt.Town = __1;
            attempt.Captain = __4;
        }

        private static void CompleteFunding(FundingAttempt __state)
        {
            if (__state == null || _current != __state) return;
            _current = __state.Previous;
            // Native creation precedes payment. Publish only from the completed player confirmation.
            if (__state.Caravan == null || __state.Buyer.Gold >= __state.OpeningGold) return;
            try
            {
                ReignServices.WorldHistory?.RecordCaravanFormation(__state.Caravan, __state.Buyer, __state.Captain, __state.Town);
            }
            catch (Exception error) { ReignLog.Exception("Caravan formation news", error); }
        }

        private static void EndFailedFunding(FundingAttempt __state)
        {
            if (__state != null && _current == __state) _current = __state.Previous;
        }
    }
}
