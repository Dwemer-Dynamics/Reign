using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Economy;
using ReignBeta.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace ReignBeta.WorldSimulation.Economy
{
    internal sealed class EconomyArmyAccount
    {
        public string Kingdom = "";
        public int Soldiers;
        public double LastDay, NextBillDay, GoldDue;
        internal double Billable => Math.Max(0, Math.Floor(GoldDue + 1e-7d));
    }

    internal sealed class EconomyArmyUpkeepState
    {
        public Dictionary<string, EconomyArmyAccount> Armies = new Dictionary<string, EconomyArmyAccount>(StringComparer.Ordinal);
        public long GoldPaid, UncertainFoodTicks;
        public double SoldierDays, ExtraFoodDemand, UnpaidAtEnd;
    }

    internal static class ReignArmyUpkeep
    {
        private const string GoldKey = "economyArmyGoldPerSoldierDay";
        private const string FoodKey = "economyArmyFoodExtraPercent";
        private static readonly ConditionalWeakTable<Army, object> ClosedArmies = new ConditionalWeakTable<Army, object>();
        private static readonly object Closed = new object();
        private static Harmony _attachmentHook;
        private static EconomyArmyUpkeepState State => ReignWarEconomyTransactions.State?.ArmyUpkeep;

        internal static double GoldPerSoldier(WarEconomyOptions options) => options.Number(GoldKey);
        internal static double FoodSurcharge(WarEconomyOptions options) => options.Number(FoodKey) / 100d;

        internal static void Install()
        {
            if (_attachmentHook != null) return;
            var setter = AccessTools.PropertySetter(typeof(MobileParty), nameof(MobileParty.AttachedTo));
            if (setter == null)
            {
                ReignLog.Warn("Army upkeep will observe attachments at the hourly boundary.");
                return;
            }

            _attachmentHook = new Harmony("com.bannerlordreign.armyupkeep");
            _attachmentHook.Patch(setter, new HarmonyMethod(typeof(ReignArmyUpkeep), nameof(BeforeAttachmentChanged)),
                new HarmonyMethod(typeof(ReignArmyUpkeep), nameof(AfterAttachmentChanged)));
        }

        private static void BeforeAttachmentChanged(MobileParty __instance, out Army __state)
            => __state = __instance.AttachedTo?.Army;

        private static void AfterAttachmentChanged(MobileParty __instance, Army __state)
        {
            var current = __instance.AttachedTo?.Army;
            if (ReferenceEquals(current, __state)) return;
            Started(__state);
            Started(current);
        }

        internal static bool IsInFormedArmy(MobileParty party)
        {
            var leader = party?.Army?.LeaderParty;
            return party?.IsActive == true && leader?.IsActive == true
                && (ReferenceEquals(party, leader) || ReferenceEquals(party.AttachedTo, leader));
        }

        internal static IEnumerable<MobileParty> AssembledParties(MobileParty leader)
        {
            if (leader?.IsActive != true) yield break;
            yield return leader;
            if (!ReferenceEquals(leader.Army?.LeaderParty, leader)) yield break;
            foreach (var party in leader.AttachedParties)
                if (party?.IsActive == true && ReferenceEquals(party.Army, leader.Army))
                    yield return party;
        }

        internal static double FoodFraction(MobileParty party)
            => State != null && IsInFormedArmy(party) ? FoodSurcharge(ReignWarEconomyPolicy.Options) : 0d;

        internal static void ObserveFood(double added, bool completed)
        {
            if (added <= 0 || State is not { } state) return;
            if (completed) state.ExtraFoodDemand += added;
            else state.UncertainFoodTicks++;
        }

        internal static void Started(Army army)
        {
            if (State is { } state && NativeCampaign.Current?.GameStarted == true)
                Observe(state, army, CampaignTime.Now.ToDays);
        }

        internal static void Dispersed(Army army, Army.ArmyDispersionReason reason, bool isPlayersArmy)
        {
            if (army?.LeaderParty is not { } leader) return;
            ClosedArmies.GetValue(army, _ => Closed);
            if (State is { } state)
                Close(state, ReignWarEconomyTransactions.GenerationKey(leader), CampaignTime.Now.ToDays);
            ReignSiegeReadiness.Release(leader);
        }

        internal static void BeforeSettingsChange(WarEconomyOptions next)
        {
            var previous = ReignWarEconomyPolicy.Options;
            if (State is not { } state || NativeCampaign.Current?.GameStarted != true
                || GoldPerSoldier(previous) == GoldPerSoldier(next)) return;

            double now = CampaignTime.Now.ToDays;
            foreach (var account in state.Armies.Values)
                Accrue(state, account, now, GoldPerSoldier(previous));
        }

        internal static void Tick()
        {
            if (State is not { } state || NativeCampaign.Current?.GameStarted != true) return;
            double now = CampaignTime.Now.ToDays;
            var active = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kingdom in Kingdom.All)
                foreach (var army in kingdom.Armies)
                {
                    var account = Observe(state, army, now);
                    if (account == null) continue;
                    string key = ReignWarEconomyTransactions.GenerationKey(army.LeaderParty);
                    active.Add(key);
                    if (now + 1e-7d < account.NextBillDay) continue;
                    account.NextBillDay += Math.Max(1, Math.Floor(now - account.NextBillDay) + 1);
                    Pay(state, key, account, kingdom);
                }

            foreach (var key in state.Armies.Keys.Where(key => !active.Contains(key)).ToArray())
                Close(state, key, state.Armies[key].LastDay);
        }

        private static EconomyArmyAccount Observe(EconomyArmyUpkeepState state, Army army, double now)
        {
            if (army?.Kingdom is not { } kingdom || army.LeaderParty?.IsActive != true
                || ClosedArmies.TryGetValue(army, out _)) return null;
            string key = ReignWarEconomyTransactions.GenerationKey(army.LeaderParty);
            bool existing = state.Armies.TryGetValue(key, out var account);
            if (existing && account.Kingdom != kingdom.StringId)
            {
                Close(state, key, account.LastDay);
                existing = false;
            }
            if (!existing)
            {
                account = new EconomyArmyAccount { Kingdom = kingdom.StringId, LastDay = now, NextBillDay = now + 1 };
                state.Armies.Add(key, account);
            }

            Accrue(state, account, now, GoldPerSoldier(ReignWarEconomyPolicy.Options));
            account.Soldiers = AssembledParties(army.LeaderParty).Sum(party => Math.Max(0, party.MemberRoster.TotalManCount));
            return account;
        }

        private static void Accrue(EconomyArmyUpkeepState state, EconomyArmyAccount account, double now, double price)
        {
            if (double.IsNaN(now) || double.IsInfinity(now) || now <= account.LastDay) return;
            double soldierDays = account.Soldiers * (now - account.LastDay);
            account.LastDay = now;
            state.SoldierDays += soldierDays;
            account.GoldDue += soldierDays * price;
        }

        private static void Pay(EconomyArmyUpkeepState state, string key, EconomyArmyAccount account, Kingdom kingdom)
        {
            int payment = (int)Math.Min(account.Billable, Math.Max(0, kingdom?.KingdomBudgetWallet ?? 0));
            if (payment <= 0) return;
            kingdom.KingdomBudgetWallet -= payment;
            account.GoldDue -= payment;
            state.GoldPaid += payment;
            ReignSiegeReadiness.RecordArmyPayment(key, kingdom.StringId, payment);
        }

        private static void Close(EconomyArmyUpkeepState state, string key, double now)
        {
            if (!state.Armies.TryGetValue(key, out var account)) return;
            Accrue(state, account, now, GoldPerSoldier(ReignWarEconomyPolicy.Options));
            Pay(state, key, account, Kingdom.All.FirstOrDefault(kingdom => kingdom.StringId == account.Kingdom));
            state.UnpaidAtEnd += account.Billable;
            state.Armies.Remove(key);
        }

        internal static JObject Diagnostics()
        {
            var state = State;
            var options = ReignWarEconomyPolicy.Options;
            return new JObject
            {
                ["version"] = 1, ["goldPerSoldierDay"] = GoldPerSoldier(options), ["extraFoodPercent"] = FoodSurcharge(options) * 100d,
                ["attachmentHook"] = _attachmentHook != null, ["activeArmies"] = state?.Armies.Count ?? 0,
                ["soldierDays"] = state?.SoldierDays ?? 0, ["paidDenars"] = state?.GoldPaid ?? 0,
                ["unpaidOpenDenars"] = state?.Armies.Values.Sum(account => account.Billable) ?? 0,
                ["unpaidAtEndDenars"] = state?.UnpaidAtEnd ?? 0, ["extraFoodDemand"] = state?.ExtraFoodDemand ?? 0,
                ["uncertainFoodTicks"] = state?.UncertainFoodTicks ?? 0
            };
        }
    }
}
