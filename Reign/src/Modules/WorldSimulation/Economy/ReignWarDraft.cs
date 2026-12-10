using System.Collections.Generic;
using System.Linq;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Platform.Integration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignWarDraft
    {
        internal static Dictionary<Kingdom, double> Deadlines(double now)
        {
            var deadlines = new Dictionary<Kingdom, double>();
            var kingdoms = Kingdom.All.Where(x => !x.IsEliminated).ToArray();
            for (int i = 0; i < kingdoms.Length; i++)
                for (int j = i + 1; j < kingdoms.Length; j++)
                {
                    var first = kingdoms[i];
                    var second = kingdoms[j];
                    var stance = first.GetStanceWith(second);
                    if (!stance.IsAtWar) continue;
                    double start = stance.WarStartDate.ToDays;
                    if (!ReignWarEconomyPolicy.WarDraftActive(start, now)) continue;
                    double end = start + ReignWarEconomyPolicy.WarDraftDays;
                    ExtendDeadline(deadlines, first, end);
                    ExtendDeadline(deadlines, second, end);
                }
            return deadlines;
        }

        private static void ExtendDeadline(Dictionary<Kingdom, double> deadlines, Kingdom kingdom, double end)
        {
            if (!deadlines.TryGetValue(kingdom, out double prior) || prior < end)
                deadlines[kingdom] = end;
        }

        internal static bool CanRefill(Settlement settlement)
        {
            if (settlement?.IsTown == true) return !settlement.Town.InRebelliousState && !settlement.IsUnderSiege;
            var village = settlement?.Village;
            return village?.VillageState == Village.VillageStates.Normal && village.Bound?.Town?.InRebelliousState != true;
        }

        private static bool Eligible(Hero notable) => notable.IsAlive && !notable.IsPrisoner && notable.CanHaveRecruits;

        internal static int Vacancies(Settlement settlement) => settlement.Notables.Where(Eligible)
            .Sum(x => x.VolunteerTypes?.Count(t => t == null) ?? 0);

        internal static void Refill()
        {
            var campaign = NativeCampaign.Current;
            if (campaign?.GameStarted != true || ReignCampaignInitializationGate.IsPending
                || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress) return;
            var deadlines = Deadlines(CampaignTime.Now.ToDays);
            if (deadlines.Count == 0) return;
            var model = campaign.Models.VolunteerModel;
            foreach (var settlement in Settlement.All)
            {
                if (!CanRefill(settlement)) continue;
                var owner = settlement.OwnerClan?.Kingdom;
                if (owner == null || !deadlines.ContainsKey(owner)) continue;
                foreach (var notable in settlement.Notables)
                {
                    var slots = notable.VolunteerTypes;
                    if (!Eligible(notable) || slots == null || System.Array.IndexOf(slots, null) < 0) continue;
                    var recruit = model.GetBasicVolunteer(notable);
                    if (recruit == null) continue;
                    for (int i = 0; i < slots.Length; i++)
                        if (slots[i] == null) slots[i] = recruit;
                }
            }
        }
    }
}
