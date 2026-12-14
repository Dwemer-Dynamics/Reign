using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Shared;
using Reign.Client.Platform.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Persistence.Campaign;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignGarrisonReserves
    {
        private static EconomyGarrisonReserveState State => ReignWarEconomyTransactions.State?.GarrisonReserves;
        private static double Now => CampaignTime.Now.ToDays;
        private static bool Live => State != null && NativeCampaign.Current?.GameStarted == true && Hero.MainHero != null
            && !ReignCampaignInitializationGate.IsPending && !ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress;

        private static EconomyGarrisonReserve Find(Town town)
            => town?.OwnerClan != null && State?.Forts.TryGetValue(town.Settlement.StringId, out var row) == true
                && row.Owner == town.OwnerClan.StringId ? row : null;

        internal static Town Holding(MobileParty party)
        {
            var town = party?.GarrisonPartyComponent?.Settlement?.Town;
            return town != null && town.GarrisonParty == party ? town : null;
        }

        internal static int OutsideCount(Town town) => Find(town)?.Outside.Sum(x => x.Number) ?? 0;
        internal static int TotalCount(Town town) => (town?.GarrisonParty?.MemberRoster.TotalManCount ?? 0) + OutsideCount(town);
        private static bool Safe(Town town, bool atSiegeStart = false) => town != null
            && (!town.IsUnderSiege || atSiegeStart) && town.Settlement.Party.MapEvent == null
            && (town.GarrisonParty == null || town.GarrisonParty.IsActive && town.GarrisonParty.MapEvent == null
                && !town.GarrisonParty.IsCurrentlyUsedByAQuest);

        private static List<EconomyReserveTroop> ReadStanding(TroopRoster roster)
            => roster.GetTroopRoster().Where(x => x.Character != null && !x.Character.IsHero && x.Number > 0)
                .OrderBy(x => x.Character.StringId, StringComparer.Ordinal).Select(x => new EconomyReserveTroop
                { Character = x.Character.StringId, Number = x.Number, Wounded = x.WoundedNumber, Xp = x.Xp }).ToList();

        private static void Remember(EconomyGarrisonReserve row, IEnumerable<EconomyReserveTroop> standing)
            => row.LastStanding = standing.ToDictionary(x => x.Character, x => x.Number, StringComparer.Ordinal);

        private static CharacterObject Resolve(string id) => MBObjectManager.Instance.GetObject<CharacterObject>(id);

        // Native rosters own actual defenders. Every transfer first resolves all troop types;
        // rollback restores both roster counts and metadata before the ledger can advance.
        private static bool Move(TroopRoster roster, IReadOnlyList<EconomyReserveTroop> moved, int direction)
        {
            if (moved.Count == 0) return true;
            var entries = moved.Select(x => (Troop: Resolve(x.Character), Entry: x)).ToArray();
            if (entries.Any(x => x.Troop == null)) return false;
            var before = roster.GetTroopRoster().ToArray();
            int beforeCount = roster.TotalManCount;
            try
            {
                foreach (var item in entries)
                {
                    var x = item.Entry;
                    roster.AddToCounts(item.Troop, direction * x.Number, false, direction * x.Wounded, direction * x.Xp);
                }
                if (roster.TotalManCount != beforeCount + direction * moved.Sum(x => x.Number))
                    throw new InvalidOperationException("The native garrison roster rejected a reserve transfer.");
                return true;
            }
            catch (Exception ex)
            {
                roster.Clear();
                foreach (var x in before)
                    roster.AddToCounts(x.Character, x.Number, false, x.WoundedNumber, x.Xp);
                ReignLog.Warn("Garrison reserve transfer restored: " + ex.Message);
                return false;
            }
        }

        private static EconomyReserveTroop Part(EconomyReserveTroop troop, int count, int wounded, int batch = 0)
            => new EconomyReserveTroop { Character = troop.Character, Number = count, Wounded = wounded,
                Xp = (int)((long)troop.Xp * count / troop.Number), Batch = batch };

        // Shuffling individual slot indices gives a fixed, unbiased draw, even when
        // one troop type occupies most of the garrison or the garrison has wounded troops.
        private static int[] ShuffledSlots(int count, int seed)
        {
            var slots = Enumerable.Range(0, count).ToArray();
            var random = new Random(seed);
            for (int i = slots.Length - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (slots[i], slots[j]) = (slots[j], slots[i]);
            }
            return slots;
        }

        private static int Seed(string id, long sequence)
            => unchecked((int)ReignKingdomEventRollerCore.StableHash(id, (int)sequence, "garrison-reserve"));

        private static bool StandDown(Town town)
        {
            if (!Safe(town) || Find(town) != null || town.OwnerClan == null || town.GarrisonParty == null) return false;
            var roster = town.GarrisonParty.MemberRoster;
            var troops = ReadStanding(roster);
            int count = troops.Sum(x => x.Number);
            if (count == 0 || count > 32768) return false;
            var slots = ShuffledSlots(count, Seed(town.Settlement.StringId, ++State.Sequence));
            var selected = new bool[count];
            for (int i = ReignWarEconomyPolicy.StandingGarrisonCount(count); i < count; i++) selected[slots[i]] = true;
            var row = new EconomyGarrisonReserve { Owner = town.OwnerClan.StringId };
            int offset = 0;
            foreach (var x in troops)
            {
                int outside = 0, wounded = 0;
                for (int i = 0; i < x.Number; i++)
                    if (selected[offset + i]) { outside++; if (i < x.Wounded) wounded++; }
                if (outside > 0) row.Outside.Add(Part(x, outside, wounded));
                offset += x.Number;
            }
            if (!Move(roster, row.Outside, -1)) return false;
            Remember(row, ReadStanding(roster));
            State.Forts[town.Settlement.StringId] = row;
            return true;
        }

        private static void AssignArrivals(Town town, EconomyGarrisonReserve row, bool atSiegeStart = false)
        {
            if (!Safe(town, atSiegeStart) || town.GarrisonParty == null) return;
            if (!atSiegeStart) row.BlockedBySiege = false;
            var roster = town.GarrisonParty.MemberRoster;
            var troops = ReadStanding(roster);
            var arrivals = troops.Where(x => x.Number > (row.LastStanding.TryGetValue(x.Character, out int n) ? n : 0)).ToList();
            int standing = troops.Sum(x => x.Number);
            int excess = Math.Max(0, standing - ReignWarEconomyPolicy.StandingGarrisonCount(standing + row.Outside.Sum(x => x.Number)));
            var moved = new List<EconomyReserveTroop>();
            // Keep existing defenders. Only recent additions can be assigned outside.
            foreach (var x in arrivals)
            {
                int count = Math.Min(excess, x.Number - (row.LastStanding.TryGetValue(x.Character, out int n) ? n : 0));
                if (count <= 0) break;
                moved.Add(Part(x, count, Math.Max(0, count - (x.Number - x.Wounded))));
                excess -= count;
            }
            if (!Move(roster, moved, -1)) return;
            foreach (var arrival in moved)
            {
                var existing = row.Outside.Find(x => x.Character == arrival.Character);
                if (existing == null) row.Outside.Add(arrival);
                else
                {
                    existing.Number += arrival.Number;
                    existing.Wounded += arrival.Wounded;
                    existing.Xp += arrival.Xp;
                }
            }
            Remember(row, ReadStanding(roster));
        }

        private static void Order(Town town, EconomyGarrisonReserve row)
        {
            if (row.OrderedDay >= 0) return;
            AssignArrivals(town, row);
            int count = row.Outside.Sum(x => x.Number);
            if (count == 0) { State.Forts.Remove(town.Settlement.StringId); return; }
            var slots = ShuffledSlots(count, Seed(town.Settlement.StringId, ++State.Sequence));
            var batch = new int[count];
            int at = 0;
            for (int day = 1; day <= ReignWarEconomyPolicy.GarrisonCallUpDays; day++)
                while (at < ReignWarEconomyPolicy.GarrisonArrivalCount(count, day)) batch[slots[at++]] = day;
            var schedule = new List<EconomyReserveTroop>();
            int offset = 0;
            foreach (var x in row.Outside)
            {
                int allocatedXp = 0, assigned = 0;
                for (int day = 1; day <= ReignWarEconomyPolicy.GarrisonCallUpDays; day++)
                {
                    int n = 0, w = 0;
                    for (int i = 0; i < x.Number; i++)
                        if (batch[offset + i] == day) { n++; if (i < x.Wounded) w++; }
                    if (n == 0) continue;
                    assigned += n;
                    var part = Part(x, n, w, day);
                    if (assigned == x.Number) part.Xp = x.Xp - allocatedXp;
                    allocatedXp += part.Xp;
                    schedule.Add(part);
                }
                offset += x.Number;
            }
            row.Outside = schedule;
            row.OrderedDay = Now;
            if (town.IsUnderSiege) MarkSiege(town);
        }

        private static void Advance(Town town, EconomyGarrisonReserve row)
        {
            if (!Safe(town)) return;
            row.BlockedBySiege = false;
            int elapsed = (int)Math.Floor(Now - row.OrderedDay + 1e-7);
            var due = row.Outside.Where(x => x.Batch <= elapsed).ToArray();
            if (due.Length == 0) return;
            if (town.GarrisonParty == null) town.Settlement.AddGarrisonParty();
            if (town.GarrisonParty == null || !Move(town.GarrisonParty.MemberRoster, due, 1)) return;
            foreach (var x in due) row.Outside.Remove(x);
            State.CalledUp += due.Sum(x => x.Number);
            if (row.Outside.Count == 0) State.Forts.Remove(town.Settlement.StringId);
        }

        internal static void Tick()
        {
            if (!Live) return;
            var preparing = new HashSet<string>(State.WarPreparations
                .Where(x => x.Value + ReignWarEconomyPolicy.GarrisonCallUpDays + 1 > Now)
                .Select(x => x.Key.Split('|')[0]), StringComparer.Ordinal);
            var wartime = new HashSet<Kingdom>(Kingdom.All.Where(ReignMilitaryReadiness.AtWar));
            foreach (var key in State.WarPreparations.Where(x => x.Value + ReignWarEconomyPolicy.GarrisonCallUpDays + 1 <= Now)
                         .Select(x => x.Key).ToArray()) State.WarPreparations.Remove(key);
            foreach (var place in Settlement.All)
            {
                var town = place.Town;
                var owner = town?.OwnerClan;
                if (owner == null) continue;
                var row = Find(town);
                var kingdom = owner.Kingdom;
                bool npc = owner != Clan.PlayerClan && kingdom != null;
                if (row == null)
                {
                    if (npc && !wartime.Contains(kingdom) && !preparing.Contains(kingdom.StringId)) StandDown(town);
                    continue;
                }
                if (row.OrderedDay >= 0) Advance(town, row);
                else if (npc && (wartime.Contains(kingdom) || preparing.Contains(kingdom.StringId))) Order(town, row);
                else AssignArrivals(town, row);
            }
        }

        private static void MobilizeRealm(Kingdom realm)
        {
            foreach (var town in realm.Fiefs.Where(t => t.OwnerClan != Clan.PlayerClan))
                if (Find(town) is EconomyGarrisonReserve row) Order(town, row);
        }

        // Approved planned AI wars use the existing action retry lane. Emergency native wars
        // still go through WarDeclared, which starts any call-up that was not already underway.
        internal static double PreparationRemaining(Kingdom actor, Kingdom target)
        {
            if (!Live || actor == null || target == null || actor == target || actor.Leader == Hero.MainHero
                || actor.IsAtWarWith(target)) return 0;
            string key = actor.StringId + "|" + target.StringId;
            if (!State.WarPreparations.TryGetValue(key, out double started))
            {
                if (!actor.Fiefs.Any(t => t.OwnerClan != Clan.PlayerClan && OutsideCount(t) > 0)) return 0;
                State.WarPreparations[key] = started = Now;
                MobilizeRealm(actor);
            }
            double remaining = started + ReignWarEconomyPolicy.GarrisonCallUpDays - Now;
            if (remaining <= 1e-7)
                foreach (var town in actor.Fiefs.Where(t => t.OwnerClan != Clan.PlayerClan))
                    if (Find(town) is EconomyGarrisonReserve row && row.OrderedDay >= 0) Advance(town, row);
            return Math.Max(0, remaining);
        }

        internal static void WarDeclared(IFaction first, IFaction second, DeclareWarAction.DeclareWarDetail detail)
        {
            if (!Live || !(first is Kingdom aggressor) || !(second is Kingdom defender)) return;
            State.WarPreparations.Remove(aggressor.StringId + "|" + defender.StringId);
            MobilizeRealm(aggressor);
            MobilizeRealm(defender);
        }

        private static void MarkSiege(Town town)
        {
            var row = Find(town);
            if (row == null || row.BlockedBySiege || row.Outside.Count == 0) return;
            row.BlockedBySiege = true;
            State.Blocked += row.Outside.Sum(x => x.Number);
        }

        internal static void SiegeStarted(SiegeEvent siege)
        {
            var town = siege?.BesiegedSettlement?.Town;
            var row = Find(town);
            // Collect any deposits since the last hourly tick before the battle takes its roster.
            if (row != null && row.OrderedDay < 0) AssignArrivals(town, row, atSiegeStart: true);
            MarkSiege(town);
        }
        internal static void OwnershipChanged(Settlement settlement, ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail detail)
        {
            if (settlement?.Town == null || State?.Forts.TryGetValue(settlement.StringId, out var row) != true
                || row.Owner == settlement.OwnerClan?.StringId) return;
            if (settlement.OwnerClan != null && detail != ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail.BySiege
                && detail != ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail.ByRebellion)
            {
                // In a peaceful grant, the standing and reserve rosters transfer together.
                row.Owner = settlement.OwnerClan.StringId;
                return;
            }
            State.Dispersed += row.Outside.Sum(x => x.Number);
            State.Forts.Remove(settlement.StringId);
        }

        internal static void InstallMenus(CampaignGameStarter starter)
        {
            AddMenu(starter, "town");
            AddMenu(starter, "castle");
            starter.AddGameMenu("reign_garrison_reserves", "{=reign_garrison_reserve_summary}{REIGN_GARRISON_RESERVE_STATUS}", args =>
            {
                var town = Settlement.CurrentSettlement?.Town;
                var row = Find(town);
                int ready = town?.GarrisonParty?.MemberRoster.TotalManCount ?? 0;
                int outside = OutsideCount(town);
                var status = new TextObject("{=reign_garrison_reserve_counts}Standing troops: {READY}. Outside reserves: {OUTSIDE}.")
                    .SetTextVariable("READY", ready).SetTextVariable("OUTSIDE", outside);
                if (row?.OrderedDay >= 0 && outside > 0)
                {
                    var arrival = town.IsUnderSiege
                        ? new TextObject("{=reign_garrison_reserve_siege}The siege is keeping reserves outside the fort.")
                        : new TextObject("{=reign_garrison_reserve_next}Next arrival in {HOURS} hours.")
                            .SetTextVariable("HOURS", NextArrivalHours(row));
                    status = new TextObject("{LINE}\n{ARRIVAL}").SetTextVariable("LINE", status).SetTextVariable("ARRIVAL", arrival);
                }
                MBTextManager.SetTextVariable("REIGN_GARRISON_RESERVE_STATUS", status);
            });
            starter.AddGameMenuOption("reign_garrison_reserves", "reign_garrison_stand_down", "{=reign_garrison_stand_down}Place troops in reserve", args =>
            {
                var town = Settlement.CurrentSettlement?.Town;
                return Live && town?.OwnerClan == Clan.PlayerClan && Safe(town) && town.GarrisonParty?.MemberRoster.TotalManCount > 0 && Find(town) == null;
            }, _ => { StandDown(Settlement.CurrentSettlement?.Town); GameMenu.SwitchToMenu("reign_garrison_reserves"); });
            starter.AddGameMenuOption("reign_garrison_reserves", "reign_garrison_call_up", "{=reign_garrison_call_up}Call up reserves", args =>
            {
                var town = Settlement.CurrentSettlement?.Town;
                return Live && town?.OwnerClan == Clan.PlayerClan && Find(town) is EconomyGarrisonReserve row && row.OrderedDay < 0;
            }, _ =>
            {
                var town = Settlement.CurrentSettlement?.Town;
                if (Live && town?.OwnerClan == Clan.PlayerClan && Find(town) is EconomyGarrisonReserve row) Order(town, row);
                GameMenu.SwitchToMenu("reign_garrison_reserves");
            });
            starter.AddGameMenuOption("reign_garrison_reserves", "reign_garrison_reserve_back", "{=reign_garrison_reserve_back}Back", args =>
            { args.optionLeaveType = GameMenuOption.LeaveType.Leave; return true; },
                _ => GameMenu.SwitchToMenu(Settlement.CurrentSettlement?.IsCastle == true ? "castle" : "town"), true);
        }

        private static void AddMenu(CampaignGameStarter starter, string menu)
            => starter.AddGameMenuOption(menu, "reign_garrison_reserves_" + menu, "{=reign_garrison_reserve_menu}Garrison reserves", args =>
            {
                args.optionLeaveType = GameMenuOption.LeaveType.Submenu;
                return Live && Settlement.CurrentSettlement?.Town?.OwnerClan == Clan.PlayerClan;
            }, _ => GameMenu.SwitchToMenu("reign_garrison_reserves"));

        internal static TroopRoster PeaceWageRoster(MobileParty party, TroopRoster standing)
        {
            var row = Find(Holding(party));
            return row == null || row.OrderedDay >= 0 ? null : FullRoster(row, standing);
        }

        private static TroopRoster FullRoster(EconomyGarrisonReserve row, TroopRoster standing)
        {
            var roster = TroopRoster.CreateDummyTroopRoster();
            foreach (var x in standing.GetTroopRoster())
                roster.AddToCounts(x.Character, x.Number, false, x.WoundedNumber, x.Xp);
            foreach (var x in row.Outside)
            {
                var troop = Resolve(x.Character);
                if (troop != null) roster.AddToCounts(troop, x.Number, false, x.Wounded, x.Xp);
            }
            return roster;
        }

        private static int NextArrivalHours(EconomyGarrisonReserve row)
            => row.OrderedDay < 0 || row.Outside.Count == 0 ? 0
                : Math.Max(0, (int)Math.Ceiling(24 * (row.OrderedDay + row.Outside.Min(x => x.Batch) - Now)));

        internal static JObject Snapshot(Town town)
        {
            var row = Find(town);
            var party = town.GarrisonParty;
            double fullWage = party == null ? 0 : row == null ? party.TotalWage
                : NativeCampaign.Current.Models.PartyWageModel.GetTotalWage(party, FullRoster(row, party.MemberRoster)).ResultNumber;
            return new JObject { ["outside"] = OutsideCount(town), ["standing"] = town.GarrisonParty?.MemberRoster.TotalManCount ?? 0,
                ["mode"] = row == null ? "full" : row.OrderedDay < 0 ? "reserve" : "calling_up",
                ["fullWageQuote"] = fullWage, ["billedWageQuote"] = party?.TotalWage ?? 0,
                ["ordered"] = row?.OrderedDay >= 0, ["siegeBlocked"] = row?.BlockedBySiege == true && town.IsUnderSiege,
                ["nextArrivalHours"] = row == null || town.IsUnderSiege ? 0 : NextArrivalHours(row) };
        }
    }
}
