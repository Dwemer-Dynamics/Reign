using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Reign.Client.Platform.Integration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.CampaignSystem.ViewModelCollection.Inventory;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using BattleBannerHelper = MBHelpers.BannerHelper;
using CampaignBannerHelper = Helpers.BannerHelper;

namespace Reign.Client.WorldSimulation.Combat
{
    internal static class ReignDragonBannerPatches
    {
        private const string Owner = "com.bannerlordreign.reign.dragon_banner";
        private const string NavalOwner = Owner + ".naval-custom";
        private const string RbmCampaignOwner = Owner + ".rbm-campaign";
        private const string RbmCustomOwner = Owner + ".rbm-custom";
        private const string ComparisonTooltipOwner = Owner + ".inventory-tooltip";
        private const string ItemTooltipOwner = Owner + ".item-tooltip";
        private const string OrderOfBattleTooltipOwner = Owner + ".order-of-battle-tooltip";
        private static readonly MethodInfo BattleBonus =
            AccessTools.Method(typeof(BattleBannerHelper), nameof(BattleBannerHelper.AddBannerBonusForBanner));
        private static readonly MethodInfo CampaignBonus =
            AccessTools.Method(typeof(CampaignBannerHelper), nameof(CampaignBannerHelper.AddBannerBonusForBanner));

        // Audited tier-three reward items. Multiple cultures can offer the same effect.
        // Naval items only resolve when their item data is loaded in the current game.
        private static readonly string[] RewardBannerIds =
        {
            "standard_of_wrath_t3", "horse_bane_flag_t3", "pike_wall_banner_t3", "marksmans_flag_t3",
            "banner_of_sultans_eagle_t3", "tug_of_whistling_arrow_t3", "banner_of_the_knight_t3",
            "standard_of_discipline_t3", "steel_banner_t3", "testudo_standard_t3", "locked_shields_banner_t3",
            "banner_of_steel_shields_t3", "banner_of_dust_devils_t3", "striders_flag_t3",
            "tug_of_the_endless_steppe_t3", "nord_banner_a_t3", "nord_banner_b_t3"
        };

        private static readonly ConditionalWeakTable<BannerComponent, Dictionary<BannerEffect, BannerComponent>>
            SourcesByDragon = new ConditionalWeakTable<BannerComponent, Dictionary<BannerEffect, BannerComponent>>();
        private static bool _installed;

        internal static void Apply()
        {
            if (_installed)
                return;

            _installed = TryInstall(Owner, harmony =>
            {
                PatchConsumers(harmony, "SandBox.GameComponents.SandboxAgentApplyDamageModel", 8);
                PatchConsumers(harmony, "SandBox.GameComponents.SandboxAgentStatCalculateModel", 3);
                PatchConsumers(harmony, "SandBox.GameComponents.SandboxBattleMoraleModel", 3);
                PatchConsumers(harmony, "TaleWorlds.MountAndBlade.CustomAgentApplyDamageModel", 8);
                PatchConsumers(harmony, "TaleWorlds.MountAndBlade.CustomBattleAgentStatCalculateModel", 3);
                PatchConsumers(harmony, "TaleWorlds.MountAndBlade.CustomBattleMoraleModel", 3);
            });
            if (!_installed)
                return;

            PatchOptionalConsumers(NavalOwner, "NavalDLC", "NavalDLC.GameComponents.NavalDLCCustomAgentApplyDamageModel", 8);
            PatchOptionalConsumers(RbmCampaignOwner, "RBMCombat", "RBMCombat.HorseChanges+SandboxAgentStatCalculateModelUpdateHorseStatsPatch", 1);
            PatchOptionalConsumers(RbmCustomOwner, "RBMCombat", "RBMCombat.HorseChanges+CustomBattleAgentStatCalculateModelUpdateHorseStatsPatch", 1);

            var host = typeof(ReignDragonBannerPatches);
            TryInstall(ComparisonTooltipOwner, harmony =>
                harmony.Patch(AccessTools.Method(typeof(ItemMenuVM), "AddComparableStringProperty"),
                    prefix: new HarmonyMethod(host, nameof(FormatInventoryComparison))));
            TryInstall(ItemTooltipOwner, harmony =>
                harmony.Patch(AccessTools.Method(typeof(TooltipRefresherCollection), nameof(TooltipRefresherCollection.RefreshItemTooltip)),
                    postfix: new HarmonyMethod(host, nameof(FormatItemTooltip))));
            TryInstall(OrderOfBattleTooltipOwner, harmony =>
            {
                var orderOfBattle = Type.GetType("TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle.OrderOfBattleVM, TaleWorlds.MountAndBlade.ViewModelCollection", throwOnError: true);
                harmony.Patch(AccessTools.Method(orderOfBattle, "GetAgentTooltip"),
                    postfix: new HarmonyMethod(host, nameof(FormatOrderOfBattleTooltip)));
            });
        }

        internal static void Unapply()
        {
            UnpatchOwner(OrderOfBattleTooltipOwner);
            UnpatchOwner(ItemTooltipOwner);
            UnpatchOwner(ComparisonTooltipOwner);
            UnpatchOwner(RbmCustomOwner);
            UnpatchOwner(RbmCampaignOwner);
            UnpatchOwner(NavalOwner);
            UnpatchOwner(Owner);
            _installed = false;
        }

        private static bool TryInstall(string owner, Action<Harmony> install)
        {
            try
            {
                install(new Harmony(owner));
                return true;
            }
            catch (Exception ex)
            {
                ReignLog.Exception("Dragon Banner hook installation failed for " + owner, ex);
                UnpatchOwner(owner);
                return false;
            }
        }

        private static void UnpatchOwner(string owner)
        {
            try
            {
                new Harmony(owner).UnpatchAll(owner);
            }
            catch (Exception ex)
            {
                ReignLog.Exception("Dragon Banner hook cleanup failed for " + owner, ex);
            }
        }

        private static void PatchOptionalConsumers(string owner, string assemblyName, string typeName, int expectedCalls)
        {
            if (AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == assemblyName))
                TryInstall(owner, harmony => PatchConsumers(harmony, typeName, expectedCalls));
        }

        private static void PatchConsumers(Harmony harmony, string typeName, int expectedCalls)
        {
            var type = AccessTools.TypeByName(typeName);
            if (type == null)
                throw new MissingMemberException(typeName);

            var consumers = AccessTools.GetDeclaredMethods(type)
                .Where(method => method.GetMethodBody() != null)
                .Select(method => new
                {
                    Method = method,
                    Count = PatchProcessor.GetOriginalInstructions(method).Count(IsBannerBonus)
                })
                .Where(consumer => consumer.Count > 0)
                .ToArray();

            if (consumers.Sum(consumer => consumer.Count) != expectedCalls)
                throw new InvalidOperationException("Dragon Banner effect call count changed in " + typeName);

            var transpiler = new HarmonyMethod(typeof(ReignDragonBannerPatches), nameof(ReplaceBannerCalls));
            transpiler.priority = Priority.Last;
            foreach (var consumer in consumers)
                harmony.Patch(consumer.Method, transpiler: transpiler);
        }

        private static IEnumerable<CodeInstruction> ReplaceBannerCalls(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = instructions.ToList();
            int expectedCalls = PatchProcessor.GetOriginalInstructions(__originalMethod).Count(IsBannerBonus);
            var calls = code.Where(IsBannerBonus).ToArray();
            if (calls.Length != expectedCalls)
                throw new InvalidOperationException("Dragon Banner effect calls were changed by another patch in " + __originalMethod);

            var host = typeof(ReignDragonBannerPatches);
            var battle = AccessTools.Method(host, nameof(ApplyBattleBannerEffect));
            var campaign = AccessTools.Method(host, nameof(ApplyCampaignBannerEffect));
            // Replacing only the operand preserves labels and exception boundaries.
            foreach (var call in calls)
                call.operand = call.Calls(BattleBonus) ? battle : campaign;
            return code;
        }

        private static bool IsBannerBonus(CodeInstruction code) => code.Calls(BattleBonus) || code.Calls(CampaignBonus);

        private static bool IsDragon(BannerComponent component) => component?.Item?.StringId == "dragon_banner";

        private static Dictionary<BannerEffect, BannerComponent> GetSources(BannerComponent dragon) =>
            SourcesByDragon.GetValue(dragon, ReadSources);

        private static Dictionary<BannerEffect, BannerComponent> ReadSources(BannerComponent dragon)
        {
            var sources = new Dictionary<BannerEffect, BannerComponent>();
            AddSource(sources, dragon);
            var objects = Game.Current.ObjectManager;
            foreach (string id in RewardBannerIds)
                AddSource(sources, objects.GetObject<ItemObject>(id)?.BannerComponent);
            return sources;
        }

        private static void AddSource(Dictionary<BannerEffect, BannerComponent> sources, BannerComponent candidate)
        {
            if (candidate?.BannerEffect == null)
                return;

            var effect = candidate.BannerEffect;
            // Reductions are negative. Favor the strongest magnitude and keep the original on ties.
            if (!sources.TryGetValue(effect, out var current) ||
                Math.Abs(candidate.GetBannerEffectBonus()) > Math.Abs(current.GetBannerEffectBonus()))
                sources[effect] = candidate;
        }

        private static BannerComponent SelectSource(BannerEffect effect, BannerComponent activeBanner)
        {
            if (IsDragon(activeBanner) && effect != null && GetSources(activeBanner).TryGetValue(effect, out var source))
                return source;
            return activeBanner;
        }

        // Preserve each native accumulator and explanation label. One native call per original
        // call site means one contribution, including the effect shared with the Dragon original.
        private static void ApplyBattleBannerEffect(BannerEffect effect, BannerComponent activeBanner, ref FactoredNumber bonuses) =>
            BattleBannerHelper.AddBannerBonusForBanner(effect, SelectSource(effect, activeBanner), ref bonuses);

        private static void ApplyCampaignBannerEffect(BannerEffect effect, BannerComponent activeBanner, ref ExplainedNumber bonuses) =>
            CampaignBannerHelper.AddBannerBonusForBanner(effect, SelectSource(effect, activeBanner), ref bonuses);

        private static string FormatEffects(BannerComponent dragon)
        {
            var lines = GetSources(dragon).Values.Select(source =>
            {
                var effect = source.BannerEffect;
                var name = effect.StringId == "IncreasedMoraleShockByMeleeTroops"
                    ? new TextObject("{=ReignDragonMeleeMoraleShock}Increased Morale Shock by Infantry Melee Attacks")
                    : effect.Name;
                float value = source.GetBannerEffectBonus();
                string amount = value.ToString(effect.IncrementType == EffectIncrementType.AddFactor
                    ? "+0.##%;-0.##%;0%" : "+0.##;-0.##;0", CultureInfo.CurrentCulture);
                return $"{name} ({amount})";
            });
            return string.Join("\n", lines);
        }

        private static void FormatInventoryComparison(TextObject description, TextObject ____bannerEffectText,
            ref Func<EquipmentElement, string> valueAsStringFunc)
        {
            if (!ReferenceEquals(description, ____bannerEffectText))
                return;

            var nativeFormatter = valueAsStringFunc;
            valueAsStringFunc = equipment => IsDragon(equipment.Item?.BannerComponent)
                ? FormatEffects(equipment.Item.BannerComponent)
                : nativeFormatter(equipment);
        }

        private static void FormatItemTooltip(PropertyBasedTooltipVM propertyBasedTooltipVM, object[] args)
        {
            if (args == null || args.Length == 0 || !(args[0] is EquipmentElement equipment) || !IsDragon(equipment.Item?.BannerComponent))
                return;

            var rows = propertyBasedTooltipVM?.TooltipPropertyList;
            if (rows == null || rows.Count == 0 || rows[rows.Count - 1]?.DefinitionLabel != BannerEffectLabel())
                return;
            rows[rows.Count - 1].ValueLabel = FormatEffects(equipment.Item.BannerComponent);
        }

        private static void FormatOrderOfBattleTooltip(Agent agent, TextObject ____bannerEffectText, List<TooltipProperty> __result)
        {
            var dragon = agent?.FormationBanner?.BannerComponent;
            if (!IsDragon(dragon) || __result == null || __result.Count < 3)
                return;

            var row = __result[__result.Count - 1];
            if (row != null && ____bannerEffectText != null && row.DefinitionLabel == ____bannerEffectText.ToString())
                row.ValueLabel = FormatEffects(dragon);
        }

        private static string BannerEffectLabel() => new TextObject("{=DbXZjPdf}Banner Effect: ").ToString();
    }
}
