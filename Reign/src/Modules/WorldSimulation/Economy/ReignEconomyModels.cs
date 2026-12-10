using System;
using System.Reflection;
using Reign.Client.Campaign;
using Reign.Client.Government;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Reign.Client.Government.Campaign;
using Reign.Client.KingdomEvents.Campaign;
using Reign.Client.WorldSimulation.Rulers;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.WorldSimulation.Economy
{
    internal sealed class ReignVillageProductionCalculatorModel : DefaultVillageProductionCalculatorModel
    {
        [ThreadStatic] private static int _potentialDepth;
        internal static bool IsPotential => _potentialDepth > 0;
        internal static float PotentialProduction(Village village, ItemObject item)
        {
            _potentialDepth++;
            try { return ReignRaidFoodDisruption.ObserveQuote(() => ObserveWithoutRandomAdvance(() => TaleWorlds.CampaignSystem.Campaign.Current.Models.VillageProductionCalculatorModel.CalculateDailyProductionAmount(village, item).ResultNumber)); }
            finally { _potentialDepth--; }
        }
        internal static float ActualProduction(Village village, ItemObject item)
        {
            int previous=_potentialDepth;_potentialDepth=0;
            try {return ReignRaidFoodDisruption.ObserveQuote(()=>ObserveWithoutRandomAdvance(()=>
                TaleWorlds.CampaignSystem.Campaign.Current.Models.VillageProductionCalculatorModel.CalculateDailyProductionAmount(village,item).ResultNumber));}
            finally {_potentialDepth=previous;}
        }
        internal static double TotalProduction(Village village, bool potential, bool foodOnly = false)
        {
            if (village?.VillageType?.Productions == null) return 0;
            double total = 0;
            foreach (var recipe in village.VillageType.Productions)
                if (recipe.Item1 != null && (!foodOnly || recipe.Item1.IsFood))
                    total += Math.Max(0, potential ? PotentialProduction(village, recipe.Item1) : ActualProduction(village, recipe.Item1));
            return total;
        }
        private static readonly PropertyInfo NativeRandom = typeof(MBRandom).GetProperty("Random", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo[] NativeRandomState = Array.ConvertAll(new[] { "_x", "_y", "_z", "_w" },
            name => typeof(MBFastRandom).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic));
        internal static string RandomFingerprint()
        {
            var random=NativeRandom?.GetValue(null,null) as MBFastRandom??throw new InvalidOperationException("Native RNG unavailable.");
            return string.Join(":",Array.ConvertAll(NativeRandomState,field=>field?.GetValue(random)?.ToString()??throw new InvalidOperationException("Native RNG field changed.")));
        }
        // Native Shepherd production draws from the campaign RNG. Model quotations must only peek.
        // Calls and restoration are synchronous on the campaign thread, including nested quotations.
        internal static float ObserveWithoutRandomAdvance(Func<float> observe)
        {
            var random = NativeRandom?.GetValue(null, null) as MBFastRandom
                ?? throw new InvalidOperationException("Native production observation RNG unavailable.");
            if (Array.Exists(NativeRandomState, field => field == null || field.FieldType != typeof(uint)))
                throw new InvalidOperationException("Native production observation RNG state changed.");
            var before = Array.ConvertAll(NativeRandomState, field => field.GetValue(random));
            try { return observe(); }
            finally { for (int i = 0; i < NativeRandomState.Length; i++) NativeRandomState[i].SetValue(random, before[i]); }
        }
        internal static float CommodityBaseline(Village village) => (float)ReignWarEconomyPolicy.HealthyFood(village.Hearth) / 12f;

        public override float CalculateDailyFoodProductionAmount(Village village)
        {
            if (village == null || village.VillageState != Village.VillageStates.Normal) return 0f;
            // The supplementary native channel has only a hearth baseline and multiplicative issue effects.
            float native = base.CalculateDailyFoodProductionAmount(village);
            float recovery = IsPotential ? 1f : ReignServices.Economy?.GetFoodRecoveryModifier(village) ?? 1f;
            return Math.Max(0, native / (village.GetHearthLevel() + 1) * (float)ReignWarEconomyPolicy.HealthyFood(village.Hearth) / 6f * recovery
                * (1f + ReignNpcFoodSabotage.Factor(village)));
        }
        public override ExplainedNumber CalculateDailyProductionAmount(Village village, ItemObject item)
        {
            if (village == null || (!IsPotential && village.VillageState != Village.VillageStates.Normal))
                return new ExplainedNumber(0f);
            ExplainedNumber result = base.CalculateDailyProductionAmount(village, item);
#if !REIGN_EXCLUDE_COURT
            float factor = ReignServices.CourtWorld?.GetDocketVillageProductionFactor(village) ?? 0f;
            if (factor != 0f)
                result.AddFactor(factor, new TextObject("{=!}Royal petition production support"));
#endif
            if (item?.IsFood == true)
            {
                if (!ReignRaidFoodDisruption.OuterFoodOwnsRecovery) ReignRaidFoodDisruption.ApplyProduction(village, ref result);
                return result;
            }
            float recovery = IsPotential ? 1f : ReignServices.Economy?.GetRecoveryModifier(village) ?? 1f;
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result,
                -Math.Max(0, result.ResultNumber) * (1 - recovery), new TextObject("{=!}Agricultural recovery"));
            result.LimitMin(0);
            return result;
        }
    }

    internal sealed class ReignSettlementFoodModel : DefaultSettlementFoodModel
    {
        // Native consumption still applies siege, governor and building modifiers to this baseline.
        public override int NumberOfMenOnGarrisonToEatOneFood => ReignEconomyPatches.QuarteringCounterfactual ? 20 : ReignWarEconomyPolicy.GarrisonMenPerFood;
        public override ExplainedNumber CalculateTownFoodStocksChange(
            Town town,
            bool includeMarketStocks = true,
            bool includeDescriptions = false)
        {
            ExplainedNumber result = base.CalculateTownFoodStocksChange(town, includeMarketStocks, includeDescriptions);
            ReignEconomyCampaignBehavior behavior = ReignServices.Economy;
            if (town?.Settlement == null || town.IsUnderSiege)
            {
                return result;
            }

            float eventFactor = ReignServices.KingdomEvents
                ?.GetFoodProductionFactor(town) ?? 0f;
#if !REIGN_EXCLUDE_COURT
            float spyFactor = ReignServices.CourtWorld?.GetSpymasterFoodFactor(town) ?? 0f;
#else
            float spyFactor = 0f;
#endif
            float existingFactor = eventFactor + spyFactor;
            float effectiveVillageContribution = 0f;
            float sabotageDelta = 0f;
            foreach (Village village in town.Settlement.BoundVillages)
            {
                if (village.VillageState != Village.VillageStates.Normal)
                {
                    continue;
                }

                float modifier = behavior?.GetFoodRecoveryModifier(village) ?? 1f;
                float nativeContribution = (village.GetHearthLevel() + 1) * 6f;
                float actual = (float)ReignWarEconomyPolicy.HealthyFood(village.Hearth) * modifier;
                result.Add(actual - nativeContribution,
                    new TextObject("{=!}{VILLAGE}: households and agricultural recovery").SetTextVariable("VILLAGE", village.Name));
                effectiveVillageContribution += actual;
                float sabotage = ReignNpcFoodSabotage.Factor(village);
                if (sabotage != 0f)
                    sabotageDelta += ReignNpcFoodSabotagePolicy.BoundFoodDelta(actual, existingFactor, sabotage);
            }
            // Clamp the affected production, never the final production-minus-consumption total.
            float combined = Math.Max(-1f, existingFactor);
            if (combined != 0)
                result.Add(effectiveVillageContribution * combined, new TextObject("{=!}Harvest conditions and food disruption"));
            if (sabotageDelta != 0f)
                result.Add(sabotageDelta, new TextObject("{=!}Covert supply disruption"));

            return result;
        }
    }

    internal sealed class ReignSettlementSecurityModel : DefaultSettlementSecurityModel
    {
        public override ExplainedNumber CalculateSecurityChange(Town town, bool includeDescriptions = false)
        {
            ExplainedNumber result = base.CalculateSecurityChange(town, includeDescriptions);
            float accordSecurity = (float)(ReignServices.ClanAccords?.GetBonuses(town?.Settlement?.OwnerClan).Security ?? 0d);
            ReignEconomyCampaignBehavior behavior = ReignServices.Economy;
            if (town?.Settlement == null)
            {
                return result;
            }

            if (behavior != null)
            {
                bool nativeLootedPenaltyApplied = false;
                foreach (Village village in town.Settlement.BoundVillages)
                {
                    if (village.VillageState == Village.VillageStates.Looted)
                    {
                        nativeLootedPenaltyApplied = true;
                        break;
                    }
                }

                // Remove Bannerlord's one-time non-stacking -2 so every village can
                // contribute its own persistent, recovery-scaled penalty below.
                if (nativeLootedPenaltyApplied)
                {
                    result.Add(2f, new TextObject("{=!}Reign stacked village security"));
                }

                foreach (Village village in town.Settlement.BoundVillages)
                {
                    float modifier = behavior.GetRecoveryModifier(village);
                    if (modifier >= 1f)
                    {
                        continue;
                    }

                    TextObject explanation = new TextObject("{=!}{VILLAGE} devastation");
                    explanation.SetTextVariable("VILLAGE", village.Name);
                    result.Add(-2f * (1f - modifier), explanation);
                }
            }

            float eventDelta = ReignServices.KingdomEvents
                ?.GetSecurityDelta(town) ?? 0f;
            if (eventDelta != 0f)
                result.Add(eventDelta, new TextObject(eventDelta < 0f
                    ? "{=!}Kingdom-wide crime wave"
                    : "{=!}Kingdom-wide law and order"));

#if !REIGN_EXCLUDE_COURT
            float spyDelta = ReignServices.CourtWorld?.GetSpymasterSecurityDelta(town) ?? 0f;
            if (spyDelta != 0f)
                result.Add(spyDelta, new TextObject("{=!}Covert security disruption"));
#endif
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result, accordSecurity,
                new TextObject("{=!}Clan Accords: mutual watch"));
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result,
                (float)(ReignServices.Ruler?.Modifiers(town).Security ?? 0),
                new TextObject("{=!}Ruler judgment consequences"));
            return result;
        }
    }

    internal sealed class ReignSettlementLoyaltyModel : DefaultSettlementLoyaltyModel
    {
        // Bannerlord 1.5.7 removed governor-culture loyalty effects. Inherit its
        // security curve and rebellion thresholds; Reign consequences remain additive.
        public override ExplainedNumber CalculateLoyaltyChange(Town town, bool includeDescriptions = false)
        {
            ExplainedNumber result = base.CalculateLoyaltyChange(town, includeDescriptions);
            float modifier = ReignServices.Economy?.GetReliefLoyaltyModifier(town) ?? 0f;
            if (modifier > 0f)
            {
                result.Add(modifier, new TextObject("{=!}Emergency provisions received"));
            }
            else if (modifier < 0f)
            {
                result.Add(modifier, new TextObject("{=!}Unmet emergency provisions"));
            }
            float eventDelta = ReignServices.KingdomEvents
                ?.GetLoyaltyDelta(town) ?? 0f;
            if (eventDelta != 0f)
                result.Add(eventDelta, new TextObject(eventDelta < 0f
                    ? "{=!}Kingdom-wide political unrest"
                    : "{=!}Kingdom-wide national unity"));
            float governmentDelta = ReignServices.Government?.GetLoyaltyDelta(town) ?? 0f;
            if (governmentDelta != 0f)
                result.Add(governmentDelta, new TextObject("{=!}Representative government authority"));
#if !REIGN_EXCLUDE_COURT
            float spyDelta = ReignServices.CourtWorld?.GetSpymasterLoyaltyDelta(town) ?? 0f;
            if (spyDelta != 0f)
                result.Add(spyDelta, new TextObject("{=!}Covert agitation"));
#endif
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result,
                (float)(ReignServices.Ruler?.Modifiers(town).Loyalty ?? 0),
                new TextObject("{=!}Ruler judgment consequences"));
            return result;
        }
    }

    internal sealed class ReignSettlementProsperityModel : DefaultSettlementProsperityModel
    {
        public override ExplainedNumber CalculateProsperityChange(
            Town fortification,
            bool includeDescriptions = false)
        {
            ExplainedNumber result = base.CalculateProsperityChange(
                fortification, includeDescriptions);
            float accordProsperity = fortification?.Settlement?.IsTown == true
                ? (float)(ReignServices.ClanAccords?.GetBonuses(fortification.Settlement.OwnerClan).Prosperity ?? 0d) : 0f;
            float eventDelta = ReignServices.KingdomEvents
                ?.GetProsperityDelta(fortification) ?? 0f;
            if (eventDelta != 0f)
                result.Add(eventDelta, new TextObject(eventDelta < 0f
                    ? "{=!}Kingdom-wide trade collapse"
                    : "{=!}Kingdom-wide trade boom"));
            float governmentDelta = ReignServices.Government?.GetProsperityDelta(fortification) ?? 0f;
            if (governmentDelta != 0f)
                result.Add(governmentDelta, new TextObject("{=!}Representative government authority"));
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result, accordProsperity,
                new TextObject("{=!}Clan Accords: artisan exchange"));
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result,
                (float)(ReignServices.Ruler?.Modifiers(fortification).Prosperity ?? 0),
                new TextObject("{=!}Ruler judgment consequences"));
            return result;
        }

        public override ExplainedNumber CalculateHearthChange(
            Village village,
            bool includeDescriptions = false)
        {
            ExplainedNumber result = base.CalculateHearthChange(village, includeDescriptions);
            if (village.VillageState == Village.VillageStates.Normal)
            {
                float nativeBaseline = village.Hearth < 300 ? 4f : village.Hearth < 600 ? 1.2f : .2f;
                float natural = ReignServices.Economy?.GetNaturalGrowth(village)
                    ?? (float)ReignWarEconomyPolicy.NaturalGrowth(village.Hearth, 0, ReignEconomyCampaignBehavior.IsAgricultureStressed(village));
                // Add changes the baseline under existing native factors; unrelated perk/building flats remain intact.
                result.Add(natural - nativeBaseline, new TextObject("{=!}Household recovery after mobilization"));
            }
            float accordHearths = (float)(ReignServices.ClanAccords?.GetBonuses(village?.Settlement?.OwnerClan).HearthGrowth ?? 0d);
            float eventDelta = ReignServices.KingdomEvents
                ?.GetHearthDelta(village) ?? 0f;
            if (eventDelta != 0f)
            {
                if (eventDelta < 0f)
                {
                    // Pestilence is an actual loss, not merely a reduction to
                    // native growth. Remove positive native growth before adding
                    // the event loss, then keep the event from pushing a village
                    // beneath Reign's established hearth floor.
                    float positiveNativeGrowth = MathF.Max(0f, result.ResultNumber);
                    result.Add(eventDelta - positiveNativeGrowth,
                        new TextObject("{=!}Kingdom-wide pestilence"));
                    result.LimitMin(MathF.Min(0f,
                        village.Hearth - ReignEconomyCampaignBehavior.MinimumVillageHearth <= 0f
                            ? 0f
                            : ReignEconomyCampaignBehavior.MinimumVillageHearth - village.Hearth));
                }
                else
                {
                    result.Add(eventDelta,
                        new TextObject("{=!}Kingdom-wide population boom"));
                }
            }
            float governmentDelta = ReignServices.Government?.GetHearthDelta(village) ?? 0f;
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result, governmentDelta,
                new TextObject("{=!}Representative government authority"));
            Reign.Client.Diplomacy.ClanAccords.ReignClanAccordModelMath.AddFinalDelta(ref result, accordHearths,
                new TextObject("{=!}Clan Accords: agricultural exchange"));
            return result;
        }
    }

    internal sealed class ReignBuildingConstructionModel : DefaultBuildingConstructionModel
    {
        public override ExplainedNumber CalculateDailyConstructionPower(
            Town town,
            bool includeDescriptions = false)
        {
            ExplainedNumber result = base.CalculateDailyConstructionPower(town, includeDescriptions);
            float eventFactor = ReignServices.KingdomEvents
                ?.GetConstructionFactor(town) ?? 0f;
            if (eventFactor != 0f)
                result.AddFactor(eventFactor, new TextObject(eventFactor < 0f
                    ? "{=!}Kingdom-wide construction stagnation"
                    : "{=!}Kingdom-wide golden age"));
#if !REIGN_EXCLUDE_COURT
            float spyFactor = ReignServices.CourtWorld?.GetSpymasterConstructionFactor(town) ?? 0f;
            if (spyFactor != 0f)
                result.AddFactor(spyFactor, new TextObject("{=!}Covert construction disruption"));
#endif
            result.LimitMin(0f);
            return result;
        }

        public override int CalculateDailyConstructionPowerWithoutBoost(Town town)
        {
            int native = base.CalculateDailyConstructionPowerWithoutBoost(town);
            float eventFactor = ReignServices.KingdomEvents
                ?.GetConstructionFactor(town) ?? 0f;
#if !REIGN_EXCLUDE_COURT
            float spyFactor = ReignServices.CourtWorld?.GetSpymasterConstructionFactor(town) ?? 0f;
#else
            float spyFactor = 0f;
#endif
            return Math.Max(0, (int)Math.Floor(native * (1f + eventFactor + spyFactor)));
        }
    }
}
