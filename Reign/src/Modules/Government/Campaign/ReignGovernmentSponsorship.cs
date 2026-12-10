using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Client.Government.Domain;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Government.Campaign
{
    public sealed partial class ReignGovernmentCampaignBehavior
    {
        private sealed class SponsorshipEvidence
        {
            internal readonly string Token = Guid.NewGuid().ToString("N");
            internal string Petitioner, House, Timeline;
            internal int Day;
            internal string[] Seats;
            internal readonly Dictionary<string,JObject> Answers = new Dictionary<string,JObject>(StringComparer.Ordinal);
            internal DateTime AnsweredUtc;
        }

        private readonly Dictionary<string,SponsorshipEvidence> _sponsorshipEvidence = new Dictionary<string,SponsorshipEvidence>(StringComparer.Ordinal);

        private bool TrySponsorshipEvidence(ReignGovernmentBusinessRecord record,string house,IEnumerable<string> seats,
            out Dictionary<string,JObject> answers)
        {
            answers = null;
            string[] members = seats.Where(id=>!string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal)
                .OrderBy(id=>id,StringComparer.Ordinal).ToArray();
            if (members.Length == 0) return true;
            string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            int day = (int)Math.Floor(CurrentDay());
            if (!_sponsorshipEvidence.TryGetValue(record.BusinessId,out var entry) || entry.Timeline!=timeline || entry.Day!=day
                || entry.Petitioner!=record.PetitionerHeroStringId || entry.House!=house || !entry.Seats.SequenceEqual(members)
                || (entry.AnsweredUtc!=default && (DateTime.UtcNow-entry.AnsweredUtc).TotalSeconds>60))
            {
                _sponsorshipEvidence[record.BusinessId] = new SponsorshipEvidence {
                    Petitioner=record.PetitionerHeroStringId, House=house, Timeline=timeline, Day=day, Seats=members
                };
                return false;
            }
            answers = entry.Answers;
            return answers.Count==members.Length;
        }

        // Only petitions seeking an actual sponsor join the existing relationship pull.
        internal JArray CaptureSponsorshipRequests(string timeline)
        {
            var requests = new JArray();
            if (_sponsorshipEvidence.Count==0) return requests;
            var pending = new HashSet<string>(_business.Where(row=>row.Status=="awaiting_sponsorship").Select(row=>row.BusinessId));
            foreach (var item in _sponsorshipEvidence.ToArray())
            {
                var entry = item.Value;
                if (entry.Timeline!=timeline || !pending.Contains(item.Key)) { _sponsorshipEvidence.Remove(item.Key); continue; }
                string[] missing = entry.Seats.Where(seat=>!entry.Answers.ContainsKey(seat)).ToArray();
                for (int start=0; start<missing.Length && requests.Count<8; start+=32)
                    requests.Add(new JObject { ["token"]=entry.Token, ["petitioner"]=entry.Petitioner,
                        ["house"]=entry.House, ["seats"]=new JArray(missing.Skip(start).Take(32)) });
                if (requests.Count==8) break;
            }
            return requests;
        }

        internal void ApplySponsorshipSnapshot(string timeline,JArray requests,JObject response)
        {
            if (timeline!=(ReignServices.WorldHistory?.TimelineId ?? "main")) return;
            if (response!=null && response.Value<string>("status")!="ready") return;
            var rows = (response?["rows"] as JArray ?? new JArray()).OfType<JObject>()
                .ToLookup(row=>row.Value<string>("token") ?? string.Empty,StringComparer.Ordinal);
            var entries = _sponsorshipEvidence.ToDictionary(pair=>pair.Value.Token,pair=>pair,StringComparer.Ordinal);
            foreach (var group in requests.OfType<JObject>().GroupBy(q=>q.Value<string>("token"),StringComparer.Ordinal))
            {
                if (!entries.TryGetValue(group.Key,out var item) || item.Value.Timeline!=timeline) continue;
                var entry = item.Value;
                var seats = new HashSet<string>(group.SelectMany(q=>((JArray)q["seats"]).Values<string>()),StringComparer.Ordinal);
                if (response==null)
                {
                    // A pre-conversion server has no house evidence field.
                    foreach (string seat in seats) entry.Answers[seat]=new JObject();
                }
                else foreach (var row in rows[entry.Token])
                {
                    string seat = row.Value<string>("seat");
                    if (!string.IsNullOrEmpty(seat) && seats.Contains(seat)) entry.Answers[seat]=row;
                }
                if (entry.Answers.Count!=entry.Seats.Length) continue;
                entry.AnsweredUtc=DateTime.UtcNow;
                var record = _business.FirstOrDefault(b=>b.BusinessId==item.Key && b.Status=="awaiting_sponsorship");
                if (record!=null) FindBusinessSponsor(record);
            }
        }
    }
}
