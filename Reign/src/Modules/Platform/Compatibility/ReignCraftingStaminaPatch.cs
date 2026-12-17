using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Reign.Client.Platform.Integration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;

namespace Reign.Client.Platform.Compatibility
{
    internal static class ReignCraftingStaminaPatch
    {
        private const string Owner = "com.bannerlordreign.crafting-stamina";
        private static bool _installed;

        internal static void Apply()
        {
            if (_installed)
                return;

            var harmony = new Harmony(Owner);
            try
            {
                var tick = AccessTools.DeclaredMethod(typeof(CraftingCampaignBehavior), "HourlyTick", Type.EmptyTypes)
                    ?? throw new MissingMethodException(typeof(CraftingCampaignBehavior).FullName, "HourlyTick");
                harmony.Patch(tick, transpiler: new HarmonyMethod(typeof(ReignCraftingStaminaPatch), nameof(ExtendRecoveryEligibility)));
                _installed = true;
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(Owner);
                ReignLog.Warn("Could not extend native smithing stamina recovery: " + ex);
            }
        }

        internal static void Unapply()
        {
            if (!_installed)
                return;

            new Harmony(Owner).UnpatchAll(Owner);
            _installed = false;
        }

        private static IEnumerable<CodeInstruction> ExtendRecoveryEligibility(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var settlementGetter = AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.CurrentSettlement));
            int index = code.FindIndex(instruction => instruction.Calls(settlementGetter));
            if (index < 0 || index + 1 >= code.Count
                || code.FindLastIndex(instruction => instruction.Calls(settlementGetter)) != index
                || (code[index + 1].opcode != OpCodes.Brfalse_S && code[index + 1].opcode != OpCodes.Brfalse))
            {
                ReignLog.Warn("Smithing stamina recovery kept the native settlement rule because its hourly check changed.");
                return code;
            }

            // Replace the settlement reference with a boolean for the same branch.
            // The native tick still owns the records, rate, perk and cap.
            code[index].opcode = OpCodes.Call;
            code[index].operand = AccessTools.DeclaredMethod(typeof(ReignCraftingStaminaPatch), nameof(CanRecover));
            return code;
        }

        private static bool CanRecover(Hero hero)
        {
            if (hero.CurrentSettlement != null)
                return true;

            var mainParty = MobileParty.MainParty;
            return mainParty != null && !hero.IsPrisoner && hero.PartyBelongedTo == mainParty
                && mainParty.MemberRoster.GetTroopCount(hero.CharacterObject) > 0;
        }
    }
}
