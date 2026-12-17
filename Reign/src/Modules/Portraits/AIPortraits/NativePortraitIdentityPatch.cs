using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.CampaignSystem.ViewModelCollection.Party;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;
using Reign.Client.Characters.Integration;

namespace AIPortraits;

internal static class NativePortraitIdentityPatch
{
    // Campaign surfaces such as settlements use CampaignUIHelper's string-based code factory.
    [HarmonyPatch(typeof(CampaignUIHelper), nameof(CampaignUIHelper.GetCharacterCode),
        new[] { typeof(CharacterObject), typeof(bool) })]
    internal static class CampaignCodePatch
    {
        private static void Postfix(CharacterObject character, CharacterCode __result) => Remember(character, __result);
    }

    [HarmonyPatch(typeof(CharacterCode), nameof(CharacterCode.CreateFrom),
        new[] { typeof(BasicCharacterObject), typeof(Equipment) })]
    internal static class CharacterCodePatch
    {
        private static void Postfix(BasicCharacterObject character, CharacterCode __result) =>
            Remember(character as CharacterObject, __result);
    }

    // The native roster creates its own faction-colored code directly from equipment and body
    // properties before constructing the image VM. Capture the row's character at that boundary.
    [HarmonyPatch(typeof(PartyCharacterVM), "GetCharacterCode")]
    internal static class PartyCodePatch
    {
        private static void Postfix(CharacterObject __0, CharacterCode __result)
        {
            try
            {
                if (__result == null || __result.IsEmpty || !ReignCampaignIdentity.HasActiveCampaign()) return;
                string campaignId = ReignCampaignIdentity.CurrentCampaignId();
                string imageId = __result.Code;
                // Every roster row owns its lookup. Troops and hidden heroes keep the native render,
                // even when their appearance happens to match an indexed hero.
                NativePortraitIdentity.RememberNativeOnly(__result, imageId, campaignId);
                Hero hero = __0?.HeroObject;
                if (hero != null && !CampaignUIHelper.IsHeroInformationHidden(hero, out _))
                    NativePortraitIdentity.Remember(__result, imageId, campaignId, CharacterCacheId.ForHero(hero));
            }
            catch (Exception ex) { Debug.Print("[AIPortraits] Party character identity capture failed: " + ex.Message); }
        }
    }

    [HarmonyPatch(typeof(CharacterImageIdentifierVM), MethodType.Constructor, new[] { typeof(CharacterCode) })]
    internal static class ImageIdentifierPatch
    {
        private static void Postfix(CharacterImageIdentifierVM __instance, CharacterCode characterCode)
        {
            try
            {
                __instance.AdditionalArgs = NativePortraitIdentity.CreateArguments(characterCode,
                    __instance.Id, ReignCampaignIdentity.CurrentCampaignId(), __instance.AdditionalArgs);
            }
            catch (Exception ex) { Debug.Print("[AIPortraits] Native image identity binding failed: " + ex.Message); }
        }
    }

    private static void Remember(CharacterObject character, CharacterCode code)
    {
        try
        {
            // Hidden/unmet heroes return an empty code; do not reveal them or replace non-hero troops.
            if (character?.HeroObject == null || code == null || code.IsEmpty
                || !ReignCampaignIdentity.HasActiveCampaign()) return;
            NativePortraitIdentity.Remember(code, code.Code, ReignCampaignIdentity.CurrentCampaignId(),
                CharacterCacheId.ForHero(character.HeroObject));
        }
        catch (Exception ex) { Debug.Print("[AIPortraits] Native character identity capture failed: " + ex.Message); }
    }
}
