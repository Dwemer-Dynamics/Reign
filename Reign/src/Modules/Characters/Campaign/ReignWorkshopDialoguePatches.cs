using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.WorldSimulation.Economy;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Workshops;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace Reign.Client.Characters.Campaign
{
    // Native eligibility compares two settlements for equality: null == null also
    // admits a recruited workshop owner on the map. Reject that branch before
    // ConversationManager evaluates its clickable condition.
    internal static class ReignWorkshopDialoguePatches
    {
        private const string PurchaseEligibility = "can_player_buy_workshop_clickable_condition";
        private const string UnlimitedOwnershipOption = "economyWorkshopUnlimitedOwnership";
        private const string PurchaseMultiplierOption = "economyWorkshopPurchaseMultiplier";
        private static readonly Type WorkshopBehaviorType = typeof(WorkshopsCampaignBehavior);
        private static readonly FieldInfo WorkshopDataField = AccessTools.Field(WorkshopBehaviorType, "_workshopData");
        private static readonly FieldInfo WarehouseDataField = AccessTools.Field(WorkshopBehaviorType, "_warehouseRosterPerSettlement");
        private static readonly FieldInfo WorkshopInDataField = WorkshopDataField?.FieldType.GetElementType() is Type element
            ? AccessTools.Field(element, "Workshop") : null;
        private static readonly MethodInfo AddWorkshopData = AccessTools.Method(WorkshopBehaviorType, "AddNewWorkshopData", new[] { typeof(Workshop) });
        private static readonly MethodInfo AddWarehouseData = AccessTools.Method(WorkshopBehaviorType, "AddNewWarehouseDataIfNeeded", new[] { typeof(Settlement) });
        private static Harmony _harmony;
        private static Harmony _economyHarmony;

        internal static void Apply()
        {
            if (_harmony != null) return;
            var harmony = new Harmony("com.bannerlordreign.workshop_dialogue_context");
            var owner = typeof(WorkshopsCharactersCampaignBehavior);
            var patches = typeof(ReignWorkshopDialoguePatches);
            foreach (string method in new[]
            {
                "workshop_notable_owner_begin_single_on_condition",
                "workshop_notable_owner_begin_multiple_on_condition"
            })
                harmony.Patch(AccessTools.Method(owner, method)
                    ?? throw new MissingMethodException(owner.FullName, method),
                    prefix: new HarmonyMethod(patches, nameof(BeforeOwnerEligibility)));
            harmony.Patch(AccessTools.Method(owner, "player_war_status_clickable_condition")
                ?? throw new MissingMethodException(owner.FullName, "player_war_status_clickable_condition"),
                prefix: new HarmonyMethod(patches, nameof(BeforeWarStatus)));
            var eligibility = AccessTools.Method(owner, PurchaseEligibility)
                ?? throw new MissingMethodException(owner.FullName, PurchaseEligibility);
            harmony.Patch(eligibility, prefix: new HarmonyMethod(patches, nameof(BeforePurchase)));
            _harmony = harmony;
            ApplyOwnershipPatches(owner);
        }

        private static void ApplyOwnershipPatches(Type dialogue)
        {
            var patches = typeof(ReignWorkshopDialoguePatches);
            var trade = AccessTools.Method(typeof(ChangeOwnerOfWorkshopAction), nameof(ChangeOwnerOfWorkshopAction.ApplyByPlayerBuying),
                new[] { typeof(Workshop) });
            if (trade == null)
            {
                ReignLog.Warn("Native workshop trade binding unavailable. Workshop purchase news is disabled.");
                return;
            }

            _harmony.Patch(trade, prefix: new HarmonyMethod(patches, nameof(BeforeWorkshopTrade)),
                postfix: new HarmonyMethod(patches, nameof(AfterWorkshopTrade)));

            var quote = AccessTools.Method(dialogue, "workshop_notable_owner_answer_single_workshop_cost_on_condition");
            var eligibility = AccessTools.Method(dialogue, PurchaseEligibility);
            var loaded = AccessTools.Method(WorkshopBehaviorType, "OnGameLoaded", new[] { typeof(CampaignGameStarter) });
            var refreshClanIncomes = AccessTools.Method(typeof(ClanIncomeVM), nameof(ClanIncomeVM.RefreshList));
            if (quote == null || eligibility == null || loaded == null || refreshClanIncomes == null
                || AddWorkshopData == null || AddWarehouseData == null
                || WorkshopInDataField?.FieldType != typeof(Workshop)
                || WarehouseDataField?.FieldType != typeof(KeyValuePair<Settlement, ItemRoster>[]))
            {
                ReignLog.Warn("Native workshop purchase or storage bindings changed. Workshop economy options are unavailable.");
                return;
            }

            var economy = new Harmony("com.bannerlordreign.workshop_economy");
            try
            {
                var quotePatch = new HarmonyMethod(patches, nameof(TranspilePurchaseQuote));
                economy.Patch(quote, transpiler: quotePatch);
                economy.Patch(eligibility, transpiler: quotePatch);
                economy.Patch(trade, prefix: new HarmonyMethod(patches, nameof(ValidateWorkshopTrade)), transpiler: quotePatch);
                economy.Patch(AddWorkshopData, prefix: new HarmonyMethod(patches, nameof(EnsureWorkshopSlot)));
                economy.Patch(AddWarehouseData, prefix: new HarmonyMethod(patches, nameof(EnsureWarehouseSlot)));
                economy.Patch(loaded, postfix: new HarmonyMethod(patches, nameof(RestoreMissingPlayerStorage)));
                economy.Patch(refreshClanIncomes, postfix: new HarmonyMethod(patches, nameof(RefreshWorkshopCount)));
                _economyHarmony = economy;
            }
            catch (Exception error)
            {
                economy.UnpatchAll(economy.Id);
                ReignLog.Exception("Native workshop economy binding", error);
            }
        }

        private static IEnumerable<CodeInstruction> TranspilePurchaseQuote(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = instructions.ToList();
            var nativeQuote = AccessTools.Method(typeof(WorkshopModel), nameof(WorkshopModel.GetCostForPlayer));
            var nativeLimit = AccessTools.Method(typeof(WorkshopModel), nameof(WorkshopModel.GetMaxWorkshopCountForClanTier));
            bool checksLimit = original.Name == PurchaseEligibility;
            if (code.Count(instruction => instruction.Calls(nativeQuote)) != 1
                || (checksLimit && code.Count(instruction => instruction.Calls(nativeLimit)) != 1))
                throw new InvalidOperationException("Native workshop purchase call sites changed in " + original.Name + ".");

            foreach (var instruction in code)
            {
                if (instruction.Calls(nativeQuote))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(ReignWorkshopDialoguePatches), nameof(PlayerPurchaseCost));
                }
                else if (checksLimit && instruction.Calls(nativeLimit))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(ReignWorkshopDialoguePatches), nameof(PlayerPurchaseLimit));
                }
            }

            return code;
        }

        private static int PlayerPurchaseCost(WorkshopModel model, Workshop workshop)
        {
            var price = model.GetCostForPlayer(workshop) * ReignWarEconomyPolicy.Options.Number(PurchaseMultiplierOption);
            return (int)Math.Min(int.MaxValue, Math.Round(Math.Max(0d, price), MidpointRounding.AwayFromZero));
        }

        private static int PlayerPurchaseLimit(WorkshopModel model, int tier)
            => ReignWarEconomyPolicy.Options.Enabled(UnlimitedOwnershipOption) ? int.MaxValue : model.GetMaxWorkshopCountForClanTier(tier);

        private static bool ValidateWorkshopTrade(Workshop __0)
        {
            var player = Hero.MainHero;
            var clan = Clan.PlayerClan;
            var model = TaleWorlds.CampaignSystem.Campaign.Current?.Models.WorkshopModel;
            return player != null && clan != null && model != null && __0?.Owner != null && __0.Owner != player
                && __0.WorkshopType != null && !__0.WorkshopType.IsHidden && __0.Settlement?.MapFaction != null
                && player.MapFaction != null && !player.MapFaction.IsAtWarWith(__0.Settlement.MapFaction)
                && player.OwnedWorkshops.Count < PlayerPurchaseLimit(model, clan.Tier)
                && player.Gold >= PlayerPurchaseCost(model, __0);
        }

        // Let the native insert methods create and save their own records. Resize only when they need a free slot.
        private static bool EnsureWorkshopSlot(WorkshopsCampaignBehavior __instance, Workshop __0)
        {
            if (__0 == null) return false;
            var rows = WorkshopDataField.GetValue(__instance) as Array;
            bool hasFreeSlot = false;
            if (rows != null)
            {
                foreach (var row in rows)
                {
                    if (row == null) hasFreeSlot = true;
                    else if (ReferenceEquals(WorkshopInDataField.GetValue(row), __0)) return false;
                }
            }
            if (!hasFreeSlot) GrowRecords(__instance, WorkshopDataField, rows);
            return true;
        }

        private static bool EnsureWarehouseSlot(WorkshopsCampaignBehavior __instance, Settlement __0)
        {
            if (__0 == null) return false;
            var rows = WarehouseDataField.GetValue(__instance) as KeyValuePair<Settlement, ItemRoster>[];
            bool hasFreeSlot = false;
            if (rows != null)
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    if (rows[i].Key == __0 && rows[i].Value != null) return false;
                    // A key without inventory would cause the native lookup to skip creation.
                    if (rows[i].Key == __0) rows[i] = default;
                    if (rows[i].Value == null) hasFreeSlot = true;
                }
            }
            if (!hasFreeSlot) GrowRecords(__instance, WarehouseDataField, rows);
            return true;
        }

        private static void GrowRecords(WorkshopsCampaignBehavior behavior, FieldInfo field, Array current)
        {
            int oldLength = current?.Length ?? 0;
            var expanded = Array.CreateInstance(field.FieldType.GetElementType(), oldLength + Math.Max(4, oldLength / 2));
            if (current != null) Array.Copy(current, expanded, oldLength);
            field.SetValue(behavior, expanded);
        }

        private static void RestoreMissingPlayerStorage(WorkshopsCampaignBehavior __instance)
        {
            if (Hero.MainHero == null) return;
            foreach (var workshop in Hero.MainHero.OwnedWorkshops)
            {
                if (workshop?.Settlement == null) continue;
                AddWarehouseData.Invoke(__instance, new object[] { workshop.Settlement });
                AddWorkshopData.Invoke(__instance, new object[] { workshop });
            }
        }

        private static void RefreshWorkshopCount(ClanIncomeVM __instance)
        {
            if (Hero.MainHero == null || !ReignWarEconomyPolicy.Options.Enabled(UnlimitedOwnershipOption)) return;
            var title = new TextObject("{=ReignWorkshopOwnershipCount}{WORKSHOPS} ({COUNT})");
            title.SetTextVariable("WORKSHOPS", GameTexts.FindText("str_clan_workshops"));
            title.SetTextVariable("COUNT", Hero.MainHero.OwnedWorkshops.Count);
            __instance.WorkshopText = title.ToString();
        }

        private static void BeforeWorkshopTrade(Workshop __0, out Hero __state) => __state = __0?.Owner;

        private static void AfterWorkshopTrade(Workshop __0, Hero __state)
        {
            try
            {
                if (__state != null && __state != Hero.MainHero && __0?.Owner == Hero.MainHero)
                    ReignServices.WorldHistory?.RecordWorkshopPurchase(__0, __state);
            }
            catch (Exception error) { ReignLog.Exception("Workshop purchase news", error); }
        }

        internal static void Unapply()
        {
            _economyHarmony?.UnpatchAll(_economyHarmony.Id);
            _economyHarmony = null;
            _harmony?.UnpatchAll(_harmony.Id);
            _harmony = null;
        }

        private static bool TryGetContext(out Settlement settlement, out IFaction playerFaction)
        {
            settlement = null;
            playerFaction = null;
            if (TaleWorlds.CampaignSystem.Campaign.Current == null || CharacterObject.PlayerCharacter == null)
                return false;
            settlement = Settlement.CurrentSettlement;
            playerFaction = Hero.MainHero?.MapFaction;
            return settlement?.Town != null && settlement.MapFaction != null && playerFaction != null;
        }

        private static bool BeforeOwnerEligibility(ref bool __result)
        {
            if (TryGetContext(out Settlement settlement, out IFaction _)
                && Hero.OneToOneConversationHero?.CurrentSettlement == settlement) return true;
            __result = false;
            return false;
        }

        private static bool BeforeWarStatus(ref bool __result, out TextObject explanation)
        {
            // Use one settlement snapshot, including when another mod overrides
            // its getter. Preserve the native war rule without a second lookup.
            bool available = TryGetContext(out Settlement settlement, out IFaction playerFaction);
            bool enemy = available && playerFaction.IsAtWarWith(settlement.MapFaction);
            __result = available && !enemy;
            explanation = __result ? null : new TextObject(enemy
                ? "{=QkiqdcKa}You cannot own a workshop in an enemy town."
                : "A workshop purchase requires a conversation in a town.");
            return false;
        }

        private static bool BeforePurchase(Workshop workshop, ref bool __result, out TextObject explanation)
        {
            explanation = null;
            if (TryGetContext(out Settlement _, out IFaction _) && workshop?.Owner != null
                && workshop.WorkshopType != null && Clan.PlayerClan != null) return true;
            __result = false;
            explanation = new TextObject("This workshop is unavailable for purchase in the current conversation.");
            return false;
        }
    }
}
