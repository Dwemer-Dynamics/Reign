using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using Reign.Client.Events;
using Reign.Client.Platform.Runtime;
using Reign.Client.WorldSimulation.Events;
using Reign.Client.WorldSimulation.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace Reign.Client.WorldSimulation.Campaign
{
    public static partial class ReignLiveInteractionTestHost
    {
        private static readonly Func<long> CrowdThreadAllocatedBytes =
            typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes)?.CreateDelegate(typeof(Func<long>)) as Func<long>;

        private static string GossipEventPrefix(JObject command)
        {
            var enrollment = (JObject)command["enrollment"];
            string owner = string.Join("\n", enrollment.Value<string>("campaignId"),
                enrollment.Value<string>("timelineId"), enrollment.Value<string>("campaignTestRunId"));
            using (var hash = SHA256.Create())
                return "reign_witness_" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(owner)))
                    .Replace("-", "").ToLowerInvariant() + "_";
        }

        private static SocialEventRecord FindGossipEvent(JObject command)
        {
            GuardPersonalGossipTest(command);
            string id = GossipEventPrefix(command) + command["testCase"].Value<string>("eventFixtureId");
            var record = ReignServices.SocialEvents?.GetLiveTestEventRecords().SingleOrDefault(item => item.EventId == id);
            return record ?? throw new InvalidOperationException("This campaign-test run and timeline have no such staged event.");
        }

        private static JObject GossipEventObservation(SocialEventRecord record, ReignSocialEventSession session = null)
        {
            long? allocationStart = CrowdThreadAllocatedBytes?.Invoke();
            long began = Stopwatch.GetTimestamp();
            var present = record.GetPresentAttendees();
            double captureMs = (Stopwatch.GetTimestamp() - began) * 1000d / Stopwatch.Frequency;
            long? allocated = CrowdThreadAllocatedBytes?.Invoke() - allocationStart;
            var live = session != null && ReferenceEquals(session.Record, record);
            var active = live ? session.ActiveHeroes().Where(present.Contains).ToList() : new List<Hero>();
            return new JObject
            {
                ["schema"] = "reign-native-witness-crowd-v1", ["eventId"] = record.EventId,
                ["worldDay"] = CampaignTime.Now.ToDays, ["settlementId"] = record.SettlementStringId,
                ["status"] = record.Status.ToString(), ["invitedIds"] = new JArray(record.AttendeeHeroStringIds),
                ["attendanceCaptureMs"] = captureMs, ["attendanceThreadAllocatedBytes"] = allocated,
                ["presentIds"] = new JArray(present.Select(hero => hero.StringId)),
                ["presentNotableIds"] = new JArray(present.Where(hero => hero.IsNotable).Select(hero => hero.StringId)),
                ["suggestedSpeakerIds"] = new JArray(record.AttendeeHeroStringIds.Take(ReignSocialEventSession.MaxActiveParticipants)),
                ["openSessionObserved"] = live, ["activeSpeakerIds"] = new JArray(active.Select(hero => hero.StringId))
            };
        }

        private static LiveCommandResult StageGossipEventCrowd(JObject command, JObject evidence)
        {
            GuardPersonalGossipTest(command);
            var test = (JObject)command["testCase"];
            string fixture = test.Value<string>("eventFixtureId");
            int count = test.Value<int>("guestCount");
            string actorId = test.Value<string>("actorHeroId"), observerId = test.Value<string>("observerHeroId");
            int slots = ReignSocialEventSession.MaxActiveParticipants;
            if (string.IsNullOrEmpty(fixture) || fixture.Length > 64 || (count != 5 && count != 25 && count != 50)
                || observerId != null && (count <= slots || observerId == actorId))
                return LiveCommandResult.Failed("Invalid staged event size, identity or observer.", evidence);

            var venue = Settlement.CurrentSettlement ?? MobileParty.MainParty?.CurrentSettlement;
            var events = ReignServices.SocialEvents;
            if (events == null || venue?.Town == null || !venue.IsTown || venue.IsUnderSiege)
                return LiveCommandResult.Failed("Enter a town outside siege on the guarded Current before staging a crowd.", evidence);
            string prefix = GossipEventPrefix(command), eventId = prefix + fixture;
            var owned = events.GetLiveTestEventRecords().Where(item => item.EventId?.StartsWith(prefix, StringComparison.Ordinal) == true).ToList();
            var record = owned.SingleOrDefault(item => item.EventId == eventId);
            if (record != null)
            {
                evidence["eventCrowd"] = GossipEventObservation(record);
                if (record.SettlementStringId != venue.StringId || record.AttendeeHeroStringIds.Count != count
                    || actorId != null && record.AttendeeHeroStringIds[0] != actorId
                    || observerId != null && record.AttendeeHeroStringIds[slots] != observerId)
                    return LiveCommandResult.Failed("The existing fixture has a different town, size or selected role.", evidence);
                return LiveCommandResult.Completed("Observed the existing event with its original invitation list.", evidence);
            }
            if (owned.Count >= 16)
                return LiveCommandResult.Failed("This run already owns sixteen staged crowds. Restore the retained checkpoint for another batch.", evidence);
            var eligible = ReignSocialEventsCampaignBehavior.FindSafeAttendees(venue).Where(hero => hero.IsActive)
                .OrderBy(hero => hero.StringId, StringComparer.Ordinal).ToList();
            Hero actor = eligible.SingleOrDefault(hero => hero.StringId == actorId);
            Hero observer = eligible.SingleOrDefault(hero => hero.StringId == observerId);
            evidence["settlementId"] = venue.StringId;
            evidence["availableGuestCount"] = eligible.Count;
            evidence["availableGuestIds"] = new JArray(eligible.Take(50).Select(hero => hero.StringId));
            if (eligible.Count < count || actorId != null && actor == null || observerId != null && observer == null)
            {
                // Supply bounded readback for the existing, separately journaled placement control.
                // Leave party members, officeholders, prisoners and quest participants where they are.
                if (eligible.Count < count)
                    evidence["possibleResidentPlacements"] = new JArray(Hero.AllAliveHeroes.Where(hero =>
                            hero != Hero.MainHero && hero.IsActive && !hero.IsChild && !hero.IsWounded && !hero.IsPrisoner
                            && (hero.IsLord || hero.IsWanderer) && !hero.IsTraveling && hero.PartyBelongedTo == null
                            && hero.PartyBelongedToAsPrisoner == null && hero.GovernorOf == null
                            && hero.CurrentSettlement != null && hero.CurrentSettlement != venue && !hero.CurrentSettlement.IsUnderSiege
                            && !PersonalGossipHasQuestDuty(hero))
                        .OrderBy(hero => hero.StringId, StringComparer.Ordinal).Take(count - eligible.Count)
                        .Select(hero => new JObject { ["heroId"] = hero.StringId, ["settlementId"] = hero.CurrentSettlement.StringId }));
                return LiveCommandResult.Failed("The town needs the requested eligible guests and selected actors physically present.", evidence);
            }
            var speakers = new List<Hero>();
            if (actor != null) speakers.Add(actor);
            speakers.AddRange(eligible.Where(hero => hero != actor && hero != observer).Take(slots - speakers.Count));
            var guests = new List<Hero>(speakers);
            if (observer != null) guests.Add(observer);
            guests.AddRange(eligible.Except(guests).Take(count - guests.Count).ToList());
            record = events.CreateLiveTestEventRecord(guests, null, eventId, out string error);
            if (record == null) return LiveCommandResult.Failed(error, evidence);
            var observed = GossipEventObservation(record);
            evidence["eventCrowd"] = observed;
            if (!observed["presentIds"].Values<string>().SequenceEqual(guests.Select(hero => hero.StringId), StringComparer.Ordinal))
                return LiveCommandResult.Failed("The new event's native attendance differs from the requested local roster.", evidence);
            return LiveCommandResult.Completed("Staged the native event and verified its present guests.", evidence);
        }

        private static void BindGossipEventConversation(JObject command, JObject conversation)
        {
            var record = FindGossipEvent(command);
            var venue = Settlement.CurrentSettlement ?? MobileParty.MainParty?.CurrentSettlement;
            if (record.Status != SocialEventStatus.Attended || venue == null || venue.IsUnderSiege
                || venue.StringId != record.SettlementStringId || !ReignServices.SocialEvents.CanOpenLiveTestEvent(record.EventId))
                throw new InvalidOperationException("The staged event must still be available at the player's town and the event screen must be free.");
            var test = (JObject)command["testCase"];
            var speakers = test["participantHeroIds"] is JArray group ? group.Values<string>().ToList()
                : record.AttendeeHeroStringIds.Take(ReignSocialEventSession.MaxActiveParticipants).ToList();
            var present = new HashSet<string>(record.GetPresentAttendees().Select(hero => hero.StringId), StringComparer.Ordinal);
            if (speakers.Count == 0 || speakers.Count > ReignSocialEventSession.MaxActiveParticipants
                || !speakers.Contains(test.Value<string>("actorHeroId")) || speakers.Any(id => !present.Contains(id)))
                throw new InvalidOperationException("Each chosen speaker, including the actor, must still be physically present at the staged event.");
            conversation.Remove("targetSearch");
            conversation["targetSearches"] = new JArray(speakers);
            conversation["eventId"] = record.EventId;
        }
    }
}
