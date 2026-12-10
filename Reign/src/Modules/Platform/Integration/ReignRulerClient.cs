using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Campaign;
using Reign.Shared.Rulers;
using TaleWorlds.CampaignSystem;
using static Reign.Client.Platform.Integration.ReignServerClient;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.WorldSimulation.Rulers;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Platform.Integration
{
    internal static class ReignRulerClient
    {
        internal static RulerOptions RulerOptions { get; private set; } = new RulerOptions(_ => false);
        internal static bool RulerOptionsConfirmed { get; private set; }
        internal static void SetRulerOptions(JObject values)
        {
            if (values == null) return;
            foreach (string key in Shared.Rulers.RulerOptions.Switches.Keys) if (values[key]?.Type != JTokenType.Boolean) return;
            var copy = (JObject)values.DeepClone();
            RulerOptions = new RulerOptions(k => copy.Value<bool>(k)); RulerOptionsConfirmed = true;
            ReignServices.Ruler?.OptionsChanged();
        }
        internal static JObject RulerRequestPayload()
        {
            return new JObject { ["campaignId"] = GetCampaignId(), ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main", ["worldDay"] = CampaignTime.Now.ToDays };
        }
        internal static Task<JObject> RulerRequestAsync(string operation, JObject payload) => PostJsonAsync("/rulers/" + operation, payload);
        internal static JObject RulerPersonalitySnapshot(Hero hero) => new JObject
        {
            ["heroStringId"] = hero?.StringId ?? "", ["name"] = hero?.Name?.ToString() ?? "",
            ["age"] = hero?.Age ?? 0, ["isLord"] = hero?.IsLord ?? false,
            ["isRuler"] = hero != null && hero.Clan?.Kingdom?.Leader == hero,
            ["isClanLeader"] = hero != null && hero.Clan?.Leader == hero,
            ["clanTier"] = hero?.Clan?.Tier ?? 0,
            ["nativeEncyclopediaText"] = GetNativeEncyclopediaText(hero),
            ["traits"] = BuildTraitProfile(hero), ["skills"] = BuildSkillProfile(hero)
        };
    }
}
