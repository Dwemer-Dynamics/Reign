using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Relationships;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.ObjectSystem;

namespace Reign.Client.Reputation.Campaign
{
    internal static class ReignWitnessOutcomeCapture
    {
        internal static JObject Capture(string archetype, string source, Hero subject, IEnumerable<Hero> audience, string access)
        {
            if (audience == null || subject == null || string.IsNullOrWhiteSpace(source)
                || ReignWitnessOutcomeRules.Classify(archetype, source).Conduct.Length == 0) return null;
            var listeners = audience.Where(Eligible).Where(hero => hero != subject).Distinct().Take(50).ToList();
            var present = new HashSet<Hero>(listeners) { subject };
            var people = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var contacts = new JArray();
            foreach (Hero observer in present)
            {
                people[observer.StringId] = Person(observer);
                if (observer == subject) continue;
                var relatives = new[] { observer.Spouse, observer.Mother, observer.Father };
                var circle = relatives.Concat(observer.Clan?.Heroes.AsEnumerable() ?? Enumerable.Empty<Hero>())
                    .Where(Eligible).Where(other => !present.Contains(other)).Distinct().Take(4);
                foreach (Hero recipient in circle)
                {
                    if (!people.ContainsKey(recipient.StringId)) people.Add(recipient.StringId, Person(recipient));
                    contacts.Add(new JObject { ["from"] = observer.StringId, ["to"] = recipient.StringId,
                        ["reach"] = relatives.Contains(recipient) ? "friends" : "clan" });
                }
            }
            return new JObject { ["schema"] = ReignWitnessOutcomeRules.Schema, ["source"] = source, ["access"] = access,
                ["subject"] = subject.StringId, ["listeners"] = new JArray(listeners.Select(hero => hero.StringId)),
                ["people"] = new JArray(people.Values), ["contacts"] = contacts };
        }

        // These people receive the official result through an office or affected local holding.
        // A noble merely sharing the ruler's realm or home is not an eyewitness.
        internal static IEnumerable<Hero> RulingRecipients(Hero ruler, JObject evidence)
        {
            if (ruler == null || evidence == null) yield break;
            string placeId = evidence.Value<string>("settlementId");
            Settlement place = string.IsNullOrWhiteSpace(placeId) ? null : Settlement.Find(placeId);
            if (place != null)
            {
                yield return place.OwnerClan?.Leader;
                yield return place.Town?.Governor;
                foreach (var notable in place.Notables.Where(n => n?.CurrentSettlement == place)) yield return notable;
            }
            string clanId = evidence.Value<string>("recipientClanId") ?? evidence.Value<string>("clanId");
            if (!string.IsNullOrWhiteSpace(clanId)) yield return MBObjectManager.Instance.GetObject<Clan>(clanId)?.Leader;
            string otherRealm = evidence.Value<string>("opponentKingdomId");
            if (!string.IsNullOrWhiteSpace(otherRealm)) yield return MBObjectManager.Instance.GetObject<Kingdom>(otherRealm)?.Leader;
            // A kingdom-wide measured outcome is reported to actual officeholders.
            if (place == null && string.IsNullOrWhiteSpace(clanId))
                foreach (var fief in ruler.Clan?.Kingdom?.Fiefs.AsEnumerable() ?? Enumerable.Empty<Town>())
                    if (fief.Governor != null) yield return fief.Governor;
        }

        private static bool Eligible(Hero who) => who != null && who.IsAlive && who.IsActive && !who.IsChild && !who.IsPrisoner;

        private static JObject Person(Hero hero)
        {
            MobileParty party = hero.PartyBelongedTo;
            Settlement place = hero.CurrentSettlement ?? party?.CurrentSettlement;
            var position = party?.GetPosition2D ?? place?.GetPosition2D;
            return new JObject { ["heroStringId"] = hero.StringId, ["clanId"] = hero.Clan?.StringId ?? "",
                ["kingdomId"] = hero.Clan?.Kingdom?.StringId ?? "", ["settlementId"] = place?.StringId ?? "",
                ["partyId"] = party?.StringId ?? "", ["spouseId"] = hero.Spouse?.StringId ?? "",
                ["motherId"] = hero.Mother?.StringId ?? "", ["fatherId"] = hero.Father?.StringId ?? "",
                ["positionKnown"] = position.HasValue, ["positionX"] = position?.X ?? 0, ["positionY"] = position?.Y ?? 0 };
        }
    }
}
