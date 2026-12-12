using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Shared.Dialogue;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace Reign.Client.Dialogue.Integration
{
    // Owned by the current world history behavior. Only touched on the campaign thread.
    internal sealed class ReignNobleWhereabouts
    {
        private readonly NobleReports _reports = new NobleReports();
        private NobleNames<Hero> _names;
        private int _heroCount;
        private long _indexedDay;
        private string _session;
        private readonly Dictionary<string, Hero> _subjects = new Dictionary<string, Hero>();

        private static long Now => NobleReports.Minute(CampaignTime.Now.ToDays);
        private static bool Available(Hero hero) => hero != null && hero != Hero.MainHero
            && hero.IsLord && hero.IsAlive && hero.IsActive && !hero.IsChild && !hero.IsPrisoner
            && hero.Clan != null && !hero.Clan.IsEliminated && hero.Clan.Kingdom != null
            && !hero.Clan.Kingdom.IsEliminated && hero.MapFaction == hero.Clan.Kingdom;
        private static bool PublicPlace(Settlement place) => place != null && (place.IsTown || place.IsCastle);
        private static string Name(Hero hero) => hero?.Name?.ToString() ?? "";

        internal void Sync(IDataStore store)
        {
            var rows = store.IsSaving ? _reports.Save(Now) : new List<string>();
            store.SyncData("_reign_nobleArrivals_v1", ref rows);
            if (!store.IsLoading) return;
            _reports.Load(rows);
            _names = null;
            _subjects.Clear();
        }

        internal void Enter(Hero traveler, Settlement place)
        {
            if (PublicPlace(place) && Available(traveler))
                _reports.Record(traveler.StringId, traveler.Clan.StringId, traveler.Clan.Kingdom.StringId, place.StringId, Now);
        }

        internal void Forget(Hero hero) => _reports.Forget(hero?.StringId);
        internal void ChangedClan(Hero hero) => _reports.ChangeAllegiance(hero?.StringId, false, Now);
        internal void ChangedKingdom(Clan clan) => _reports.ChangeAllegiance(clan?.StringId, true, Now);

        private static string Session(JObject payload) =>
            payload.Value<string>("conversationSessionId") ?? payload.Value<string>("eventId") ?? "";

        // Only accepted turns in the same conversation can establish a referent.
        // The server independently checks that this speaker heard the named question.
        internal void Accepted(JObject payload, Hero speaker)
        {
            if (speaker == null || string.IsNullOrWhiteSpace(payload.Value<string>("playerText"))) return;
            string session = Session(payload);
            if (session != _session) _subjects.Clear();
            _session = session;
            _subjects.Remove(speaker.StringId);
            if (session.Length == 0 || !(payload["nobleInquiry"] is JObject inquiry)) return;
            // A null subject accepts a named clarification, never a pronoun.
            if (inquiry.Value<bool?>("ambiguous") == true) _subjects[speaker.StringId] = null;
            else if (Hero.Find(inquiry.Value<string>("targetId")) is Hero subject) _subjects[speaker.StringId] = subject;
        }

        internal void Attach(JObject payload, Hero speaker, IEnumerable<Hero> audience)
        {
            if (speaker == null || payload.Value<bool?>("partyChatWait") == true) return;
            string words = NobleInquiry.Normalize(payload.Value<string>("playerText"));
            Hero previous = null;
            bool continuing = _session == Session(payload) && _subjects.TryGetValue(speaker.StringId, out previous);
            bool follow = previous != null && NobleInquiry.FollowUp(words);
            bool alternate = !follow && !NobleInquiry.Asked(words);
            if (alternate && !(continuing && (NobleInquiry.Alternative(words)
                || (previous == null && NobleInquiry.Clarifying(words))))) return;
            long now = Now;
            if (_names == null || _heroCount != Hero.AllAliveHeroes.Count || _indexedDay != now / NobleReports.Day)
            {
                _names = new NobleNames<Hero>();
                _heroCount = Hero.AllAliveHeroes.Count;
                _indexedDay = now / NobleReports.Day;
                foreach (Hero h in Hero.AllAliveHeroes)
                    if (h.IsLord) _names.Add(h, Name(h));
            }
            var matches = _names.Resolve(words, Name, h => h.Clan?.Name?.ToString() ?? "");
            if (matches.Count == 0 && !follow) return;
            var inquiry = new JObject { ["observerId"] = speaker.StringId, ["followUp"] = follow, ["alternative"] = alternate };
            if (matches.Count > 1)
            {
                inquiry["ambiguous"] = true;
                payload["nobleInquiry"] = inquiry;
                return;
            }
            Hero target = matches.FirstOrDefault() ?? previous;
            if (target == speaker || target == Hero.MainHero || string.IsNullOrWhiteSpace(Name(target))) return;
            inquiry["targetId"] = target.StringId;
            inquiry["name"] = Name(target);
            payload["nobleInquiry"] = inquiry;

            if (!Available(speaker) || !Available(target) || Hero.MainHero == null || Hero.MainHero.IsPrisoner
                || Hero.MainHero.MapFaction == null || speaker.MapFaction.IsAtWarWith(Hero.MainHero.MapFaction)
                || audience.Any(h => h?.MapFaction != null && speaker.MapFaction.IsAtWarWith(h.MapFaction))) return;
            var entry = _reports.Recall(payload.Value<string>("campaignId"), speaker.StringId, speaker.Clan.StringId,
                speaker.Clan.Kingdom.StringId, target.StringId, target.Clan.StringId, target.Clan.Kingdom.StringId, now);
            if (entry == null) return;
            var place = Settlement.Find(entry.Place);
            if (!PublicPlace(place) || string.IsNullOrWhiteSpace(place.Name?.ToString())) return;
            inquiry["arrival"] = new JObject
            {
                ["clanId"] = entry.Clan, ["kingdomId"] = entry.Kingdom,
                ["settlementId"] = entry.Place, ["settlement"] = place.Name.ToString(), ["minute"] = entry.Minute
            };
        }
    }
}
