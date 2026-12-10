using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Economy;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignSiegeReadiness
    {
        private const string EnabledKey = "economySiegeReadinessEnabled";
        private const double RetestDays = 0.25d;
        private static readonly Dictionary<string, (string Target, string Reason, double RetryDay)> RecentDenials
            = new Dictionary<string, (string, string, double)>(StringComparer.Ordinal);
        private static readonly Dictionary<string, MobileParty> PreparingParties = new Dictionary<string, MobileParty>(StringComparer.Ordinal);
        [ThreadStatic] private static (MobileParty Party, Settlement Target) _approvedNativeOrder;
        private static object _nativeBesiegeDetail;
        private static EconomySiegePreflightState _denialScope;
        private static Harmony _harmony;
        private static bool _bound;
        private static string _bindingError = "";
        private static EconomySiegePreflightState State => ReignWarEconomyTransactions.State?.SiegeReadiness;
        private static bool Enabled => ReignWarEconomyPolicy.Options.Enabled(EnabledKey);

        internal static void Install()
        {
            if (_harmony != null) return;
            _harmony = new Harmony("com.bannerlordreign.siegereadiness");
            try
            {
                Patch(typeof(Kingdom), nameof(Kingdom.CreateArmy), nameof(BeforeArmyCreation),
                    new[] { typeof(Hero), typeof(Settlement), typeof(Army.ArmyTypes), typeof(MBReadOnlyList<MobileParty>) });
                // Bind the implementation rather than the small public wrapper, which native callers can inline.
                var actionDetail = AccessTools.Inner(typeof(SetPartyAiAction), "SetPartyAiActionDetail");
                _nativeBesiegeDetail = Enum.Parse(actionDetail, nameof(AiBehavior.BesiegeSettlement));
                Patch(typeof(SetPartyAiAction), "ApplyInternal", nameof(BeforeNativeSiegeOrder),
                    new[] { typeof(MobileParty), typeof(Settlement), typeof(MobileParty), typeof(CampaignVec2),
                        actionDetail, typeof(MobileParty.NavigationType), typeof(bool), typeof(bool) },
                    nameof(RestoreNativeSiegeOrder));
                Patch(typeof(MobileParty), nameof(MobileParty.SetMoveBesiegeSettlement), nameof(BeforeSiegeMovement),
                    new[] { typeof(Settlement), typeof(MobileParty.NavigationType) });
                Patch(typeof(EncounterManager), nameof(EncounterManager.StartSettlementEncounter), nameof(BeforeNativeSiegeArrival),
                    new[] { typeof(MobileParty), typeof(Settlement) });
                var thinker = AccessTools.TypeByName("TaleWorlds.CampaignSystem.CampaignBehaviors.AiBehaviors.AiMilitaryBehavior");
                Patch(thinker, "CalculateMilitaryBehaviorForSettlement", nameof(BeforeNativeSiegeCandidate));
                _bound = true;
            }
            catch (Exception error)
            {
                _harmony.UnpatchAll(_harmony.Id);
                _bindingError = error.Message;
                ReignLog.Exception("Siege expedition readiness binding", error);
            }
        }

        private static void Patch(Type owner, string method, string prefix, Type[] parameters = null, string finalizer = null)
        {
            var original = owner == null ? null : AccessTools.Method(owner, method, parameters);
            if (original == null) throw new MissingMethodException(owner?.FullName ?? "Campaign AI", method);
            _harmony.Patch(original, prefix: new HarmonyMethod(typeof(ReignSiegeReadiness), prefix),
                finalizer: finalizer == null ? null : new HarmonyMethod(typeof(ReignSiegeReadiness), finalizer));
        }

        private static bool BeforeArmyCreation(Hero armyLeader, Settlement targetSettlement,
            Army.ArmyTypes selectedArmyType, MBReadOnlyList<MobileParty> partiesToCallToArmy)
        {
            if (selectedArmyType != Army.ArmyTypes.Besieger) return true;
            return TryPrepare(armyLeader?.PartyBelongedTo, targetSettlement, true, partiesToCallToArmy, false, out _);
        }

        private static bool BeforeNativeSiegeOrder(MobileParty owner, Settlement settlement, object detail,
            MobileParty.NavigationType navigationType, bool isFromPort, out (MobileParty Party, Settlement Target) __state)
        {
            __state = _approvedNativeOrder;
            if (!_nativeBesiegeDetail.Equals(detail)
                || (owner.DefaultBehavior == AiBehavior.BesiegeSettlement && owner.TargetSettlement == settlement
                    && owner.DesiredAiNavigationType == navigationType && owner.StartTransitionNextFrameToExitFromPort == isFromPort))
                return true;

            if (!TryPrepare(owner, settlement, false, null, false, out _)) return false;
            _approvedNativeOrder = (owner, settlement);
            return true;
        }

        private static void RestoreNativeSiegeOrder((MobileParty Party, Settlement Target) __state)
            => _approvedNativeOrder = __state;

        private static bool BeforeSiegeMovement(MobileParty __instance, Settlement settlement)
            => (_approvedNativeOrder.Party == __instance && _approvedNativeOrder.Target == settlement)
                || TryPrepare(__instance, settlement, false, null, false, out _);

        private static bool BeforeNativeSiegeArrival(MobileParty attackerParty, Settlement settlement)
        {
            if (attackerParty.DefaultBehavior != AiBehavior.BesiegeSettlement || attackerParty.TargetSettlement != settlement
                || attackerParty.ShortTermBehavior == AiBehavior.AssaultSettlement || attackerParty.BesiegedSettlement != null
                || settlement.SiegeEvent != null || settlement.Party.MapEvent != null || attackerParty.MapEvent != null
                || Mission.Current != null)
                return true;

            if (TryPrepare(attackerParty, settlement, false, null, true, out _)) return true;
            attackerParty.SetMoveModeHold();
            return false;
        }

        private static bool BeforeNativeSiegeCandidate(Settlement settlement, Army.ArmyTypes missionType, PartyThinkParams p)
        {
            if (!Enabled || missionType != Army.ArmyTypes.Besieger || p.MobilePartyOf is not { } party
                || party.BesiegedSettlement != null || RecentDenials.Count == 0) return true;
            EnsureDenialScope(State);
            return !RecentDenials.TryGetValue(party.StringId, out var denied) || denied.Target != settlement.StringId
                || CampaignTime.Now.ToDays >= denied.RetryDay;
        }

        internal static bool TryPrepare(MobileParty party, Settlement target, bool formingArmy,
            IEnumerable<MobileParty> invitedParties, bool arrived, out string reason)
        {
            reason = "";
            var state = State;
            if (!_bound || !Enabled || state == null || NativeCampaign.Current?.GameStarted != true
                || party?.IsActive != true || party.MapFaction is not Kingdom kingdom || target?.IsFortification != true
                || target.MapFaction == null || !kingdom.IsAtWarWith(target.MapFaction)
                || party.IsMainParty || party.Army?.Parties.Contains(MobileParty.MainParty) == true
                || (party.Army != null && party.Army.LeaderParty != party)
                || party.BesiegedSettlement == target || target.SiegeEvent != null)
                return true;

            EnsureDenialScope(state);
            var key = ReignWarEconomyTransactions.GenerationKey(party);
            var options = ReignWarEconomyPolicy.Options;
            bool assembly = formingArmy || (!arrived && party.Army?.IsWaitingForArmyMembers() == true);
            IEnumerable<MobileParty> members = ReignArmyUpkeep.AssembledParties(party);
            if (assembly)
            {
                IEnumerable<MobileParty> expected = invitedParties ?? party.Army?.Parties;
                if (expected != null) members = members.Concat(expected);
            }
            var force = members.Where(member => member?.IsActive == true && member.MapFaction == kingdom)
                .Distinct(ReignWarEconomyReferenceComparer<MobileParty>.Instance).ToArray();
            double travel = arrived ? 0 : EstimateTravelDays(party, target);
            double gathering = assembly ? 1d : 0d;
            double camp = (target.IsTown ? 5d : 4d) + 0.5d * Math.Max(0, target.Town.GetWallLevel() - 1) + 0.5d;
            double early = Math.Min(camp, WarEconomyOptions.LongSiegeDays);
            double late = camp - early;
            double soldiers = force.Sum(member => (double)Math.Max(0, member.MemberRoster.TotalManCount));
            bool usesArmy = formingArmy || party.Army != null;
            double armyFoodSurcharge = usesArmy ? ReignArmyUpkeep.FoodSurcharge(options) : 0;
            double siegeFoodDays = options.SiegeFoodMultiplier
                * (WarEconomyOptions.SiegeCampFoodSurcharge * early + WarEconomyOptions.LongSiegeFoodSurcharge * late);
            double perDayFood = force.Sum(NativeDailyFood);
            double food = perDayFood * ((travel + gathering + camp) * (1d + armyFoodSurcharge) + siegeFoodDays);
            double armyGold = usesArmy ? soldiers * ReignArmyUpkeep.GoldPerSoldier(options) * (travel + gathering + camp) : 0;
            double campGold = (100d + soldiers) * options.SiegeGoldMultiplier * (early + late * WarEconomyOptions.LongSiegeGoldFactor);
            double requiredGold = Math.Ceiling(armyGold + campGold);
            double reservedElsewhere = state.Active.Where(row => row.Key != key && row.Value.Kingdom == kingdom.StringId
                    && PreparingParties.TryGetValue(row.Key, out var otherParty) && OwnsPreparation(otherParty, row.Value))
                .Sum(row => row.Value.ArmyGold + row.Value.CampGold);
            double available = Math.Max(0d, kingdom.KingdomBudgetWallet - reservedElsewhere);
            double carried = force.Sum(member => (double)Math.Max(0, member.Food));
            bool gatheringFoodShort = assembly && force.Any(member => member.Food + 1e-7d < NativeDailyFood(member) * gathering);

            if (double.IsInfinity(travel)) reason = "no_reachable_siege_route";
            else if (requiredGold > available) reason = "insufficient_kingdom_gold";
            else if (food > carried + 1e-7d || gatheringFoodShort) reason = "insufficient_carried_food";
            if (reason.Length != 0)
            {
                RecordDenial(state, party, target, reason);
                return false;
            }

            if (!state.Active.TryGetValue(key, out var existing) || existing.Target != target.StringId)
                state.Accepted++;
            RecentDenials.Remove(party.StringId);
            PreparingParties[key] = party;
            state.Active[key] = new EconomySiegePreparation
            {
                Party = party.StringId, Kingdom = kingdom.StringId, Target = target.StringId, Defender = target.MapFaction.StringId,
                ArmyGold = armyGold, CampGold = campGold, RequiredFood = food, TravelDays = travel + gathering, CampDays = camp,
                Gathering = assembly
            };
            return true;
        }

        internal static string DescribeFailure(string reason) => reason switch
        {
            "insufficient_kingdom_gold" => "The kingdom does not have enough uncommitted gold for the march and siege.",
            "insufficient_carried_food" => "The expedition must gather more provisions before marching to the siege.",
            _ => "The expedition has no reachable route to the siege."
        };

        private static void RecordDenial(EconomySiegePreflightState state, MobileParty party, Settlement target, string reason)
        {
            double now = CampaignTime.Now.ToDays;
            if (RecentDenials.TryGetValue(party.StringId, out var previous) && previous.Target == target.StringId
                && previous.Reason == reason && now < previous.RetryDay) return;
            RecentDenials[party.StringId] = (target.StringId, reason, now + RetestDays);
            switch (reason)
            {
                case "insufficient_kingdom_gold": state.DeniedGold++; break;
                case "insufficient_carried_food": state.DeniedFood++; break;
                default: state.DeniedRoute++; break;
            }

            if (party.Army == null && reason != "no_reachable_siege_route")
                ReignFrontierRaids.MarkSiegeDenied(party, target, reason);
        }

        private static void EnsureDenialScope(EconomySiegePreflightState state)
        {
            if (ReferenceEquals(_denialScope, state)) return;
            RecentDenials.Clear();
            PreparingParties.Clear();
            _denialScope = state;
            if (state?.Active.Count > 0)
            {
                var parties = MobileParty.All.ToLookup(candidate => candidate.StringId);
                foreach (var row in state.Active.ToArray())
                {
                    var party = parties[row.Value.Party].FirstOrDefault(candidate =>
                        ReignWarEconomyTransactions.GenerationKey(candidate) == row.Key);
                    if (OwnsPreparation(party, row.Value)) PreparingParties[row.Key] = party;
                    else state.Active.Remove(row.Key);
                }
            }
        }

        internal static double NativeDailyFood(MobileParty party)
        {
            var model = NativeCampaign.Current.Models.MobilePartyFoodConsumptionModel;
            return Math.Max(0, -model.CalculateDailyFoodConsumptionf(party,
                model.CalculateDailyBaseFoodConsumptionf(party)).ResultNumber);
        }

        private static double EstimateTravelDays(MobileParty party, Settlement target)
        {
            if (ReferenceEquals(party.CurrentSettlement, target)) return 0d;
            float distance = NativeCampaign.Current.Models.MapDistanceModel.GetDistance(party, target, false, party.NavigationCapability, out _);
            if (float.IsPositiveInfinity(distance) || distance == float.MaxValue) return double.PositiveInfinity;
            float speed = party.Speed;
            if (!(speed > 0)) speed = NativeCampaign.Current.EstimatedAverageLordPartySpeed;
            return speed > 0 && distance >= 0 && !float.IsNaN(distance) ? distance / (speed * 24d) : 2d;
        }

        internal static void Tick()
        {
            var state = State;
            EnsureDenialScope(state);
            if (state == null || NativeCampaign.Current?.GameStarted != true) return;
            if (!Enabled)
            {
                state.Active.Clear();
                RecentDenials.Clear();
                PreparingParties.Clear();
                return;
            }

            double now = CampaignTime.Now.ToDays;
            foreach (var id in RecentDenials.Where(row => now >= row.Value.RetryDay).Select(row => row.Key).ToArray())
                RecentDenials.Remove(id);

            foreach (var entry in state.Active.ToArray())
                if (!PreparingParties.TryGetValue(entry.Key, out var party) || !OwnsPreparation(party, entry.Value))
                    Remove(state, entry.Key);
        }

        private static bool OwnsPreparation(MobileParty party, EconomySiegePreparation quote)
        {
            if (party?.IsActive != true || party.MapFaction?.StringId != quote.Kingdom) return false;
            var planned = party.Army?.ArmyType == Army.ArmyTypes.Besieger ? party.Army.AiBehaviorObject as Settlement : null;
            var settlement = party.BesiegedSettlement
                ?? (party.DefaultBehavior == AiBehavior.BesiegeSettlement ? party.TargetSettlement : planned);
            // Native formation replaces the hostile focus with a friendly gathering point before marching.
            if (quote.Gathering && planned?.MapFaction == party.MapFaction
                && party.Army.IsWaitingForArmyMembers()
                && (party.DefaultBehavior == AiBehavior.GoToPoint || party.DefaultBehavior == AiBehavior.Hold))
                settlement = Settlement.Find(quote.Target);
            return settlement?.StringId == quote.Target && settlement.MapFaction?.StringId == quote.Defender
                && party.MapFaction.IsAtWarWith(settlement.MapFaction);
        }

        private static void Remove(EconomySiegePreflightState state, string key)
        {
            state.Active.Remove(key);
            PreparingParties.Remove(key);
        }

        internal static void Release(MobileParty party)
        {
            if (party != null && State is { } state)
                Remove(state, ReignWarEconomyTransactions.GenerationKey(party));
        }

        internal static void ReleaseForSiege(SiegeEvent siege)
        {
            if (siege?.BesiegedSettlement == null || State is not { } state) return;
            string target = siege.BesiegedSettlement.StringId;
            foreach (var row in state.Active.Where(row => row.Value.Target == target).ToArray())
                Remove(state, row.Key);
        }

        internal static void ReleaseForPeace(IFaction first, IFaction second, TaleWorlds.CampaignSystem.Actions.MakePeaceAction.MakePeaceDetail detail)
        {
            if (first == null || second == null || State is not { } state) return;
            foreach (var row in state.Active.Where(row => (row.Value.Kingdom == first.StringId && row.Value.Defender == second.StringId)
                || (row.Value.Kingdom == second.StringId && row.Value.Defender == first.StringId)).ToArray())
                Remove(state, row.Key);
        }

        internal static void RecordArmyPayment(string key, string kingdomId, int payment)
        {
            if (State is { } state && state.Active.TryGetValue(key, out var quote) && quote.Kingdom == kingdomId)
                quote.ArmyGold = Math.Max(0, quote.ArmyGold - payment);
        }

        internal static void RecordCampPayment(string target, string kingdomId, int payment)
        {
            if (State is not { } state) return;
            var quote = state.Active.FirstOrDefault(row => row.Value.Target == target && row.Value.Kingdom == kingdomId
                && PreparingParties.TryGetValue(row.Key, out var party) && party.BesiegedSettlement?.StringId == target
                && party.BesiegerCamp?.LeaderParty == party).Value;
            if (quote != null) quote.CampGold = Math.Max(0, quote.CampGold - payment);
        }

        internal static JObject Diagnostics(bool detailed)
        {
            var state = State;
            return new JObject
            {
                ["enabled"] = Enabled, ["bound"] = _bound, ["bindingError"] = _bindingError,
                ["activeCount"] = state?.Active.Count ?? 0, ["accepted"] = state?.Accepted ?? 0,
                ["deniedGold"] = state?.DeniedGold ?? 0, ["deniedFood"] = state?.DeniedFood ?? 0, ["deniedRoute"] = state?.DeniedRoute ?? 0,
                ["active"] = detailed && state != null ? JArray.FromObject(state.Active.Values.Take(32)) : new JArray()
            };
        }
    }
}
