using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Core;
using TaleWorlds.Core.ImageIdentifiers;
using TaleWorlds.Localization;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.WorldSimulation.PartyAgency
{
    internal static class ReignTemporaryPartyGuestPatches
    {
        private const string HarmonyId = "com.bannerlordreign.reign.temporary-party-guests";
        private const int RequiredHookCount = 22;
        private static readonly HashSet<string> PatchedHooks = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<MethodBase> HookTargets = new List<MethodBase>();
        private static Harmony _harmony;
        private static string _lastPatchError = string.Empty;
        private static MethodInfo _roleSuitability;
        private static MethodInfo _roleProperties;

        internal static void Apply()
        {
            if (_harmony != null) return;
            try
            {
                PatchedHooks.Clear();
                HookTargets.Clear();
                _lastPatchError = string.Empty;
                _harmony = new Harmony(HarmonyId);
                Patch(typeof(DisbandPartyAction), nameof(DisbandPartyAction.StartDisband),
                    nameof(ProtectedPartyPrefix), new[] { typeof(MobileParty) });
                Patch(typeof(DestroyPartyAction), nameof(DestroyPartyAction.Apply),
                    nameof(DestroyPartyPrefix), new[] { typeof(PartyBase), typeof(MobileParty) });
                Patch(typeof(DestroyPartyAction), nameof(DestroyPartyAction.ApplyForDisbanding),
                    nameof(DestroyDisbandingPartyPrefix), null);
                Patch(typeof(EncounterManager), nameof(EncounterManager.StartPartyEncounter),
                    nameof(StartPartyEncounterPrefix), new[] { typeof(PartyBase), typeof(PartyBase) });
                Patch(typeof(MapEvent), nameof(MapEvent.CanPartyJoinBattle),
                    nameof(CanPartyJoinBattlePrefix),
                    new[] { typeof(PartyBase), typeof(BattleSideEnum) });
                Patch(typeof(MapEventSide), "AddNearbyPartyToPlayerMapEvent",
                    nameof(AddNearbyPartyToPlayerMapEventPrefix),
                    new[] { typeof(MobileParty) });
                Patch(typeof(FoodConsumptionBehavior), "DailyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(DesertionCampaignBehavior), "DailyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(PartyUpgraderCampaignBehavior), "DailyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(RecruitPrisonersCampaignBehavior), "DailyTickAIMobileParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(FindingItemOnMapBehavior), "DailyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(CampaignBattleRecoveryBehavior), "DailyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(MobilePartyTrainingBehavior), "HourlyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(MobilePartyTrainingBehavior), "OnDailyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(PartiesBuyFoodCampaignBehavior), "HourlyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(DiscardItemsCampaignBehavior), "OnHourlyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(PrisonerReleaseCampaignBehavior), "HourlyPartyTick", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(RecruitmentCampaignBehavior), "HourlyTickParty", nameof(ProtectedPartyPrefix), null);
                Patch(typeof(DefaultClanFinanceModel), "AddExpenseFromLeaderParty", nameof(LeaderPartyExpensePrefix), null);
                Patch(typeof(DefaultClanFinanceModel), "AddPartyExpense", nameof(ProtectedPartyExpensePrefix), null);
                Patch(typeof(DefaultClanPoliticsModel), nameof(DefaultClanPoliticsModel.CanHeroBeGovernor),
                    nameof(GovernorEligibilityPrefix), new[] { typeof(Hero) });
                Patch(typeof(ChangeGovernorAction), nameof(ChangeGovernorAction.Apply),
                    nameof(GovernorAppointmentPrefix), new[] { typeof(Town), typeof(Hero) });
                InstallGuestRoleHooks();
                ReignLog.Info("Temporary noble guest camp protections loaded hooks=" + PatchedHooks.Count + ".");
            }
            catch (Exception ex)
            {
                _lastPatchError = ex.ToString();
                ReignLog.Warn("Temporary noble guest patch setup failed: " + ex);
                _harmony?.UnpatchAll(HarmonyId);
                _harmony = null;
            }
        }

        private static void InstallGuestRoleHooks()
        {
            var harmony = new Harmony(HarmonyId + ".roles");
            try
            {
                var type = typeof(ClanPartiesVM);
                _roleSuitability = AccessTools.Method(type, "IsHeroAssignableForRole",
                    new[] { typeof(Hero), typeof(PartyRole), typeof(MobileParty), typeof(TextObject).MakeByRefType() });
                _roleProperties = AccessTools.Method(type, "GetChangeRoleCandidateProperties", new[] { typeof(Hero), typeof(PartyRole) });
                var candidates = AccessTools.Method(type, "GetChangeRoleCandidates", Type.EmptyTypes);
                var assign = AccessTools.Method(type, "AssignHeroToRole", new[] { typeof(Hero), typeof(PartyRole) });
                if (_roleSuitability == null || _roleProperties == null || candidates == null || assign == null)
                    throw new MissingMethodException("Native clan party role picker");
                harmony.Patch(candidates, postfix: new HarmonyMethod(typeof(ReignTemporaryPartyGuestPatches), nameof(AddGuestRoleCandidates)));
                harmony.Patch(assign, prefix: new HarmonyMethod(typeof(ReignTemporaryPartyGuestPatches), nameof(VerifyGuestRoleSelection)));
            }
            catch (Exception error)
            {
                harmony.UnpatchAll(harmony.Id);
                _roleSuitability = _roleProperties = null;
                ReignLog.Exception("Temporary guest party role binding", error);
                return;
            }

            try
            {
                var refresh = AccessTools.Method(typeof(ClanRoleItemVM), nameof(ClanRoleItemVM.Refresh), Type.EmptyTypes);
                if (refresh == null || AccessTools.Field(typeof(ClanRoleItemVM), "_party")?.FieldType != typeof(MobileParty))
                    throw new MissingMethodException("Native clan party role summary");
                harmony.Patch(refresh, postfix: new HarmonyMethod(typeof(ReignTemporaryPartyGuestPatches), nameof(ShowGuestRoleOwner)));
            }
            catch (Exception error)
            {
                ReignLog.Exception("Temporary guest party role summary", error);
            }
        }

        private static void AddGuestRoleCandidates(ClanPartiesVM __instance, PartyRole ____currentSelectedRole,
            ref IEnumerable<ClanCardSelectionItemInfo> __result)
        {
            var party = __instance.CurrentSelectedParty?.Party?.MobileParty;
            if (party == null || party != MobileParty.MainParty
                || !ReignTemporaryPartyGuestCampaignBehavior.GuestPartyRoles.Contains(____currentSelectedRole)) return;
            var service = ReignServices.TemporaryPartyGuest;
            if (service == null) return;
            var heroes = service.TemporaryGuestRoleCandidates().Distinct().ToArray();
            if (heroes.Length == 0) return;
            var candidates = __result.ToList();
            foreach (Hero hero in heroes.Where(hero => !candidates.Any(candidate => ReferenceEquals(candidate.Identifier, hero))))
            {
                object[] check = { hero, ____currentSelectedRole, party, null };
                bool allowed = (bool)_roleSuitability.Invoke(__instance, check);
                var properties = (IEnumerable<ClanCardSelectionItemPropertyInfo>)_roleProperties.Invoke(__instance,
                    new object[] { hero, ____currentSelectedRole });
                var skill = TaleWorlds.CampaignSystem.Campaign.Current.Models.ClanMemberPartyRoleModel
                    .GetRelevantSkillForPartyRole(____currentSelectedRole);
                candidates.Add(new ClanCardSelectionItemInfo(hero, hero.Name,
                    new CharacterImageIdentifier(CharacterCode.CreateFrom(hero.CharacterObject)),
                    (CardSelectionItemSpriteType)0, skill?.ToString() ?? string.Empty,
                    skill == null ? string.Empty : hero.GetSkillValue(skill).ToString(), properties,
                    !allowed, (TextObject)check[3], null, party.GetRoleHolder(____currentSelectedRole) == hero));
            }
            __result = candidates;
        }

        private static void ShowGuestRoleOwner(ClanRoleItemVM __instance, MobileParty ____party)
        {
            if (__instance.EffectiveOwner != null || ____party == null || ____party != MobileParty.MainParty
                || !ReignTemporaryPartyGuestCampaignBehavior.GuestPartyRoles.Contains(__instance.Role)) return;

            // Native role rows find their owner in a clan-only roster. Project an eligible
            // assigned guest for this row without adding them to other clan actions.
            var guest = ____party.GetRoleHolder(__instance.Role);
            if (ReignServices.TemporaryPartyGuest?.IsTemporaryGuestRoleCandidate(guest) != true) return;

            __instance.EffectiveOwner = new ClanPartyMemberItemVM(guest, ____party);
            __instance.RefreshValues();
        }

        private static bool VerifyGuestRoleSelection(ClanPartiesVM __instance, Hero __0, PartyRole __1)
        {
            var service = ReignServices.TemporaryPartyGuest;
            if (service?.RequiresGuestRoleAdmission(__0) != true) return true;
            return __instance.CurrentSelectedParty?.Party?.MobileParty == MobileParty.MainParty
                && service.IsTemporaryGuestRoleCandidate(__0)
                && ReignTemporaryPartyGuestCampaignBehavior.GuestPartyRoles.Contains(__1)
                && (bool)_roleSuitability.Invoke(__instance, new object[] { __0, __1, MobileParty.MainParty, null });
        }

        internal static JObject BuildDiagnostics()
        {
            return new JObject
            {
                ["active"] = _harmony != null,
                ["ready"] = VerifyReady(),
                ["requiredHookCount"] = RequiredHookCount,
                ["patchedHookCount"] = PatchedHooks.Count,
                ["patchedHooks"] = new JArray(PatchedHooks.OrderBy(x => x)),
                ["lastPatchError"] = _lastPatchError ?? string.Empty,
                ["guestRolesAvailable"] = _roleSuitability != null
            };
        }

        internal static JObject BuildProtectedCampSafetyEvidence(MobileParty party, Clan guestClan)
        {
            string[] requiredHooks =
            {
                nameof(DefaultClanFinanceModel) + ".AddExpenseFromLeaderParty",
                nameof(DefaultClanFinanceModel) + ".AddPartyExpense",
                nameof(EncounterManager) + ".StartPartyEncounter",
                nameof(MapEvent) + ".CanPartyJoinBattle",
                nameof(MapEventSide) + ".AddNearbyPartyToPlayerMapEvent"
            };
            bool hooksInstalled = requiredHooks.All(PatchedHooks.Contains);
            bool protectedCamp = IsProtected(party);
            bool partyExpenseSuppressed = ShouldSuppressProtectedPartyExpense(party);
            bool leaderExpenseSuppressed = ShouldSuppressLeaderPartyExpense(guestClan);
            bool encounterBlockedAsAttacker = ShouldBlockEncounter(
                party?.Party, MobileParty.MainParty?.Party);
            bool encounterBlockedAsDefender = ShouldBlockEncounter(
                MobileParty.MainParty?.Party, party?.Party);
            bool battleJoinBlocked = ShouldBlockBattleJoin(party?.Party);
            bool nearbyReinforcementBlocked = ShouldBlockNearbyReinforcement(party);
            bool ok = _harmony != null && hooksInstalled && protectedCamp
                && partyExpenseSuppressed && leaderExpenseSuppressed
                && encounterBlockedAsAttacker && encounterBlockedAsDefender
                && battleJoinBlocked && nearbyReinforcementBlocked;
            return new JObject
            {
                ["ok"] = ok,
                ["harmonyActive"] = _harmony != null,
                ["requiredHooksInstalled"] = hooksInstalled,
                ["requiredHooks"] = new JArray(requiredHooks),
                ["protectedCampPredicate"] = protectedCamp,
                ["protectedPartyExpenseSuppressed"] = partyExpenseSuppressed,
                ["guestClanLeaderExpenseSuppressed"] = leaderExpenseSuppressed,
                ["encounterBlockedAsAttacker"] = encounterBlockedAsAttacker,
                ["encounterBlockedAsDefender"] = encounterBlockedAsDefender,
                ["battleJoinBlocked"] = battleJoinBlocked,
                ["nearbyReinforcementBlocked"] = nearbyReinforcementBlocked
            };
        }

        private static void Patch(Type targetType, string targetName, string patchName, Type[] parameterTypes)
        {
            var target = parameterTypes == null
                ? AccessTools.Method(targetType, targetName)
                : AccessTools.Method(targetType, targetName, parameterTypes);
            if (target == null) throw new MissingMethodException(targetType.FullName, targetName);
            _harmony.Patch(target, prefix: new HarmonyMethod(typeof(ReignTemporaryPartyGuestPatches), patchName));
            PatchedHooks.Add(targetType.Name + "." + targetName);
            HookTargets.Add(target);
        }

        internal static bool VerifyReady() => _harmony != null && PatchedHooks.Count == RequiredHookCount
            && HookTargets.Count == RequiredHookCount
            && HookTargets.All(t => Harmony.GetPatchInfo(t)?.Prefixes.Any(p => p.owner == HarmonyId) == true);

        private static bool GovernorEligibilityPrefix(Hero __0, ref bool __result)
        {
            if (ReignServices.TemporaryPartyGuest?.ReservesGuestService(__0) != true) return true;
            __result = false;
            return false;
        }

        private static bool GovernorAppointmentPrefix(Hero __1)
            => ReignServices.TemporaryPartyGuest?.ReservesGuestService(__1) != true;

        private static bool ProtectedPartyPrefix(MobileParty __0)
        {
            return !IsProtected(__0);
        }

        private static bool DestroyPartyPrefix(MobileParty destroyedParty)
        {
            return CanDestroyParty(destroyedParty);
        }

        private static bool DestroyDisbandingPartyPrefix(MobileParty disbandedParty)
        {
            return CanDestroyParty(disbandedParty);
        }

        private static bool CanDestroyParty(MobileParty party)
        {
            // Releasing the last hero can destroy the party inside the native daily disband routine.
            // Its outer removal then sees an inactive party whose clan link has already been cleared.
            if (party?.IsLordParty == true && party.IsDisbanding && !party.IsActive && party.ActualClan == null)
            {
                ReignLog.Info("Ignored duplicate removal of disbanded lord party " + party.StringId + ".");
                return false;
            }
            return !IsProtected(party);
        }

        private static bool StartPartyEncounterPrefix(PartyBase attackerParty, PartyBase defenderParty)
        {
            if (ShouldBlockEncounter(attackerParty, defenderParty)) return false;
            return ReignServices.PlayerApproach?.ConsumeFriendlyEncounter(attackerParty, defenderParty) != true;
        }

        private static bool CanPartyJoinBattlePrefix(PartyBase __0, ref bool __result)
        {
            if (!ShouldBlockBattleJoin(__0)) return true;
            __result = false;
            return false;
        }

        private static bool AddNearbyPartyToPlayerMapEventPrefix(MobileParty __0)
        {
            return !ShouldBlockNearbyReinforcement(__0);
        }

        private static bool LeaderPartyExpensePrefix(Clan clan, ref int __result)
        {
            if (!ShouldSuppressLeaderPartyExpense(clan))
                return true;
            __result = 0;
            return false;
        }

        private static bool ProtectedPartyExpensePrefix(MobileParty party, ref int __result)
        {
            if (!ShouldSuppressProtectedPartyExpense(party)) return true;
            __result = 0;
            return false;
        }

        private static bool ShouldBlockEncounter(PartyBase attackerParty, PartyBase defenderParty)
        {
            return IsProtected(attackerParty?.MobileParty)
                || IsProtected(defenderParty?.MobileParty);
        }

        private static bool ShouldBlockBattleJoin(PartyBase party)
        {
            return IsProtected(party?.MobileParty);
        }

        private static bool ShouldBlockNearbyReinforcement(MobileParty party)
        {
            return IsProtected(party);
        }

        private static bool ShouldSuppressLeaderPartyExpense(Clan clan)
        {
            return ReignServices.TemporaryPartyGuest
                ?.IsGuestClanLeaderInMainParty(clan) == true
                || ReignServices.NpcLives?.IsSummonedClanLeader(clan) == true;
        }

        private static bool ShouldSuppressProtectedPartyExpense(MobileParty party)
        {
            return IsProtected(party);
        }

        private static bool IsProtected(MobileParty party)
        {
            return ReignServices.TemporaryPartyGuest?.IsProtectedCamp(party) == true;
        }
    }
}
