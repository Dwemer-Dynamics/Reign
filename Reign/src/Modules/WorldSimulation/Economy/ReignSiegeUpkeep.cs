using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Economy;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignSiegeUpkeep
    {
        private const int MissedBillsBeforeWithdrawal = 2;
        private const int ReceiptLimit = 48;
        private static EconomySiegeUpkeepState State => ReignWarEconomyTransactions.State?.SiegeUpkeep;

        internal static void Started(SiegeEvent siege)
        {
            if (State is { } state && ReignEconomyPatches.SiegeUpkeepReady)
                Observe(state, siege, CampaignTime.Now.ToDays);
        }

        internal static void Ended(SiegeEvent siege)
        {
            var state = State;
            var id = siege?.BesiegedSettlement?.StringId;
            if (id != null && state != null && state.Camps.TryGetValue(id, out var account)
                && account.StartDay == siege.SiegeStartTime.ToDays)
                Close(state, account, CampaignTime.Now.ToDays, "siege ended");
        }

        internal static void Peace(IFaction first, IFaction second, MakePeaceAction.MakePeaceDetail detail)
        {
            if (State is not { } state || first == null || second == null) return;
            foreach (var account in state.Camps.Values.ToArray())
                if ((account.Attacker == first.StringId && account.Defender == second.StringId)
                    || (account.Defender == first.StringId && account.Attacker == second.StringId))
                    Close(state, account, CampaignTime.Now.ToDays, "peace");
        }

        internal static void BeforeSettingsChange(WarEconomyOptions next)
        {
            var previous = ReignWarEconomyPolicy.Options;
            if (previous.SiegeGoldMultiplier == next.SiegeGoldMultiplier
                && previous.SiegeFoodMultiplier == next.SiegeFoodMultiplier) return;
            if (State is not { } state || state.Camps.Count == 0 || !ReignEconomyPatches.SiegeUpkeepReady
                || TaleWorlds.CampaignSystem.Campaign.Current?.GameStarted != true) return;

            double now = CampaignTime.Now.ToDays;
            foreach (var siege in TaleWorlds.CampaignSystem.Campaign.Current.SiegeEventManager.SiegeEvents)
            {
                if (!IsHostileCamp(siege) || !state.Camps.TryGetValue(siege.BesiegedSettlement.StringId, out var account))
                    continue;
                var commander = siege.BesiegerCamp.LeaderParty;
                var kingdom = commander.MapFaction as Kingdom;
                string payer = kingdom?.StringId ?? commander.ActualClan?.StringId;
                if (Matches(account, siege, payer, kingdom != null))
                    state.Accrue(account, now, previous);
            }
        }

        internal static void Tick()
        {
            var state = State;
            if (state == null || !ReignEconomyPatches.SiegeUpkeepReady
                || TaleWorlds.CampaignSystem.Campaign.Current?.GameStarted != true) return;
            var now = CampaignTime.Now.ToDays;
            var observed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var siege in TaleWorlds.CampaignSystem.Campaign.Current.SiegeEventManager.SiegeEvents.ToArray())
            {
                var account = Observe(state, siege, now);
                if (account == null) continue;
                observed.Add(account.Settlement);
                if (now + 0.0000001 < account.NextBillDay) continue;
                account.NextBillDay += Math.Max(1, Math.Floor(now - account.NextBillDay) + 1);
                Pay(state, account, false);
                if (account.MissedBills >= MissedBillsBeforeWithdrawal)
                    HandleShortfall(state, siege, account);
            }

            foreach (var account in state.Camps.Values.Where(row => !observed.Contains(row.Settlement)).ToArray())
                Close(state, account, account.LastDay, "camp no longer active");
            foreach (var key in state.Food.Where(row => now - row.Value.LastDay > 2).Select(row => row.Key).ToArray())
                state.Food.Remove(key);
        }

        private static bool IsHostileCamp(SiegeEvent siege)
        {
            var settlement = siege?.BesiegedSettlement;
            var leader = siege?.BesiegerCamp?.LeaderParty;
            var attacker = leader?.MapFaction;
            var defender = settlement?.MapFaction;
            return leader?.IsActive == true && attacker != null && defender != null
                && ReferenceEquals(settlement.SiegeEvent, siege) && attacker.IsAtWarWith(defender);
        }

        private static bool Matches(EconomySiegeCampAccount account, SiegeEvent siege, string payer, bool kingdomPayer)
            => account.StartDay == siege.SiegeStartTime.ToDays && account.Payer == payer
                && account.KingdomPayer == kingdomPayer && account.Defender == siege.BesiegedSettlement.MapFaction.StringId;

        private static EconomySiegeCampAccount Observe(EconomySiegeUpkeepState state, SiegeEvent siege, double now)
        {
            if (!IsHostileCamp(siege)) return null;
            var settlement = siege.BesiegedSettlement;
            var leader = siege.BesiegerCamp.LeaderParty;
            var kingdom = leader.MapFaction as Kingdom;
            var purse = kingdom?.StringId ?? leader.ActualClan?.StringId;
            if (string.IsNullOrEmpty(purse)) return null;
            var start = siege.SiegeStartTime.ToDays;
            state.Camps.TryGetValue(settlement.StringId, out var account);
            if (account != null && !Matches(account, siege, purse, kingdom != null))
            {
                Close(state, account, account.LastDay, "camp ownership changed");
                account = null;
            }
            if (account == null)
            {
                account = new EconomySiegeCampAccount
                {
                    Settlement = settlement.StringId, StartDay = start, LastDay = now, NextBillDay = now + 1,
                    Attacker = leader.MapFaction.StringId, Defender = settlement.MapFaction.StringId,
                    Payer = purse, KingdomPayer = kingdom != null
                };
                state.Camps.Add(settlement.StringId, account);
            }
            state.Accrue(account, now, ReignWarEconomyPolicy.Options);
            var parties = AttackingParties(siege).ToArray();
            account.Parties = parties.Select(ReignWarEconomyTransactions.GenerationKey).ToArray();
            account.Soldiers = parties.Sum(party => Math.Max(0, party.MemberRoster.TotalManCount));
            return account;
        }

        private static IEnumerable<MobileParty> AttackingParties(SiegeEvent siege)
            => siege.BesiegerCamp.GetInvolvedPartiesForEventType(MapEvent.BattleTypes.None)
                .Select(party => party.MobileParty)
                .Where(party => party?.IsActive == true && ReferenceEquals(party.BesiegerCamp, siege.BesiegerCamp))
                .Distinct(ReignWarEconomyReferenceComparer<MobileParty>.Instance);

        private static void Pay(EconomySiegeUpkeepState state, EconomySiegeCampAccount account, bool closing)
        {
            int due = account.Billable;
            if (due == 0) return;
            int payment;
            if (account.KingdomPayer)
            {
                var kingdom = Kingdom.All.FirstOrDefault(x => x.StringId == account.Payer);
                payment = Math.Min(due, Math.Max(0, kingdom?.KingdomBudgetWallet ?? 0));
                if (payment > 0)
                {
                    kingdom.KingdomBudgetWallet -= payment;
                    ReignSiegeReadiness.RecordCampPayment(account.Settlement, kingdom.StringId, payment);
                }
            }
            else
            {
                var leader = Clan.All.FirstOrDefault(x => x.StringId == account.Payer)?.Leader;
                payment = Math.Min(due, Math.Max(0, leader?.Gold ?? 0));
                if (payment > 0) leader.Gold -= payment;
            }
            account.Credit(payment);
            state.GoldPaid += payment;
            if (!closing)
                account.MissedBills = payment == due ? 0 : account.MissedBills + 1;
        }

        private static void Close(EconomySiegeUpkeepState state, EconomySiegeCampAccount account, double now, string reason)
        {
            if (!state.Camps.Remove(account.Settlement)) return;
            state.Accrue(account, now, ReignWarEconomyPolicy.Options);
            Pay(state, account, true);
            account.Status = reason;
            account.Parties = Array.Empty<string>();
            state.UnpaidAtEnd += account.Billable;
            state.Recent.Add(account);
            if (state.Recent.Count > ReceiptLimit) state.Recent.RemoveAt(0);
        }

        private static bool CanWithdraw(SiegeEvent siege)
            => IsHostileCamp(siege) && Mission.Current == null
                && siege.BesiegedSettlement.Party.MapEvent == null
                && AttackingParties(siege).All(party => party.MapEvent == null);

        private static void HandleShortfall(EconomySiegeUpkeepState state, SiegeEvent siege, EconomySiegeCampAccount account)
        {
            if (!CanWithdraw(siege) || account.Billable == 0) return;
            var commander = siege.BesiegerCamp.LeaderParty;
            if (commander == MobileParty.MainParty)
            {
                if (account.OfferedPrivateFunding || InformationManager.IsAnyInquiryActive()) return;
                int amount = account.Billable;
                account.OfferedPrivateFunding = true;
                var body = new TextObject("{=!}The siege at {PLACE} is behind on camp expenses by {AMOUNT} denars. Pay from your clan purse or lift the siege.");
                body.SetTextVariable("PLACE", siege.BesiegedSettlement.Name);
                body.SetTextVariable("AMOUNT", amount);
                bool canContribute = account.KingdomPayer && PrivateCashAvailable(commander.ActualClan) >= amount;
                InformationManager.ShowInquiry(new InquiryData(
                    new TextObject("{=!}Siege camp expenses").ToString(), body.ToString(), canContribute, true,
                    new TextObject("{=!}Pay from clan funds").ToString(), new TextObject("{=!}Lift siege").ToString(),
                    () => Contribute(state, siege, account, amount),
                    () => { if (CanWithdraw(siege)) siege.FinalizeSiegeEvent(); }), true);
                return;
            }
            if (siege.IsPlayerSiegeEvent || AttackingParties(siege).Any(party => party.IsMainParty)) return;
            state.ShortfallWithdrawals++;
            siege.FinalizeSiegeEvent();
            if (commander.IsActive && commander.BesiegerCamp == null) commander.SetMoveModeHold();
        }

        private static double PrivateCashAvailable(Clan clan)
            => clan?.Leader == null ? 0 : clan.Gold - Math.Max(
                ReignWarEconomyPolicy.HouseholdStipendPayerFloor,
                Math.Ceiling(ReignWarEconomyPolicy.HouseholdStipendDays * ReignWarEconomyTransactions.ClanWages(clan))
                + clan.AutoRecruitmentExpenses);

        private static void Contribute(EconomySiegeUpkeepState state, SiegeEvent siege, EconomySiegeCampAccount account, int offered)
        {
            var party = siege.BesiegerCamp?.LeaderParty;
            if (!ReferenceEquals(State, state) || !CanWithdraw(siege) || party != MobileParty.MainParty
                || !state.Camps.TryGetValue(account.Settlement, out var active) || !ReferenceEquals(active, account)) return;
            int amount = account.Billable;
            var clan = party.ActualClan;
            if (amount <= 0) return;
            if (amount > offered || PrivateCashAvailable(clan) < amount)
            {
                account.OfferedPrivateFunding = false;
                return;
            }
            clan.Leader.Gold -= amount;
            account.Credit(amount);
            account.MissedBills = 0;
            account.OfferedPrivateFunding = false;
            state.GoldPaid += amount;
            state.PrivateSubsidy += amount;
        }

        internal sealed class FoodUse
        {
            internal MobileParty Party;
            internal EconomySiegeUpkeepState State;
            internal string Key;
            internal double Factor;
            internal double Demand;
            internal double ArmyFactor, ArmyDemand;
            internal FoodUse Previous;
        }

        internal static FoodUse BeginFeeding(MobileParty party, bool starvingCheck, FoodUse previous)
        {
            var siege = party?.BesiegerCamp?.SiegeEvent;
            if (party == null || State is not { } state || !ReignEconomyPatches.SiegeUpkeepReady)
                return previous == null ? null : new FoodUse { Party = party, Previous = previous };
            // Native's emergency feeding checks can run repeatedly within the same day.
            double army = ReignArmyUpkeep.FoodFraction(party);
            if (previous == null && siege == null && state.Food.Count == 0 && army == 0) return null;
            var frame = new FoodUse { Party = party, Previous = previous };
            if (!starvingCheck)
            {
                frame.ArmyFactor = army;
                if (siege != null) Observe(state, siege, CampaignTime.Now.ToDays);
                if (state.Food.Count != 0)
                {
                    var key = ReignWarEconomyTransactions.GenerationKey(party);
                    if (state.Food.TryGetValue(key, out var row))
                    {
                        frame.State = state;
                        frame.Key = key;
                        frame.Factor = row.Weight;
                    }
                }
            }
            return frame;
        }

        internal static void EndFeeding(FoodUse frame, bool completed)
        {
            if (frame == null) return;
            ReignArmyUpkeep.ObserveFood(frame.ArmyDemand, completed);
            if (frame.State == null || frame.Demand <= 0) return;
            // Native has already entered the consumption path. Avoid replay after a partial native failure.
            frame.State.Food.Remove(frame.Key);
            if (completed) frame.State.ExtraFoodDemand += frame.Demand;
            else frame.State.UncertainFoodTicks++;
        }

        internal static float FoodDelta(MobileParty party, float change, FoodUse frame)
        {
            if (party == null || change >= 0 || float.IsNaN(change) || float.IsInfinity(change) || State == null) return 0;
            if (frame != null && ReferenceEquals(frame.Party, party))
            {
                var delta = (float)(change * frame.Factor);
                frame.Demand = -delta;
                return delta;
            }
            var siege = party.BesiegerCamp?.SiegeEvent;
            if (!IsHostileCamp(siege) || !siege.BesiegerCamp.IsBesiegerSideParty(party)) return 0;
            double surcharge = CampaignTime.Now.ToDays - siege.SiegeStartTime.ToDays >= WarEconomyOptions.LongSiegeDays
                ? WarEconomyOptions.LongSiegeFoodSurcharge : WarEconomyOptions.SiegeCampFoodSurcharge;
            return (float)(change * surcharge * ReignWarEconomyPolicy.Options.SiegeFoodMultiplier);
        }

        internal static float ArmyFoodDelta(MobileParty party, float change, FoodUse frame)
        {
            if (party == null || change >= 0 || float.IsNaN(change) || float.IsInfinity(change)) return 0;
            if (frame != null && ReferenceEquals(frame.Party, party))
            {
                float delta = (float)(change * frame.ArmyFactor);
                frame.ArmyDemand = -delta;
                return delta;
            }
            return (float)(change * ReignArmyUpkeep.FoodFraction(party));
        }

        internal static JObject Diagnostics(bool detailed)
        {
            var state = State;
            return new JObject
            {
                ["version"] = 1, ["healthy"] = ReignEconomyPatches.SiegeUpkeepReady,
                ["goldMultiplier"] = ReignWarEconomyPolicy.Options.SiegeGoldMultiplier,
                ["foodMultiplier"] = ReignWarEconomyPolicy.Options.SiegeFoodMultiplier,
                ["paidDenars"] = state?.GoldPaid ?? 0, ["privateContributionDenars"] = state?.PrivateSubsidy ?? 0,
                ["unpaidAtEndDenars"] = state?.UnpaidAtEnd ?? 0, ["shortfallWithdrawals"] = state?.ShortfallWithdrawals ?? 0,
                ["extraFoodDemand"] = state?.ExtraFoodDemand ?? 0, ["uncertainFoodTicks"] = state?.UncertainFoodTicks ?? 0,
                ["active"] = state == null ? new JArray() : JArray.FromObject(state.Camps.Values.Take(32)),
                ["recent"] = detailed && state != null ? JArray.FromObject(state.Recent) : new JArray()
            };
        }
    }
}
