using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Helpers;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Economy;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors.AiBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignFrontierRaids
    {
        private const string HookOwner = "com.bannerlordreign.reign.frontierraids";
        private const double FrontierTravelDays = 2;
        private const double RaidWorkDays = 1;
        private const double DispatchLifeDays = 4;
        private const double RetainHistoryDays = 365;
        private const float MinimumHealthyFraction = 0.70f;
        private const float DefensePriority = 0.03f;
        private static Harmony _harmony;
        private static string _bindingError = "";
        [ThreadStatic] private static RaidThink _think;
        private static ReignFrontierRaidState _sampleState;
        private static readonly HashSet<string> SampledParties = new HashSet<string>(StringComparer.Ordinal);
        private static double _sampleDay = -1;
        private static ReignFrontierRaidState State => ReignWarEconomyTransactions.State?.FrontierRaids;
        private static WarEconomyOptions Options => ReignWarEconomyPolicy.Options;
        private static double Now => CampaignTime.Now.ToDays;

        private sealed class RaidThink
        {
            public MobileParty Party;
            public string Key;
            public AiBehavior InitialBehavior;
            public Settlement InitialTarget;
            public bool ShortFoodOverride;
            public bool FoodDenied;
            public Settlement Offered;
            public Dictionary<Settlement, bool> BoundSettlementPressure;
        }

        internal static void Install()
        {
            if (_harmony != null || _bindingError.Length != 0) return;
            var harmony = new Harmony(HookOwner);
            try
            {
                Patch(harmony, AccessTools.Method(typeof(AiPartyThinkBehavior), "PartyHourlyAiTick",
                    new[] { typeof(MobileParty) }), nameof(BeforePartyThink), finalizer: nameof(AfterPartyThink));
                Patch(harmony, AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.AiHourlyTick),
                    new[] { typeof(MobileParty), typeof(PartyThinkParams) }), nameof(BeforeScores), nameof(AfterScores));
                Patch(harmony, AccessTools.Method(typeof(AiMilitaryBehavior), "GetFoodScoreForActionType",
                    new[] { typeof(PartyThinkParams), typeof(Army.ArmyTypes) }), postfix: nameof(AllowShortRaidCandidates));
                Patch(harmony, AccessTools.Method(typeof(AiMilitaryBehavior), "CalculateMilitaryBehaviorForSettlement",
                    new[] { typeof(Settlement), typeof(Army.ArmyTypes), typeof(AiBehavior), typeof(PartyThinkParams),
                        typeof(float), typeof(float), typeof(float), typeof(float) }), nameof(RequireShortRaidProvisions));
                _harmony = harmony;
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(HookOwner);
                _bindingError = error.GetType().Name + ": " + error.Message;
                ReignLog.Warn("NPC frontier raid hooks could not be installed. " + _bindingError);
            }
        }

        private static void Patch(Harmony harmony, System.Reflection.MethodInfo original, string prefix = null,
            string postfix = null, string finalizer = null)
        {
            if (original == null) throw new MissingMethodException(prefix ?? postfix ?? finalizer);
            harmony.Patch(original, prefix == null ? null : new HarmonyMethod(typeof(ReignFrontierRaids), prefix),
                postfix == null ? null : new HarmonyMethod(typeof(ReignFrontierRaids), postfix),
                finalizer: finalizer == null ? null : new HarmonyMethod(typeof(ReignFrontierRaids), finalizer));
        }

        internal static void MarkSiegeDenied(MobileParty commander, Settlement siegeTarget, string reason)
        {
            var state = State;
            if (state == null || commander?.IsLordParty != true || commander.LeaderHero?.Clan == Clan.PlayerClan
                || !(commander.MapFaction is Kingdom) || !(siegeTarget?.MapFaction is Kingdom enemy)
                || !commander.MapFaction.IsAtWarWith(enemy)) return;
            string key = ReignWarEconomyTransactions.GenerationKey(commander);
            if (state.Denials.TryGetValue(key, out var previous) && previous != null
                && previous.Target == siegeTarget.StringId && previous.Reason == reason && Math.Floor(previous.Day) == Math.Floor(Now)) return;
            state.Denials[key] = new ReignFrontierSiegeDenial { Day = Now, Target = siegeTarget.StringId, Enemy = enemy.StringId, Reason = reason };
            state.Count("siegeDenied");
        }

        private static bool IsNpcLord(MobileParty party) => party?.IsLordParty == true && party.IsActive
            && !party.IsMainParty && party.LeaderHero is Hero leader && leader.Clan != null
            && leader.Clan != Clan.PlayerClan && !leader.IsDead && !leader.IsPrisoner
            && party.MapFaction is Kingdom && !party.IsDisbanding;

        private static bool CanChangeOrder(MobileParty party) => IsNpcLord(party)
            && party.Army == null && party.AttachedTo == null && party.MapEvent == null && party.SiegeEvent == null
            && !party.IsCurrentlyUsedByAQuest && !party.IsTransitionInProgress && !party.ShouldBeIgnored
            && !party.Ai.IsDisabled && !party.Ai.DoNotMakeNewDecisions
            && ReignServices.CampaignCommand?.ActiveOrderFor(party.LeaderHero.StringId) == null;

        private static bool IsAvailable(MobileParty party) => CanChangeOrder(party)
            && (party.DefaultBehavior == AiBehavior.Hold || party.DefaultBehavior == AiBehavior.PatrolAroundPoint)
            && !UnderThreat(party) && Healthy(party) && party.LeaderHero.CanRaid;

        private static bool UnderThreat(MobileParty party) => party.Ai.IsAlerted
            || party.ShortTermBehavior == AiBehavior.EngageParty || party.ShortTermBehavior == AiBehavior.GoAroundParty
            || party.ShortTermBehavior == AiBehavior.FleeToPoint || party.ShortTermBehavior == AiBehavior.FleeToGate
            || party.ShortTermBehavior == AiBehavior.FleeToParty;

        private static bool Healthy(MobileParty party) => party.MemberRoster.TotalManCount > 0
            && party.MemberRoster.TotalHealthyCount >= party.MemberRoster.TotalManCount * MinimumHealthyFraction;

        private static bool IsRaidTarget(MobileParty party, Settlement target) => target?.IsVillage == true
            && target.MapFaction is Kingdom && target.Village.VillageState == Village.VillageStates.Normal
            && target.Party.MapEvent == null && target.SiegeEvent == null
            && party.MapFaction.IsAtWarWith(target.MapFaction);

        private static string Front(MobileParty party, Settlement target)
            => $"{party.MapFaction.StringId}>{target.MapFaction.StringId}";

        private static void BeforePartyThink(MobileParty __0, out RaidThink __state)
        {
            __state = _think;
            _think = null;
            var state = State;
            if (state == null || state.Orders.Count == 0 || NativeCampaignUnavailable() || !IsNpcLord(__0)) return;
            // Recheck our own order even on a partial-hour slot when native scoring sleeps.
            string key = ReignWarEconomyTransactions.GenerationKey(__0);
            if (state.Orders.TryGetValue(key, out var order)
                && !__0.IsTransitionInProgress
                && (!OwnsMove(__0, order) || !CanChangeOrder(__0) || !Options.Enabled("economyRaidFrontierDispatchEnabled")
                    || order.ExpiresDay <= Now || UnderThreat(__0) || !Healthy(__0) || !__0.LeaderHero.CanRaid
                    || !IsRaidTarget(__0, __0.TargetSettlement) || order.Front != Front(__0, __0.TargetSettlement)))
                ReleaseOwnedOrder(__0, key, order);
        }

        private static bool NativeCampaignUnavailable() => TaleWorlds.CampaignSystem.Campaign.Current?.GameStarted != true;

        private static void BeforeScores(MobileParty __0, PartyThinkParams __1)
        {
            if (State == null || NativeCampaignUnavailable() || !IsNpcLord(__0)
                || !__0.MapFaction.FactionsAtWarWith.Any(faction => faction is Kingdom)) return;
            _think = new RaidThink
            {
                Party = __0, Key = ReignWarEconomyTransactions.GenerationKey(__0),
                InitialBehavior = __0.DefaultBehavior, InitialTarget = __0.TargetSettlement
            };
        }

        private static Exception AfterPartyThink(MobileParty __0, Exception __exception, RaidThink __state)
        {
            var think = _think;
            _think = __state;
            var state = State;
            if (__exception != null || think?.Party != __0 || state == null
                || __0.DefaultBehavior != AiBehavior.RaidSettlement || !IsRaidTarget(__0, __0.TargetSettlement)) return __exception;
            var target = __0.TargetSettlement;
            string front = Front(__0, target);
            if (think.InitialBehavior != AiBehavior.RaidSettlement || think.InitialTarget != target)
                state.ForFront(front).Selected++;
            if (think.Offered != target) return __exception;
            state.LastDispatchDays[front] = Now;
            state.LastPartyDispatchDays[think.Key] = Now;
            state.Orders[think.Key] = new ReignFrontierRaidOrder
            {
                Target = think.Offered.StringId, Front = front, ExpiresDay = Now + DispatchLifeDays
            };
            state.ForFront(front).Dispatched++;
            return __exception;
        }

        private static void AllowShortRaidCandidates(PartyThinkParams __0, Army.ArmyTypes __1, ref float __result)
        {
            if (_think?.Party != __0.MobilePartyOf || __1 != Army.ArmyTypes.Raider || __0.WillGatherAnArmy || __result > 0f) return;
            var party = _think.Party;
            _think.FoodDenied = true;
            bool owns = State.Orders.TryGetValue(_think.Key, out var order) && OwnsMove(party, order);
            if (!Options.Enabled("economyRaidShortTripEnabled") || (!IsAvailable(party) && !owns)
                || party.GetNumDaysForFoodToLast() < Options.Number("economyRaidShortTripMinimumFoodDays")) return;
            _think.ShortFoodOverride = true;
            __result = 1f;
        }

        private static bool RequireShortRaidProvisions(Settlement __0, Army.ArmyTypes __1, PartyThinkParams __3)
        {
            if (_think?.Party != __3.MobilePartyOf || __1 != Army.ArmyTypes.Raider || !_think.ShortFoodOverride) return true;
            var party = _think.Party;
            return IsRaidTarget(party, __0) && TryApproach(party, __0, out double outward, out bool port)
                && HasShortTripFood(party, __0, outward, port);
        }

        private static double UnitsPerDay(MobileParty party)
        {
            double expected = TaleWorlds.CampaignSystem.Campaign.Current.EstimatedAverageLordPartySpeed;
            double speed = party.Speed > 0f ? Math.Min(party.Speed, expected) : expected;
            return speed * CampaignTime.HoursInDay;
        }

        private static bool TryApproach(MobileParty party, Settlement target, out double days, out bool port)
        {
            port = false;
            days = double.PositiveInfinity;
            double rate = UnitsPerDay(party);
            if (!(rate > 0) || party.Position.Distance(target.Position) > rate * FrontierTravelDays) return false;
            AiHelper.GetBestNavigationTypeAndAdjustedDistanceOfSettlementForMobileParty(party, target, false,
                out var navigation, out float distance, out _);
            if (navigation != MobileParty.NavigationType.None && distance >= 0) days = distance / rate;
            if (target.HasPort && party.HasNavalNavigationCapability)
            {
                AiHelper.GetBestNavigationTypeAndAdjustedDistanceOfSettlementForMobileParty(party, target, true,
                    out navigation, out distance, out _);
                if (navigation != MobileParty.NavigationType.None && distance >= 0 && distance / rate < days)
                {
                    days = distance / rate;
                    port = true;
                }
            }
            return days <= FrontierTravelDays;
        }

        private static bool HasShortTripFood(MobileParty party, Settlement target, double outward, bool fromPort)
        {
            double stockDays = party.GetNumDaysForFoodToLast();
            double availableForReturn = stockDays - outward - RaidWorkDays - Options.Number("economyRaidShortTripFoodBufferDays");
            if (availableForReturn < 0 || stockDays < Options.Number("economyRaidShortTripMinimumFoodDays")) return false;
            double maxDistance = UnitsPerDay(party) * availableForReturn;
            var distances = TaleWorlds.CampaignSystem.Campaign.Current.Models.MapDistanceModel;
            var candidates = party.MapFaction.Fiefs.Select(town => town.Settlement)
                .Where(home => home.SiegeEvent == null && (!fromPort || home.HasPort)
                    && home.Position.Distance(target.Position) <= maxDistance)
                .OrderBy(home => home.Position.Distance(target.Position)).Take(4);
            foreach (var home in candidates)
            {
                float route = distances.GetDistance(target, home, fromPort, fromPort, party.NavigationCapability);
                if (route >= 0 && route <= maxDistance) return true;
            }
            return false;
        }

        private static void AfterScores(MobileParty __0, PartyThinkParams __1)
        {
            var think = _think;
            var state = State;
            if (think?.Party != __0 || state == null) return;
            var party = __0;
            if (party.Army != null || party.AttachedTo != null) { Sample(think, "inArmy"); return; }
            if (!CanChangeOrder(party) || UnderThreat(party)) { Sample(think, "busy"); return; }
            if (!party.LeaderHero.CanRaid) { Sample(think, "raidProhibited"); return; }

            bool dispatchEnabled = Options.Enabled("economyRaidFrontierDispatchEnabled");
            bool fallbackEnabled = Options.Enabled("economyRaidOffensiveFallbackEnabled");
            bool adjust = dispatchEnabled || fallbackEnabled || Options.Enabled("economyRaidShortTripEnabled");
            state.Orders.TryGetValue(think.Key, out var order);
            bool owned = OwnsMove(party, order);
            bool available = (owned || IsAvailable(party)) && !__1.DoNotChangeBehavior;
            var scores = __1.AIBehaviorScores;
            AIBehaviorData candidate = AIBehaviorData.Invalid;
            float candidateScore = 0, highestScore = 0;
            bool seesRaid = false, positiveRaid = false;
            bool defense = scores.Any(entry => entry.Item1.AiBehavior == AiBehavior.DefendSettlement
                && entry.Item2 >= DefensePriority);
            double day = Now;
            state.Denials.TryGetValue(think.Key, out var denial);
            if (!fallbackEnabled || !available || denial == null || day - denial.Day > Options.Number("economyRaidFallbackDays"))
                denial = null;

            for (int i = 0; i < scores.Count; i++)
            {
                var (move, score) = scores[i];
                if (move.AiBehavior != AiBehavior.RaidSettlement || move.WillGatherArmy || !(move.Party is Settlement target))
                {
                    highestScore = Math.Max(highestScore, score);
                    continue;
                }
                seesRaid = true;
                if (score <= 0 || !IsRaidTarget(party, target)) continue;
                positiveRaid = true;
                if (adjust && available && !owned && !defense)
                {
                    score *= TargetPreference(think, denial, target, day);
                    __1.SetBehaviorScore(move, score);
                }
                highestScore = Math.Max(highestScore, score);
                if (dispatchEnabled && available && !defense && score > candidateScore
                    && (owned ? target.StringId == order.Target : DispatchReady(state, think, target, day))
                    && TryApproach(party, target, out _, out _))
                {
                    candidate = move;
                    candidateScore = score;
                }
            }

            Sample(think, positiveRaid ? "candidate" : think.FoodDenied ? "food" : seesRaid ? "nativeRisk" : "noTarget");
            if (!dispatchEnabled || !available || defense || candidate == AIBehaviorData.Invalid)
            {
                if (owned && (defense || candidate == AIBehaviorData.Invalid)) ReleaseOwnedOrder(party, think.Key, order);
                return;
            }

            // Use the native candidate and let the native think loop apply the order. The
            // daily front cooldown is charged only after that loop actually chooses the raid.
            __1.SetBehaviorScore(candidate, Math.Max(1.01f, highestScore + 0.01f));
            if (!owned) think.Offered = (Settlement)candidate.Party;
        }

        private static bool DispatchReady(ReignFrontierRaidState state, RaidThink think, Settlement target, double day)
        {
            double interval = Options.Number("economyRaidFrontierDispatchIntervalDays");
            if (state.LastPartyDispatchDays.TryGetValue(think.Key, out double lastParty) && day - lastParty < interval) return false;
            return !state.LastDispatchDays.TryGetValue(Front(think.Party, target), out double lastFront) || day - lastFront >= interval;
        }

        private static float TargetPreference(RaidThink think, ReignFrontierSiegeDenial denial, Settlement target, double day)
        {
            var bound = target.Village.Bound;
            double score = 1d;
            if (denial != null && denial.Enemy == target.MapFaction.StringId)
            {
                double bonus = Options.Number("economyRaidFallbackScoreMultiplier");
                bool priority = bound != null && (bound.StringId == denial.Target || bound.Town?.FoodStocks < 100);
                score *= priority ? bonus : 1 + (bonus - 1) * 0.5d;
            }
            double repeated = Options.Number("economyRaidRepeatScoreMultiplier");
            double window = Options.Number("economyRaidRepeatPenaltyDays");
            if (RecentDamage(target.Village, day, window)) score *= repeated;
            if (bound == null || bound.BoundVillages.Count == 0) return (float)score;
            think.BoundSettlementPressure ??= new Dictionary<Settlement, bool>();
            if (!think.BoundSettlementPressure.TryGetValue(bound, out bool pressured))
            {
                int affected = bound.BoundVillages.Count(village => VillageDamagedOrRecovering(village, day, window));
                pressured = affected > 0 && affected * 100d >=
                    bound.BoundVillages.Count * Options.Number("economyRaidSameTownSupplyPenaltyThresholdPercent");
                think.BoundSettlementPressure.Add(bound, pressured);
            }
            return (float)(pressured ? score * repeated : score);
        }

        private static bool RecentDamage(Village village, double day, double window)
        {
            if (window <= 0) return false;
            if (State.LastDamageDays.TryGetValue(village.Settlement.StringId, out double hit) && day >= hit && day - hit < window) return true;
            return ReignRaidFoodDisruption.State?.Villages.TryGetValue(village.StringId, out var evidence) == true
                && evidence != null && evidence.LastDamageHours >= 0
                && day >= evidence.LastDamageHours / CampaignTime.HoursInDay
                && day - evidence.LastDamageHours / CampaignTime.HoursInDay < window;
        }

        private static bool VillageDamagedOrRecovering(Village village, double day, double window)
            => village.VillageState != Village.VillageStates.Normal || RecentDamage(village, day, window)
                || (Options.Enabled("economyRaidFoodEnabled") && ReignRaidFoodDisruption.Effective(village) < 0.9f);

        private static bool OwnsMove(MobileParty party, ReignFrontierRaidOrder order)
            => order != null && party.DefaultBehavior == AiBehavior.RaidSettlement && party.TargetSettlement?.StringId == order.Target;

        private static void ReleaseOwnedOrder(MobileParty party, string key, ReignFrontierRaidOrder order)
        {
            if (!State.Orders.Remove(key)) return;
            State.OrdersReleased++;
            if (!OwnsMove(party, order) || !CanChangeOrder(party) || UnderThreat(party)) return;
            party.SetMoveModeHold();
        }

        private static void Sample(RaidThink think, string reason)
        {
            var state = State;
            double day = Math.Floor(Now);
            if (!ReferenceEquals(_sampleState, state) || _sampleDay != day)
            {
                SampledParties.Clear();
                _sampleState = state;
                _sampleDay = day;
            }
            if (SampledParties.Add(think.Key)) state.Count(reason);
        }

        internal static void OnVillageStateChanged(Village village, Village.VillageStates oldState,
            Village.VillageStates newState, MobileParty party)
        {
            if (State == null || oldState == newState || !IsNpcLord(party) || !(village?.Settlement?.MapFaction is Kingdom)) return;
            var tally = State.ForFront(Front(party, village.Settlement));
            if (newState == Village.VillageStates.BeingRaided) tally.Started++;
            if (newState == Village.VillageStates.Looted) State.LastDamageDays[village.Settlement.StringId] = Now;
        }

        internal static void OnRaidCompleted(BattleSideEnum winner, RaidEventComponent raid)
        {
            var target = raid?.MapEventSettlement;
            var party = raid?.MapEvent?.AttackerSide?.LeaderParty?.MobileParty;
            if (State == null || target?.IsVillage != true || !(target.MapFaction is Kingdom) || !IsNpcLord(party)) return;
            var tally = State.ForFront(Front(party, target));
            if (target.Village.VillageState == Village.VillageStates.Looted) tally.CompletedLooting++;
            else
            {
                tally.Interrupted++;
                if (raid.RaidDamage > 0) tally.PartialDamage++;
            }
            if (raid.RaidDamage > 0) State.LastDamageDays[target.StringId] = Now;
        }

        internal static void OnMapEventEnded(MapEvent mapEvent)
        {
            if (State == null || State.Orders.Count == 0 || mapEvent == null) return;
            foreach (var party in mapEvent.InvolvedParties ?? Enumerable.Empty<PartyBase>())
            {
                var mobile = party?.MobileParty;
                if (mobile != null && State.Orders.Remove(ReignWarEconomyTransactions.GenerationKey(mobile))) State.OrdersReleased++;
            }
        }

        internal static void Prune(int day)
        {
            var state = State;
            if (state == null) return;
            foreach (var entry in state.Denials.Where(entry => entry.Value == null || day - entry.Value.Day > 30).ToArray())
                state.Denials.Remove(entry.Key);
            foreach (var entry in state.Orders.Where(entry => entry.Value == null || day - entry.Value.ExpiresDay > 2).ToArray())
                state.Orders.Remove(entry.Key);
            PruneTimes(state.LastDamageDays, day);
            PruneTimes(state.LastDispatchDays, day);
            PruneTimes(state.LastPartyDispatchDays, day);
        }

        private static void PruneTimes(Dictionary<string, double> times, int day)
        {
            foreach (var entry in times.Where(entry => day - entry.Value > RetainHistoryDays).ToArray())
                times.Remove(entry.Key);
        }

        internal static JObject Diagnostics()
        {
            var state = State;
            return new JObject
            {
                ["version"] = 1, ["hooksHealthy"] = _harmony != null && _bindingError.Length == 0,
                ["bindingError"] = _bindingError, ["activeDispatches"] = state?.Orders.Count ?? 0,
                ["ordersReleased"] = state?.OrdersReleased ?? 0,
                ["candidateSamples"] = state == null ? new JObject() : JObject.FromObject(state.Reasons),
                ["recentSiegeDenials"] = state == null ? new JArray() : new JArray(state.Denials.Values.Where(denial => denial != null)
                    .OrderByDescending(denial => denial.Day).Take(16).Select(denial => JObject.FromObject(denial))),
                ["fronts"] = state == null ? new JObject() : JObject.FromObject(state.Tallies)
            };
        }
    }
}
