using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Economy;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace ReignBeta.WorldSimulation.Economy
{
    internal static class ReignQuietTownTrade
    {
        private const string HookOwner = "com.bannerlordreign.reignbeta.quiettowntrade";
        private const int CalibrationDays = 14, MaxCalibrationStays = 32768;
        private const double BonusCeiling = WarEconomyOptions.QuietTradeMaxBonusPercent / 100d;
        private const int FirstCeilingPreset = 3;
        private static readonly (double Buy, double Sell)[] Presets =
        {
            (.08, .10), (.12, .16), (.16, BonusCeiling),
            (BonusCeiling, 0), (0, BonusCeiling), (BonusCeiling, BonusCeiling)
        };
        private static bool _bound;
        private static string _bindingError = "";
        [ThreadStatic] private static RouteDecision _decision;
        private static QuietTownTradeState _auditState;
        private static readonly Dictionary<string, Dictionary<string, ShadowSelection>> Selections =
            new Dictionary<string, Dictionary<string, ShadowSelection>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, ShadowSelection> Arrivals =
            new Dictionary<string, ShadowSelection>(StringComparer.Ordinal);
        private static readonly ShadowResult[] Shadow = Presets.Select(_ => new ShadowResult()).ToArray();
        private static readonly Dictionary<string, RouteReach> ReachByTown =
            new Dictionary<string, RouteReach>(StringComparer.Ordinal);
        private static long _decisions, _matchedDecisions, _matchedBuy, _matchedSell;

        private static QuietTownTradeState State => ReignWarEconomyTransactions.State?.QuietTownTrade;
        private static int Today => (int)Math.Floor(CampaignTime.Now.ToDays);

        private sealed class RouteDecision
        {
            internal RouteDecision Previous;
            internal MobileParty Party;
            internal WarEconomyOptions Options;
            internal bool CanInfluence, Record;
            internal Town Candidate;
            internal string Origin;
            internal float BuyEligible, BuyTotal, SellEligible, SellTotal;
            internal readonly List<TradeRoute> Routes = new List<TradeRoute>();
            internal readonly Dictionary<Kingdom, bool> Peace = new Dictionary<Kingdom, bool>();
            internal readonly string[] Destinations = new string[Presets.Length];
            internal readonly float[] Scores = new float[Presets.Length];
            internal string NativeTown, FirstSafeTown;
            internal float NativeScore, NativeScoreAtCeiling;
            internal bool HasOtherSafeTown;
            internal RankedMarket BestQuiet, NextQuiet;
        }

        private sealed class TradeRoute
        {
            internal Town Town;
            internal float Ranked;
            internal double Days;
            internal MobileParty.NavigationType Navigation;
            internal bool Port;
            internal ReignQuietFreight.Forecast Forecast;
        }

        private struct RankedMarket
        {
            internal string Town;
            internal float NativeScore, ScoreAtCeiling;
        }

        private enum RouteLimit
        {
            SponsorNotAtPeace,
            NoSafeAlternative,
            NoQuietAlternative,
            BeyondBonusCeiling,
            NativeLeaderAlsoQualifies,
            CanOvertakeNativeLeader,
            Count
        }

        private sealed class ShadowSelection
        {
            internal string Actual;
            internal int Day;
            internal string[] Alternatives;
            internal RouteLimit Limit;
            internal double NativeScoreGap;
        }

        private sealed class RouteReach
        {
            internal readonly long[] Stays = new long[(int)RouteLimit.Count];
            internal readonly long[] Bought = new long[(int)RouteLimit.Count];
            internal readonly long[] Sold = new long[(int)RouteLimit.Count];
            internal readonly double[] ScoreGap = new double[(int)RouteLimit.Count];
        }

        private sealed class ShadowResult
        {
            internal long ChangedStays;
            internal readonly Dictionary<string, long> Buy = new Dictionary<string, long>(StringComparer.Ordinal);
            internal readonly Dictionary<string, long> Sell = new Dictionary<string, long>(StringComparer.Ordinal);
            internal void Clear() { ChangedStays = 0; Buy.Clear(); Sell.Clear(); }
        }

        private struct Transfer
        {
            internal MobileParty Party;
            internal Settlement Market;
            internal ItemObject Item;
            internal bool Buying, Scarce;
            internal int GoldBefore, ItemsBefore;
        }

        internal static void Install()
        {
            if (_bound) return;
            var harmony = new Harmony(HookOwner);
            try
            {
                var caravan = typeof(CaravansCampaignBehavior);
                var route = Required(caravan, "FindNextDestinationForCaravan");
                var score = Required(caravan, "GetTradeScoreForTown");
                var buy = Required(caravan, "CalculateTownBuyScoreForCategory");
                var sell = Required(caravan, "CalculateTownSellScoreForCategory");
                if (route.ReturnType != typeof(Town) || score.ReturnType != typeof(float)
                    || !route.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(MobileParty),
                        typeof(bool), typeof(MobileParty.NavigationType).MakeByRefType(), typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType() })
                    || !score.GetParameters().Take(2).Select(p => p.ParameterType).SequenceEqual(new[] { typeof(MobileParty), typeof(Town) })
                    || !score.GetParameters().Skip(5).Select(p => p.ParameterType).SequenceEqual(new[] {
                        typeof(MobileParty.NavigationType).MakeByRefType(), typeof(bool).MakeByRefType() })
                    || buy.ReturnType != typeof(float) || buy.GetParameters().ElementAtOrDefault(1)?.ParameterType != typeof(int)
                    || sell.ReturnType != typeof(float) || sell.GetParameters().FirstOrDefault()?.ParameterType != typeof(MobileParty)
                    || sell.GetParameters().ElementAtOrDefault(2)?.ParameterType != typeof(int))
                    throw new InvalidOperationException("Native caravan scoring signatures changed.");

                var transfer = AccessTools.Method(typeof(SellItemsAction), "ApplyInternal",
                    new[] { typeof(PartyBase), typeof(PartyBase), typeof(ItemRosterElement), typeof(int), typeof(Settlement) })
                    ?? throw new InvalidOperationException("Native town market transfer is unavailable.");
                var entering = AccessTools.Method(caravan, "OnSettlementEntered", new[] { typeof(MobileParty), typeof(Settlement), typeof(Hero) })
                    ?? throw new InvalidOperationException("Native caravan arrival is unavailable.");
                var leaving = AccessTools.Method(caravan, "OnSettlementLeft", new[] { typeof(MobileParty), typeof(Settlement) })
                    ?? throw new InvalidOperationException("Native caravan departure is unavailable.");
                harmony.Patch(transfer, prefix: Hook(nameof(BeforeTransfer)), postfix: Hook(nameof(AfterTransfer)));
                harmony.Patch(entering, prefix: Hook(nameof(BeforeArrival)));
                harmony.Patch(leaving, postfix: Hook(nameof(AfterDeparture)));
                harmony.Patch(route, prefix: Hook(nameof(BeginRoute)), finalizer: Hook(nameof(EndRoute)));
                harmony.Patch(score, prefix: Hook(nameof(BeginCandidate)), transpiler: Hook(nameof(ScoreTranspiler)));
                harmony.Patch(buy, postfix: Hook(nameof(ObserveBuyScore)));
                harmony.Patch(sell, postfix: Hook(nameof(ObserveSellScore)));
                _bound = true;
                _bindingError = "";
            }
            catch (Exception exception)
            {
                harmony.UnpatchAll(HookOwner);
                _bindingError = exception.Message;
            }
        }

        private static MethodInfo Required(Type type, string name) => AccessTools.Method(type, name)
            ?? throw new InvalidOperationException("Native caravan method unavailable: " + name);

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(ReignQuietTownTrade), name);

        private static void BeforeTransfer(PartyBase __0, PartyBase __1, ItemRosterElement __2, int __3, out Transfer __state)
        {
            __state = default;
            if (NativeCampaign.Current?.GameStarted != true || __3 <= 0 || State == null) return;
            bool buying = __0?.Settlement?.IsTown == true && __0.IsSettlement && __1?.MobileParty?.IsCaravan == true;
            bool selling = __1?.Settlement?.IsTown == true && __1.IsSettlement && __0?.MobileParty?.IsCaravan == true;
            var item = __2.EquipmentElement.Item;
            if ((!buying && !selling) || item == null) return;
            var party = buying ? __1.MobileParty : __0.MobileParty;
            var market = buying ? __0.Settlement : __1.Settlement;
            __state = new Transfer { Party = party, Market = market, Item = item, Buying = buying,
                Scarce = !buying && ReignWarEconomyPolicy.Options.QuietTradeEnabled
                    && item.IsTradeGood && ReignQuietFreight.ShortOf(market.Town, item.ItemCategory),
                GoldBefore = party.PartyTradeGold, ItemsBefore = party.ItemRoster.GetItemNumber(item) };
        }

        private static void AfterTransfer(Transfer __state)
        {
            if (__state.Party == null || State is not QuietTownTradeState state) return;
            int sign = __state.Buying ? 1 : -1;
            long paid = sign * ((long)__state.GoldBefore - __state.Party.PartyTradeGold);
            int units = sign * (__state.Party.ItemRoster.GetItemNumber(__state.Item) - __state.ItemsBefore);
            if (paid <= 0 || units <= 0) return;

            int day = Today;
            if (state.FirstDay < 0) state.FirstDay = day;
            string key = ReignWarEconomyTransactions.GenerationKey(__state.Party);
            string town = __state.Market.StringId;
            if (state.OpenVisits.TryGetValue(key, out var visit) && visit.Town != town)
            {
                CloseVisit(state, key, visit);
                visit = null;
            }
            if (visit == null)
                state.OpenVisits[key] = visit = new QuietTradeVisit { Town = town };
            visit.LastDay = day;
            var market = Market(state, town);
            if (__state.Buying) { visit.Buy += paid; market.Bought += paid; market.BoughtUnits += units; }
            else { visit.Sell += paid; market.Sold += paid; market.SoldUnits += units; }
            if (ReignWarEconomyPolicy.Options.QuietTradeEnabled && __state.Item.IsTradeGood
                && ReignNpcCaravanInvestments.IsSponsored(__state.Party))
                ReignQuietFreight.ObserveCargo(visit, __state.Item.StringId, units, paid, __state.Buying);
            ReignQuietFreight.ObserveTrade(visit.Freight, __state.Item.StringId, units, paid, __state.Buying, __state.Scarce);
        }

        private static QuietTradeMarket Market(QuietTownTradeState state, string town)
        {
            if (!state.Markets.TryGetValue(town, out var market))
                state.Markets.Add(town, market = new QuietTradeMarket());
            return market;
        }

        private static void BeforeArrival(MobileParty __0, Settlement __1)
        {
            if (__1?.IsTown != true || !ReignNpcCaravanInvestments.IsSponsored(__0)
                || State is not QuietTownTradeState state) return;
            string party = ReignWarEconomyTransactions.GenerationKey(__0);
            string town = __1.StringId;
            if (state.OpenVisits.TryGetValue(party, out var lastVisit) && lastVisit.Town != town)
                CloseVisit(state, party, lastVisit);
            var options = ReignWarEconomyPolicy.Options;
            var freight = ReignQuietFreight.Arrive(state, party, __0, __1.Town, options);
            if (freight != null)
            {
                if (!state.OpenVisits.TryGetValue(party, out var visit))
                    state.OpenVisits[party] = visit = new QuietTradeVisit { Town = town, LastDay = Today };
                visit.Freight = freight;
            }
            if (!ReignWarEconomyCohortControl.IsRecordingTrade) return;
            ResetAuditFor(state);
            Arrivals.Remove(party);
            if (Selections.TryGetValue(party, out var candidates)
                && candidates.TryGetValue(town, out var match)
                && Today - match.Day <= CalibrationDays)
                Arrivals[party] = match;
            Selections.Remove(party);
        }

        private static void AfterDeparture(MobileParty __0, Settlement __1)
        {
            if (__0?.IsCaravan != true || __1?.IsTown != true || State is not QuietTownTradeState state) return;
            string key = ReignWarEconomyTransactions.GenerationKey(__0);
            ReignQuietFreight.Depart(state, key, __1);
            if (state.OpenVisits.TryGetValue(key, out var visit) && visit.Town == __1.StringId)
                CloseVisit(state, key, visit, __0, __1.Town);
        }

        private static void CloseVisit(QuietTownTradeState state, string key, QuietTradeVisit visit,
            MobileParty party = null, Town town = null)
        {
            state.OpenVisits.Remove(key);
            if (visit.Freight != null)
                ReignQuietFreight.Settle(state, Market(state, visit.Town), visit.Freight, party, town, ReignWarEconomyPolicy.Options);
            if (visit.Buy <= 0 && visit.Sell <= 0) return;
            var market = Market(state, visit.Town);
            if (!market.Daily.TryGetValue(visit.LastDay, out var day))
                market.Daily.Add(visit.LastDay, day = new QuietTradeDay());
            day.LargestBuy = Math.Max(day.LargestBuy, visit.Buy);
            day.LargestSell = Math.Max(day.LargestSell, visit.Sell);
            if (visit.Buy > 0) market.BuyingStays++;
            if (visit.Sell > 0) market.SellingStays++;
            if (visit.LastDay < state.FirstDay + CalibrationDays)
            {
                if (visit.Buy > 0 && state.CalibrationBuys.Count < MaxCalibrationStays) state.CalibrationBuys.Add(visit.Buy);
                if (visit.Sell > 0 && state.CalibrationSells.Count < MaxCalibrationStays) state.CalibrationSells.Add(visit.Sell);
            }
            ObserveShadow(state, key, visit);
        }

        internal static void Tick(int day)
        {
            if (!_bound || State is not QuietTownTradeState state) return;
            if (state.FirstDay < 0) state.FirstDay = day;
            foreach (var pair in state.OpenVisits.Where(pair => day - pair.Value.LastDay >= 3).ToArray())
                CloseVisit(state, pair.Key, pair.Value);
            if (day >= state.FirstDay + CalibrationDays)
            {
                if (state.MedianBuy == 0) state.MedianBuy = Median(state.CalibrationBuys);
                if (state.MedianSell == 0) state.MedianSell = Median(state.CalibrationSells);
            }
            if (state.FreightLegs.Count > 0 || state.FreightRefunds.Count > 0) ReignQuietFreight.Reconcile(state, day);
            if (ReferenceEquals(state, _auditState))
            {
                foreach (var party in Selections.ToArray())
                {
                    foreach (string town in party.Value.Where(row => day - row.Value.Day > CalibrationDays).Select(row => row.Key).ToArray())
                        party.Value.Remove(town);
                    if (party.Value.Count == 0) Selections.Remove(party.Key);
                }
                foreach (string party in Arrivals.Where(row => day - row.Value.Day > CalibrationDays * 2).Select(row => row.Key).ToArray())
                    Arrivals.Remove(party);
            }
            int cutoff = day - WarEconomyOptions.QuietTradeMaxHistoryDays + 1;
            foreach (var market in state.Markets.Values)
                foreach (int key in market.Daily.Keys.Where(key => key < cutoff).ToArray())
                    market.Daily.Remove(key);
        }

        private static double Median(List<long> source)
        {
            if (source.Count == 0) return 0;
            source.Sort();
            int middle = source.Count / 2;
            double result = source.Count % 2 == 0 ? source[middle - 1] / 2d + source[middle] / 2d : source[middle];
            source.Clear();
            return result;
        }

        private static double QuietStrength(QuietTownTradeState state, string town, int today, bool buying, WarEconomyOptions options)
        {
            double median = buying ? state.MedianBuy : state.MedianSell;
            if (median <= 0 || today - state.FirstDay < options.QuietTradeWindowDays) return 0;
            if (!state.Markets.TryGetValue(town, out var market)) return 1;
            double threshold = Math.Max(1, median * options.QuietTradeMeaningfulFraction);
            int serviceDays = 0, lastService = int.MinValue;
            foreach (var pair in market.Daily)
            {
                if (today - pair.Key >= options.QuietTradeWindowDays
                    || (buying ? pair.Value.LargestBuy : pair.Value.LargestSell) < threshold) continue;
                serviceDays++;
                lastService = Math.Max(lastService, pair.Key);
            }
            if (lastService == int.MinValue || today - lastService >= options.QuietTradeGapDays) return 1;
            return Math.Max(0, 1d - (double)serviceDays / options.QuietTradeRecoveryDays);
        }

        private static void BeginRoute(MobileParty __0, out RouteDecision __state)
        {
            __state = null;
            var state = State;
            var options = ReignWarEconomyPolicy.Options;
            bool record = ReignWarEconomyCohortControl.IsRecordingTrade;
            if (state == null || (!record && !options.QuietTradeEnabled) || !ReignNpcCaravanInvestments.IsSponsored(__0)) return;
            var realm = __0.CaravanPartyComponent?.Owner?.Clan?.Kingdom;
            bool atPeace = !options.QuietTradeWartimeEnabled && realm != null
                && !realm.IsEliminated && !ReignMilitaryReadiness.AtWar(realm);
            bool eligible = options.QuietTradeWartimeEnabled
                ? __0.MapFaction != null && !__0.MapFaction.IsEliminated : atPeace;
            if (!eligible && !record) return;
            __state = new RouteDecision { Previous = _decision, Party = __0, Options = options, CanInfluence = eligible,
                Record = record, Origin = __0.CurrentSettlement?.IsTown == true ? __0.CurrentSettlement.StringId : null };
            if (realm != null) __state.Peace.Add(realm, atPeace);
            _decision = __state;
        }

        private static Exception EndRoute(ref Town __result, ref MobileParty.NavigationType __2,
            ref bool __3, ref bool __4, RouteDecision __state, Exception __exception)
        {
            if (__state == null) return __exception;
            _decision = __state.Previous;
            if (__exception != null || State is not QuietTownTradeState state) return __exception;
            string key = ReignWarEconomyTransactions.GenerationKey(__state.Party);
            TradeRoute route = null;
            try { route = ChooseFundedRoute(state, key, __state, __result); }
            catch (Exception ex)
            {
                state.FreightFailures++;
                ReignBeta.Platform.Integration.ReignLog.Warn("Quiet-town route kept the native destination after a freight quote error: " + ex.GetType().Name);
            }
            if (route != null)
            {
                __result = route.Town;
                __2 = route.Navigation;
                __3 = route.Port && __state.Party.CurrentSettlement != null;
                __4 = route.Port;
                state.FreightRerouted++;
            }
            if (!__state.Record) return __exception;
            ResetAuditFor(state);
            if (__result != null && __state.Destinations.Any(town => town != null))
            {
                _decisions++;
                if (!Selections.TryGetValue(key, out var destinations))
                    Selections.Add(key, destinations = new Dictionary<string, ShadowSelection>(StringComparer.Ordinal));
                string actual = __result.Settlement.StringId;
                destinations[actual] = new ShadowSelection
                {
                    Actual = actual, Day = Today, Alternatives = __state.Destinations,
                    Limit = ClassifyRouteReach(__state, out double gap), NativeScoreGap = gap
                };
            }
            return __exception;
        }

        private static TradeRoute ChooseFundedRoute(QuietTownTradeState state, string key, RouteDecision decision, Town native)
        {
            if (decision.Origin == null || !decision.Options.QuietTradeEnabled
                || !ReignQuietFreight.PrepareDecision(state, key) || native == null) return null;
            var fallback = decision.Routes.FirstOrDefault(route => route.Town == native);
            if (fallback == null || !decision.Routes.Any(route => route.Town != native && route.Ranked > fallback.Ranked))
                return null;
            if (!state.OpenVisits.TryGetValue(key, out var departure) || departure.Town != decision.Origin) return null;
            var cargo = ReignQuietFreight.LoadCargo(departure, decision.Party);
            if (cargo == null) return null;

            var party = decision.Party;
            var models = NativeCampaign.Current.Models;
            double dailyCost = Math.Max(0, models.PartyWageModel.GetTotalWage(party, party.MemberRoster).ResultNumber)
                + ReignSiegeReadiness.NativeDailyFood(party) * Math.Max(0, party.CurrentSettlement.Town.GetItemPrice(DefaultItems.Grain, party));
            ReignQuietFreight.Forecast Estimate(TradeRoute route) => route.Forecast ??= ReignQuietFreight.Estimate(
                route.Town, party, cargo, dailyCost, route.Days);

            foreach (var candidate in decision.Routes.Where(route => route.Town != native && route.Ranked > fallback.Ranked)
                .OrderByDescending(route => route.Ranked))
            {
                state.FreightGuarded++;
                double rate = Estimate(fallback).Net / fallback.Days;
                double referenceDays = fallback.Days;
                foreach (var nearby in decision.Routes)
                {
                    if (nearby == candidate || nearby == fallback || nearby.Days > candidate.Days) continue;
                    double nearbyRate = Estimate(nearby).Net / nearby.Days;
                    if (nearbyRate <= rate) continue;
                    rate = nearbyRate;
                    referenceDays = nearby.Days;
                }
                var forecast = Estimate(candidate);
                int rebate = ReignQuietFreight.RequiredRebate(forecast.Net, candidate.Days, rate, candidate.Days > referenceDays);
                if (rebate == 0 || ReignQuietFreight.TryReserve(state, Market(state, candidate.Town.Settlement.StringId),
                    key, party, decision.Origin, candidate.Town, candidate.Days, forecast, rebate, Today, decision.Options))
                    return candidate;
                state.FreightRejected++;
            }
            return null;
        }

        internal static void PartyEnded(MobileParty party)
        {
            if (State is QuietTownTradeState state)
                ReignQuietFreight.Cancel(state, ReignWarEconomyTransactions.GenerationKey(party));
        }

        private static void BeginCandidate(MobileParty __0, Town __1)
        {
            var decision = _decision;
            if (decision?.Party != __0) return;
            decision.Candidate = __1;
            decision.BuyEligible = decision.BuyTotal = decision.SellEligible = decision.SellTotal = 0;
        }

        private static void ObserveBuyScore(int __1, float __result)
        {
            var decision = _decision;
            if (decision?.Candidate == null || !decision.CanInfluence || __result <= 0) return;
            decision.BuyTotal += __result;
            var category = ItemCategories.All[__1];
            if (category.Properties != ItemCategory.Property.BonusToFoodStores) decision.BuyEligible += __result;
        }

        private static void ObserveSellScore(MobileParty __0, int __2, float __result)
        {
            var decision = _decision;
            if (decision?.Candidate == null || decision.Party != __0 || !decision.CanInfluence || __result <= 0) return;
            decision.SellTotal += __result;
            var category = __0.ItemRoster.GetElementCopyAtIndex(__2).EquipmentElement.Item?.ItemCategory;
            if (category != null && decision.Candidate.MarketData.GetCategoryData(category).Demand > 0)
                decision.SellEligible += __result;
        }

        private static IEnumerable<CodeInstruction> ScoreTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = instructions.ToList();
            var sellCall = Required(typeof(CaravansCampaignBehavior), "CalculateTownSellScoreForCategory");
            var buyCall = Required(typeof(CaravansCampaignBehavior), "CalculateTownBuyScoreForCategory");
            var distanceCall = Required(typeof(CaravansCampaignBehavior), "AdjustVeryFarAddition");
            var sellStores = code.Select((instruction, index) => new { instruction, index }).Where(x => x.instruction.Calls(sellCall)).ToArray();
            var buyStores = code.Select((instruction, index) => new { instruction, index }).Where(x => x.instruction.Calls(buyCall)).ToArray();
            if (sellStores.Length != 1 || buyStores.Length != 1)
                throw new InvalidOperationException("Cannot identify independent native buy and sell contributions.");
            int sellIndex = ScoreLocal(code[sellStores[0].index + 2], OpCodes.Stloc, OpCodes.Stloc_S);
            int buyIndex = ScoreLocal(code[buyStores[0].index + 2], OpCodes.Stloc, OpCodes.Stloc_S);
            int distanceUse = code.FindIndex(instruction => instruction.Calls(distanceCall));
            if (distanceUse < 3 || code[distanceUse - 2].opcode != OpCodes.Ldc_R4
                || !Equals(code[distanceUse - 2].operand, .15f))
                throw new InvalidOperationException("Native caravan estimation no longer provides the reviewed journey days.");
            var travelDays = code[distanceUse - 3];
            int travelIndex = ScoreLocal(travelDays, OpCodes.Ldloc, OpCodes.Ldloc_S);
            var sums = Enumerable.Range(2, code.Count - 2).Where(i => code[i].opcode == OpCodes.Add
                && ScoreLocal(code[i - 2], OpCodes.Ldloc, OpCodes.Ldloc_S) == sellIndex
                && ScoreLocal(code[i - 1], OpCodes.Ldloc, OpCodes.Ldloc_S) == buyIndex).ToArray();
            if (sellIndex < 0 || buyIndex < 0 || travelIndex < 0 || sellIndex == buyIndex || sums.Length != 1
                || original.GetMethodBody().LocalVariables[sellIndex].LocalType != typeof(float)
                || original.GetMethodBody().LocalVariables[buyIndex].LocalType != typeof(float)
                || original.GetMethodBody().LocalVariables[travelIndex].LocalType != typeof(float))
                throw new InvalidOperationException("Native caravan score no longer adds the reviewed trade contributions.");

            int sum = sums[0];
            int end = sum + 1;
            while (end + 1 < code.Count && ScoreLocal(code[end], OpCodes.Ldloc, OpCodes.Ldloc_S) >= 0
                && code[end + 1].opcode == OpCodes.Mul) end += 2;
            if (code[end].opcode != OpCodes.Ret || end <= sum + 1 || code[end].labels.Count != 0 || code[end].blocks.Count != 0)
                throw new InvalidOperationException("Native caravan ranking no longer returns the reviewed adjusted score.");
            code.InsertRange(end, new[] {
                new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(OpCodes.Ldarg_2),
                new CodeInstruction(code[sum - 1].opcode, code[sum - 1].operand),
                new CodeInstruction(code[sum - 2].opcode, code[sum - 2].operand),
                new CodeInstruction(travelDays.opcode, travelDays.operand),
                new CodeInstruction(OpCodes.Ldarg_S, (byte)6), new CodeInstruction(OpCodes.Ldind_I4),
                new CodeInstruction(OpCodes.Ldarg_S, (byte)7), new CodeInstruction(OpCodes.Ldind_U1),
                CodeInstruction.Call(typeof(ReignQuietTownTrade), nameof(Rank))
            });
            return code;
        }

        private static int ScoreLocal(CodeInstruction instruction, OpCode wide, OpCode narrow)
        {
            if (wide == OpCodes.Ldloc)
            {
                if (instruction.opcode == OpCodes.Ldloc_0) return 0;
                if (instruction.opcode == OpCodes.Ldloc_1) return 1;
                if (instruction.opcode == OpCodes.Ldloc_2) return 2;
                if (instruction.opcode == OpCodes.Ldloc_3) return 3;
            }
            if (instruction.opcode != wide && instruction.opcode != narrow) return -1;
            return instruction.operand is LocalBuilder builder ? builder.LocalIndex
                : instruction.operand is LocalVariableInfo variable ? variable.LocalIndex
                : instruction.operand is byte small ? small : instruction.operand is int index ? index : -1;
        }

        private static float Rank(float native, MobileParty party, Town town, float buy, float sell, float travelDays,
            MobileParty.NavigationType navigation, bool port)
        {
            var decision = _decision;
            if (decision?.Party != party || decision.Candidate != town || native <= 0 || float.IsNaN(native)
                || float.IsInfinity(native) || State is not QuietTownTradeState state) return native;
            double buyWeight = 0, sellWeight = 0;
            float total = Math.Max(0, buy) + Math.Max(0, sell);
            bool safe = decision.CanInfluence && total > 0 && IsSafeMarket(decision, town);
            if (safe)
            {
                int today = Today;
                string id = town.Settlement.StringId;
                float buyShare = decision.BuyTotal <= 0 ? 0 : CanSpareStaples(town) ? 1 : decision.BuyEligible / decision.BuyTotal;
                float sellShare = decision.SellTotal <= 0 ? 0 : decision.SellEligible / decision.SellTotal;
                buyWeight = Math.Max(0, buy) / total * buyShare * QuietStrength(state, id, today, true, decision.Options);
                sellWeight = Math.Max(0, sell) / total * sellShare * QuietStrength(state, id, today, false, decision.Options);
            }
            double distanceBonus = Math.Min(1, buyWeight + sellWeight) * decision.Options.QuietTravelRankRate
                * ReignQuietFreight.DistanceWeight(travelDays, decision.Options);
            float ranked = decision.Options.QuietTradeEnabled
                ? (float)(Adjust(native, buyWeight, sellWeight, decision.Options.QuietTradeRate(true), decision.Options.QuietTradeRate(false))
                    + native * distanceBonus)
                : native;
            if (decision.Origin != null && decision.Options.QuietTradeEnabled && travelDays > 0
                && travelDays <= ReignQuietFreight.MaxLegDays)
                decision.Routes.Add(new TradeRoute { Town = town, Ranked = ranked,
                    Days = Math.Max(.25, travelDays), Navigation = navigation, Port = port });
            if (decision.Record)
            {
                string market = town.Settlement.StringId;
                ObserveRouteReach(decision, market, native, safe, buyWeight, sellWeight, distanceBonus);
                for (int i = 0; i < Presets.Length; i++)
                {
                    float score = (float)(Adjust(native, buyWeight, sellWeight, Presets[i].Buy, Presets[i].Sell)
                        + native * distanceBonus);
                    if (score <= decision.Scores[i]) continue;
                    decision.Scores[i] = score;
                    decision.Destinations[i] = market;
                }
            }
            // Choose after scoring all native candidates so no boost can bypass the nearby profit comparison.
            return native;
        }

        private static float Adjust(float score, double buying, double selling, double buyRate, double sellRate)
            => (float)(score * (1 + Math.Min(Math.Max(buyRate, sellRate), buying * buyRate + selling * sellRate)));

        private static void ObserveRouteReach(RouteDecision decision, string town, float native, bool safe,
            double buyWeight, double sellWeight, double distanceBonus)
        {
            float promoted = (float)(Adjust(native, buyWeight, sellWeight, BonusCeiling, BonusCeiling)
                + native * distanceBonus);
            if (native > decision.NativeScore)
            {
                decision.NativeTown = town;
                decision.NativeScore = native;
                decision.NativeScoreAtCeiling = promoted;
            }
            if (!safe) return;
            decision.FirstSafeTown ??= town;
            decision.HasOtherSafeTown |= town != decision.FirstSafeTown;
            if (buyWeight <= 0 && sellWeight <= 0) return;
            var candidate = new RankedMarket { Town = town, NativeScore = native, ScoreAtCeiling = promoted };
            if (promoted > decision.BestQuiet.ScoreAtCeiling)
            {
                decision.NextQuiet = decision.BestQuiet;
                decision.BestQuiet = candidate;
            }
            else if (promoted > decision.NextQuiet.ScoreAtCeiling)
                decision.NextQuiet = candidate;
        }

        private static RouteLimit ClassifyRouteReach(RouteDecision decision, out double gap)
        {
            gap = 0;
            if (!decision.CanInfluence) return RouteLimit.SponsorNotAtPeace;
            if (decision.FirstSafeTown == null
                || (!decision.HasOtherSafeTown && decision.FirstSafeTown == decision.NativeTown))
                return RouteLimit.NoSafeAlternative;
            var alternative = decision.BestQuiet.Town == decision.NativeTown ? decision.NextQuiet : decision.BestQuiet;
            if (alternative.Town == null) return RouteLimit.NoQuietAlternative;
            gap = Math.Max(0, decision.NativeScore / (double)alternative.NativeScore - 1);
            // With nonnegative directional weights summing to at most one, each score
            // difference is linear in the rates. Its maximum is at a corner of the box.
            if (alternative.ScoreAtCeiling > decision.NativeScoreAtCeiling)
                return RouteLimit.CanOvertakeNativeLeader;
            for (int i = FirstCeilingPreset; i < Presets.Length; i++)
                if (decision.Destinations[i] != null && decision.Destinations[i] != decision.NativeTown)
                    return RouteLimit.CanOvertakeNativeLeader;
            return alternative.ScoreAtCeiling <= decision.NativeScore
                ? RouteLimit.BeyondBonusCeiling : RouteLimit.NativeLeaderAlsoQualifies;
        }

        private static bool CanSpareStaples(Town town)
        {
            if (town.FoodStocksUpperLimit() <= 0) return false;
            double reserve = ReignWarEconomyPolicy.SubsistenceReserveRatio * town.FoodStocksUpperLimit();
            return Math.Min(town.FoodStocks, town.FoodStocks + ReignWarEconomyPolicy.SubsistenceForecastDays * town.FoodChange) >= reserve;
        }

        private static bool IsSafeMarket(RouteDecision decision, Town town)
        {
            if (!IsOpenNonHostileMarket(decision.Party, town)) return false;
            if (decision.Options.QuietTradeWartimeEnabled) return true;
            var realm = town.OwnerClan?.Kingdom;
            if (realm == null || realm.IsEliminated) return false;
            if (!decision.Peace.TryGetValue(realm, out bool peace))
                decision.Peace.Add(realm, peace = !ReignMilitaryReadiness.AtWar(realm));
            return peace;
        }

        internal static bool CanBonusAt(MobileParty party, Town town, WarEconomyOptions options)
        {
            if (!IsOpenNonHostileMarket(party, town)) return false;
            if (options.QuietTradeWartimeEnabled) return true;
            var sponsor = party.CaravanPartyComponent?.Owner?.Clan?.Kingdom;
            var market = town.OwnerClan?.Kingdom;
            return sponsor != null && market != null && !sponsor.IsEliminated && !market.IsEliminated
                && !ReignMilitaryReadiness.AtWar(sponsor) && !ReignMilitaryReadiness.AtWar(market);
        }

        private static bool IsOpenNonHostileMarket(MobileParty party, Town town)
        {
            var settlement = town?.Settlement;
            var sponsor = party?.MapFaction;
            var owner = settlement?.MapFaction;
            return sponsor != null && owner != null && !sponsor.IsEliminated && !owner.IsEliminated
                && !sponsor.IsAtWarWith(owner) && town.Security >= 40 && settlement.SiegeEvent == null
                && !settlement.IsUnderRaid && settlement.Party.MapEvent == null;
        }

        private static void ResetAuditFor(QuietTownTradeState state)
        {
            if (ReferenceEquals(_auditState, state)) return;
            _auditState = state;
            _decisions = _matchedDecisions = _matchedBuy = _matchedSell = 0;
            Selections.Clear();
            Arrivals.Clear();
            ReachByTown.Clear();
            foreach (var row in Shadow) row.Clear();
        }

        private static void ObserveShadow(QuietTownTradeState state, string key, QuietTradeVisit visit)
        {
            if (!ReignWarEconomyCohortControl.IsRecordingTrade) return;
            ResetAuditFor(state);
            if (!Arrivals.TryGetValue(key, out var selection) || selection.Actual != visit.Town) return;
            Arrivals.Remove(key);
            _matchedDecisions++;
            _matchedBuy += visit.Buy;
            _matchedSell += visit.Sell;
            if (!ReachByTown.TryGetValue(visit.Town, out var reach))
                ReachByTown.Add(visit.Town, reach = new RouteReach());
            int limit = (int)selection.Limit;
            reach.Stays[limit]++;
            reach.Bought[limit] += visit.Buy;
            reach.Sold[limit] += visit.Sell;
            reach.ScoreGap[limit] += selection.NativeScoreGap;
            for (int i = 0; i < Presets.Length; i++)
            {
                string alternate = selection.Alternatives[i];
                if (alternate == null || alternate == visit.Town) continue;
                var row = Shadow[i];
                row.ChangedStays++;
                Shift(row.Buy, visit.Town, alternate, visit.Buy);
                Shift(row.Sell, visit.Town, alternate, visit.Sell);
            }
        }

        private static void Shift(Dictionary<string, long> totals, string from, string to, long amount)
        {
            if (amount <= 0) return;
            totals.TryGetValue(from, out long removed);
            totals.TryGetValue(to, out long added);
            totals[from] = removed - amount;
            totals[to] = added + amount;
        }

        internal static JObject Diagnostics(bool detailed)
        {
            var state = State;
            var result = new JObject { ["bound"] = _bound, ["bindingError"] = _bindingError, ["firstDay"] = state?.FirstDay ?? -1,
                ["medianBuy"] = state?.MedianBuy ?? 0, ["medianSell"] = state?.MedianSell ?? 0 };
            if (state == null || !detailed) return result;
            int today = Today;
            var options = ReignWarEconomyPolicy.Options;
            var rows = new JArray();
            result["freight"] = new JObject { ["quotes"] = state.FreightQuotes, ["arrivals"] = state.FreightArrivals,
                ["guarded"] = state.FreightGuarded, ["rejected"] = state.FreightRejected, ["rerouted"] = state.FreightRerouted,
                ["paid"] = state.FreightPaid, ["paidVisits"] = state.FreightPaidVisits,
                ["unfunded"] = state.FreightUnfunded, ["failures"] = state.FreightFailures,
                ["reserved"] = state.FreightLegs.Values.Sum(leg => (long)leg.Reserved)
                    + state.OpenVisits.Values.Sum(visit => (long)(visit.Freight?.Leg?.Reserved ?? 0)),
                ["pendingRefunds"] = state.FreightRefunds.Values.Sum() };
            foreach (var town in Town.AllTowns.OrderBy(town => town.Settlement.StringId, StringComparer.Ordinal))
            {
                string id = town.Settlement.StringId;
                state.Markets.TryGetValue(id, out var market);
                var service = new JObject();
                if (market != null)
                    foreach (var day in market.Daily.OrderBy(day => day.Key))
                        service[day.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new JArray(day.Value.LargestBuy, day.Value.LargestSell);
                rows.Add(new JObject { ["town"] = id, ["kingdom"] = town.OwnerClan?.Kingdom?.StringId,
                    ["bought"] = market?.Bought ?? 0, ["sold"] = market?.Sold ?? 0,
                    ["boughtUnits"] = market?.BoughtUnits ?? 0, ["soldUnits"] = market?.SoldUnits ?? 0,
                    ["buyingStays"] = market?.BuyingStays ?? 0, ["sellingStays"] = market?.SellingStays ?? 0,
                    ["freightPaid"] = market?.FreightPaid ?? 0,
                    ["buyPressure"] = QuietStrength(state, id, today, true, options),
                    ["sellPressure"] = QuietStrength(state, id, today, false, options), ["service"] = service });
            }
            result["markets"] = rows;
            if (ReferenceEquals(state, _auditState))
            {
                result["shadow"] = new JObject { ["decisions"] = _decisions, ["matchedStays"] = _matchedDecisions,
                    ["matchedBuy"] = _matchedBuy, ["matchedSell"] = _matchedSell,
                    ["routeReach"] = new JArray(ReachByTown.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
                        new JObject { ["town"] = pair.Key, ["limits"] = new JArray(Enumerable.Range(0, (int)RouteLimit.Count)
                            .Where(i => pair.Value.Stays[i] > 0)
                            .Select(i => new JObject { ["reason"] = ((RouteLimit)i).ToString(),
                                ["stays"] = pair.Value.Stays[i], ["bought"] = pair.Value.Bought[i],
                                ["sold"] = pair.Value.Sold[i], ["nativeScoreGapSum"] = pair.Value.ScoreGap[i] })) })),
                    ["presets"] = new JArray(Shadow.Select((row, i) => new JObject {
                        ["buyRate"] = Presets[i].Buy, ["sellRate"] = Presets[i].Sell, ["changedStays"] = row.ChangedStays,
                        ["buyShift"] = JObject.FromObject(row.Buy), ["sellShift"] = JObject.FromObject(row.Sell) })) };
            }
            return result;
        }
    }
}
