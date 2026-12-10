using System;
using System.Linq;
using HarmonyLib;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignMilitaryServiceEligibility
    {
        private static readonly Lazy<Action<HeroSpawnCampaignBehavior, Clan, bool>> NativeSpawnParties = new Lazy<Action<HeroSpawnCampaignBehavior, Clan, bool>>(
            () => AccessTools.MethodDelegate<Action<HeroSpawnCampaignBehavior, Clan, bool>>(
                AccessTools.Method(typeof(HeroSpawnCampaignBehavior), "ConsiderSpawningLordParties", new[] { typeof(Clan), typeof(bool) })
                ?? throw new MissingMethodException(typeof(HeroSpawnCampaignBehavior).FullName, "ConsiderSpawningLordParties")));

        private static bool Live => NativeCampaign.Current?.GameStarted == true && !ReignCampaignInitializationGate.IsPending
            && !ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress;

        private static bool IsNpcRealm(Clan clan) => clan?.Kingdom != null && clan != Clan.PlayerClan
            && clan.Kingdom.RulingClan != Clan.PlayerClan;

        internal static int? PeacetimePartyLimit(Clan clan) => IsNpcRealm(clan)
            && !ReignMilitaryReadiness.AtWar(clan.Kingdom)
                ? ReignWarEconomyPolicy.PeacetimeLordPartyLimit(clan.Fiefs.Count > 0) : (int?)null;

        // Player-directed establishment and native initial/quest factories retain their own rules.
        internal static bool CanEstablishNpcParty(Hero hero)
        {
            if (hero == null || ReignServices.TemporaryPartyGuest?.ReservesGuestService(hero) == true)
                return false;
            var clan = hero.Clan;
            if (!IsNpcRealm(clan)) return true;
            if (!hero.CanLeadParty()) return false;
            int? peaceLimit = PeacetimePartyLimit(clan);
            return peaceLimit.HasValue
                ? clan.WarPartyComponents.Count(component => IsActiveLordParty(clan, component.MobileParty)) < peaceLimit.Value
                : clan.IsUnderMercenaryService || clan.Fiefs.Count > 0;
        }

        private static bool IsActiveLordParty(Clan clan, MobileParty party) => party?.IsActive == true
            && party.IsLordParty && !party.IsDisbanding && party.ActualClan == clan;

        private static bool CanStandDown(MobileParty party) => !party.IsMainParty && !party.IsCurrentlyUsedByAQuest
            && !party.IsCurrentlyAtSea && party.MapEvent == null && party.Army == null && party.BesiegedSettlement == null
            && party.CurrentSettlement?.IsUnderSiege != true && party.CurrentSettlement?.IsUnderRaid != true
            && (party.LeaderHero == null || ReignServices.CampaignCommand?.ActiveOrderFor(party.LeaderHero.StringId) == null);

        internal static void StandDownPeacetimeParties()
        {
            if (!Live) return;
            foreach (var realm in Kingdom.All.Where(x => !x.IsEliminated && x.RulingClan != Clan.PlayerClan
                         && !ReignMilitaryReadiness.AtWar(x)))
            foreach (var clan in realm.Clans)
            {
                int limit = ReignWarEconomyPolicy.PeacetimeLordPartyLimit(clan.Fiefs.Count > 0);
                var excess = clan.WarPartyComponents.Select(x => x.MobileParty)
                    .Where(x => IsActiveLordParty(clan, x))
                    .OrderByDescending(x => clan.Leader != null && x.LeaderHero == clan.Leader)
                    .ThenByDescending(x => x.MemberRoster.TotalManCount)
                    .ThenBy(x => x.StringId, StringComparer.Ordinal).Skip(limit).ToArray();
                foreach (var party in excess)
                    if (CanStandDown(party)) DisbandPartyAction.StartDisband(party);
            }
        }

        internal static void WarDeclared(IFaction first, IFaction second, DeclareWarAction.DeclareWarDetail detail)
        {
            if (!Live || !(first is Kingdom attacker) || !(second is Kingdom defender) || !attacker.IsAtWarWith(defender)) return;
            var spawnBehavior = NativeCampaign.Current.GetCampaignBehavior<HeroSpawnCampaignBehavior>();
            if (spawnBehavior == null) return;
            try
            {
                var spawn = NativeSpawnParties.Value;
                foreach (var clan in attacker.Clans.Concat(defender.Clans)
                             .Where(x => IsNpcRealm(x) && !x.IsEliminated && (x.Fiefs.Count > 0 || x.IsUnderMercenaryService)).ToArray())
                {
                    // Native already loops across its vacant slots, enforcing commander and budget checks.
                    try { spawn(spawnBehavior, clan, false); }
                    catch (Exception ex) { ReignLog.Exception("Wartime party mobilization for " + clan.StringId, ex); }
                }
            }
            catch (Exception ex) { ReignLog.Exception("Binding native wartime party mobilization", ex); }
        }

        internal static bool CanReceiveKingdomSupport(Clan clan)
        {
            if (clan?.Kingdom == null || clan.Fiefs.Count == 0 || !ReignMilitaryReadiness.AtWar(clan.Kingdom)) return false;
            return clan.WarPartyComponents.Any(component => IsServingParty(clan, component.MobileParty));
        }

        private static bool IsServingParty(Clan clan, MobileParty party)
        {
            var leader = party?.LeaderHero;
            // An empty army rebuilding its roster still serves; no minimum troop purchase is required.
            return ServingPartyFacts(party?.IsActive == true, party?.IsLordParty == true,
                party?.IsDisbanding == true, party?.ActualClan == clan,
                party?.MapFaction == clan.Kingdom, leader != null && leader.Clan == clan
                    && leader.IsAlive && !leader.IsPrisoner && leader.PartyBelongedTo == party);
        }

        internal static bool ServingPartyFacts(bool active, bool military, bool disbanding,
            bool sameClan, bool sameKingdom, bool availableLeader)
            => active && military && !disbanding && sameClan && sameKingdom && availableLeader;
    }
}
