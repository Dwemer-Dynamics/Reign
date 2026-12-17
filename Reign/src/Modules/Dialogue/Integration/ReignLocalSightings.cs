using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Reign.Client.Dialogue.UI;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Shared.Dialogue;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;
using Geometry = Reign.Client.Dialogue.Integration.ReignLocalSightingGeometry;

namespace Reign.Client.Dialogue.Integration
{
    // Native reads and the short-lived testimony hold are confined to the campaign thread.
    internal static class ReignLocalSightings
    {
        internal const string Field = "localSightingInquiries";
        internal const string PickedSubjectField = "pickedLocalSightingSubjectId";
        private const long HoldMinutes = 120;
        private const int MaxHolds = 512;
        private static readonly Dictionary<(string Witness, string Subject), AcceptedSighting> Holds =
            new Dictionary<(string Witness, string Subject), AcceptedSighting>();
        private static readonly ConditionalWeakTable<JObject, SampleIdentity> Samples =
            new ConditionalWeakTable<JObject, SampleIdentity>();
        private static ReignServerClient.RequestFence _holdFence;

        private sealed class SampleIdentity
        {
            internal string Turn, CarrierKey, LandmarkId;
        }

        private sealed class AcceptedSighting
        {
            internal long Minute;
            internal SampleIdentity Identity;
            internal JObject Detail;
        }

        internal static bool TranscriptOnly(JObject response) => response?.Value<bool>("localSightingTranscriptOnly") == true;

        internal static bool IsInquiry(JObject payload) =>
            !payload.Value<bool>("approachOpening") && !payload.Value<bool>("partyChatWait")
            && payload[PickedSubjectField] is JValue selected && selected.Type == JTokenType.String
            && LocalSightingInquiry.HasPickerSelection((string)selected, payload.Value<string>("playerText"));

        // The server projects the original input again for this speaker. Give native
        // facts only to a contribution this client can also prove is plain public speech.
        internal static void Capture(JObject payload, Hero speaker, Func<bool> requestOwner,
            bool socialAttendance = false)
        {
            payload.Remove(Field);
            Samples.Remove(payload);
            if (!IsInquiry(payload) || requestOwner == null || !ReignServerClient.RequestOwnerCurrent(requestOwner)
                || speaker == null) return;

            string speech = payload.Value<string>("playerText") ?? "";
            string turn = payload.Value<string>("sceneTurnId") ?? "";
            Hero target = ResolvePicked(payload[PickedSubjectField], speech, out string name);
            if (target == null)
                throw new InvalidOperationException("The selected local sighting subject is no longer current.");

            ResetOldHolds();
            if (ReignSaveSyncCoordinator.IsAlignmentPending
                || !ReignServerClient.TryGetLocalSightingDistance(out int distance)) return;

            string campaign = payload.Value<string>("campaignId") ?? "";
            string timeline = payload.Value<string>("timelineId") ?? "main";
            long minute = NobleReports.Minute(CampaignTime.Now.ToDays);
            if (turn.Length == 0 || campaign.Length == 0 || campaign == "oldSave"
                || campaign != NativeCampaign.Current?.UniqueGameId?.Trim()
                || minute < 0 || minute != NobleReports.Minute(payload.Value<double>("worldDay"))
                || !PlainSpeech(speech) || IsExcluded(payload) || !Addressed(payload, speaker.StringId)) return;

            var record = new JObject
            {
                ["version"] = LocalSightingInquiry.Version, ["campaignId"] = campaign, ["timelineId"] = timeline, ["sceneTurnId"] = turn,
                ["sampleMinute"] = minute, ["questionDigest"] = LocalSightingInquiry.Digest(speech),
                ["observerId"] = speaker.StringId, ["result"] = "unknown", ["distance"] = distance
            };
            payload[Field] = new JObject { [speaker.StringId] = record };
            try
            {
                Hero player = Hero.MainHero;
                if (target == player || target == speaker || Concealed(target)
                    || speaker.PartyBelongedTo?.IsPatrolParty == true
                    || !Geometry.TryAnchor(player, out var playerAnchor)
                    || playerAnchor.Carrier != MobileParty.MainParty?.Party
                    || !Geometry.TryAnchor(speaker, out var speakerAnchor)
                    || !CoPresent(payload, speaker, playerAnchor, speakerAnchor, socialAttendance)
                    || !Geometry.TryAnchor(target, out var targetAnchor)) return;

                string witnessKey = StableKey(speaker);
                string subjectKey = StableKey(target);
                if (!LocalSightingInquiry.IsKey(witnessKey) || !LocalSightingInquiry.IsKey(subjectKey)
                    || subjectKey != (string)payload[PickedSubjectField]) return;
                string carrier = targetAnchor.Carrier?.Id ?? targetAnchor.Place?.StringId ?? "";
                var identity = new SampleIdentity { Turn = turn, CarrierKey = carrier };
                if (!target.IsPrisoner && DirectlyVisible(speaker, target))
                {
                    WriteSubject(record, "present", subjectKey, witnessKey, name);
                    Samples.Add(payload, identity);
                    return;
                }
                if (!Geometry.TryDistance(playerAnchor, targetAnchor, distance, out _)
                    || (!Geometry.SameAnchor(playerAnchor, speakerAnchor)
                        && !Geometry.TryDistance(speakerAnchor, targetAnchor, distance, out _))) return;
                int level = LocalSightingInquiry.Draw(campaign, witnessKey, subjectKey, minute);
                if (level < 0 || level > 2) return;
                var detail = new JObject();
                if (level >= 1) detail["status"] = targetAnchor.Status;
                if (level == 2)
                {
                    var location = Geometry.Describe(playerAnchor, targetAnchor, distance);
                    identity.LandmarkId = location.LandmarkId;
                    detail["relation"] = location.Relation;
                    if (location.Landmark.Length != 0) detail["landmark"] = location.Landmark;
                    if (location.Bearing.Length != 0) detail["bearing"] = location.Bearing;
                    if (ChangedWhileHeld(witnessKey, subjectKey, minute, detail, identity)) return;
                }
                WriteSubject(record, level == 0 ? "familiar" : level == 1 ? "partial" : "precise",
                    subjectKey, witnessKey, name);
                foreach (JProperty property in detail.Properties()) record.Add(property.Name, property.Value.DeepClone());
                Samples.Add(payload, identity);
            }
            catch (Exception exception)
            {
                // Engine transitions and unavailable navmesh evidence fail closed.
                // Never log coordinates, a private name, or the original question.
                payload.Remove(Field);
                ReignLog.Warn("Local sighting capture unavailable: " + exception.GetType().Name);
            }
        }

        internal static void PruneStale(JObject payload)
        {
            if (!IsCurrentSample(payload)) payload.Remove(Field);
        }

        // Existing transport owner callbacks run on the game thread both
        // before request encoding and immediately before HTTP dispatch.
        internal static bool IsCurrentSample(JObject payload)
        {
            if (!(payload?[Field] is JObject records)) return true;
            long minute = NobleReports.Minute(CampaignTime.Now.ToDays);
            return ReignServerClient.TryGetLocalSightingDistance(out int distance)
                && records.Properties().All(row => row.Value.Value<long>("sampleMinute") == minute
                    && row.Value.Value<int>("distance") == distance);
        }

        internal static void Accepted(JObject payload, string observer, JObject response)
        {
            if (payload == null || string.IsNullOrEmpty(observer) || !Samples.TryGetValue(payload, out var identity))
                return;
            var fact = payload[Field]?[observer] as JObject;
            var acceptedUnit = response?["conversationExchange"]?["acceptedUnit"] as JObject;
            string result = fact?.Value<string>("result");
            var receipt = response?["localSightingAcceptance"] as JObject;
            string receiptId = receipt?.Value<string>("receiptId");
            if (result == null || response?.Value<bool>("ok") != true || acceptedUnit?.Value<bool>("ok") != true
                || receipt?.Value<string>("result") != result || string.IsNullOrEmpty(receiptId)
                || receipt.Value<string>("sceneTurnId") != identity.Turn
                || receipt.Value<string>("questionDigest") != fact.Value<string>("questionDigest")
                || response.Value<bool>("idempotent") || response.Value<string>("participation") == "quiet"
                || !string.IsNullOrEmpty(response.Value<string>("privateAudienceHeroStringId"))
                || string.IsNullOrWhiteSpace(response.Value<string>("reply"))) return;

            ResetOldHolds();
            long minute = fact.Value<long>("sampleMinute");
            if (result != "precise") return;
            var accepted = new AcceptedSighting { Minute = minute, Identity = identity, Detail = Descriptor(fact) };
            var key = (Witness: fact.Value<string>("witnessKey"), Subject: fact.Value<string>("subjectId"));
            if (Holds.TryGetValue(key, out var existing) && minute >= existing.Minute
                && minute - existing.Minute < HoldMinutes) return;
            if (Holds.Count >= MaxHolds) Holds.Remove(Holds.OrderBy(row => row.Value.Minute).First().Key);
            Holds[key] = accepted;
        }

        private static bool ChangedWhileHeld(string witness, string subject, long minute, JObject detail, SampleIdentity identity)
        {
            return Holds.TryGetValue((witness, subject), out var accepted) && minute >= accepted.Minute
                && minute - accepted.Minute < HoldMinutes
                && (accepted.Identity.CarrierKey != identity.CarrierKey || accepted.Identity.LandmarkId != identity.LandmarkId
                    || !JToken.DeepEquals(accepted.Detail, detail));
        }

        private static void ResetOldHolds()
        {
            if (_holdFence?.IsCurrent() == true) return;
            Holds.Clear();
            _holdFence = ReignServerClient.RequestFence.Capture();
        }

        private static JObject Descriptor(JObject fact)
        {
            var detail = new JObject();
            foreach (string field in new[] { "status", "relation", "landmark", "bearing" })
                if (fact[field] is JToken value) detail[field] = value.DeepClone();
            return detail;
        }

        private static void WriteSubject(JObject record, string result, string subject, string witness, string name)
        {
            record["result"] = result;
            record["subjectId"] = subject;
            record["name"] = name;
            record["witnessKey"] = witness;
        }

        private static bool PlainSpeech(string speech) => speech.IndexOfAny(new[] { '*', '(', ')', '[', ']', '<', '>', '"', '“', '”', '«', '»' }) < 0;

        private static bool IsExcluded(JObject payload) =>
            payload.Value<bool>("mcmTestMode") || payload.Value<bool>("guardedPromptOverride")
            || payload.Value<bool>("castleOpening") || payload.Value<bool>("familyChambers")
            || !string.IsNullOrEmpty(payload.Value<string>("retryOfCorrelationId"))
            || !string.IsNullOrEmpty(payload.Value<string>("auditRunId"))
            || !string.IsNullOrEmpty(payload.Value<string>("dialogueAuditRunId"))
            || !string.IsNullOrEmpty(payload.Value<string>("playerPromptLabel"))
            || payload.Value<string>("channel") == "ambassador_official"
            || payload["governmentPrivateContext"] != null || payload["chancellorOfficeContext"] != null
            || payload["npcLifeRequestId"] != null || payload["npcStoryId"] != null;

        private static bool Addressed(JObject payload, string observer)
        {
            var direct = payload["groupTurnPlan"]?["addressedHeroStringIds"] as JArray;
            return direct == null || direct.Count == 0 || direct.Values<string>().Contains(observer, StringComparer.Ordinal);
        }

        private static bool CoPresent(JObject payload, Hero speaker, Geometry.Anchor player, Geometry.Anchor witness,
            bool socialAttendance)
        {
            bool social = payload.Value<string>("mode") == "social_event";
            if (social && (!socialAttendance || player.Place == null || player.Place != witness.Place
                || player.Place.StringId != payload.Value<string>("settlementId"))) return false;

            if (Mission.Current != null)
            {
                if (Agent.Main?.IsActive() != true || player.Place != Settlement.CurrentSettlement
                    || (player.Place != null && player.Place != witness.Place)) return false;
                var nativeAgent = NativeCampaign.Current.ConversationManager.OneToOneConversationAgent as Agent;
                if (nativeAgent?.IsActive() == true && AgentHero(nativeAgent) == speaker)
                    return player.Place != null || Geometry.SameAnchor(player, witness)
                        || (PlayerEncounter.IsActive && PlayerEncounter.EncounteredParty == witness.Carrier);
                return Geometry.SameAnchor(player, witness) && Mission.Current.Agents.Any(agent =>
                    agent.IsActive() && agent.IsHuman && AgentHero(agent) == speaker
                    && (agent.Position - Agent.Main.Position).LengthSquared <= 16f);
            }

            if (player.Place != null || witness.Place != null)
                return player.Place != null && player.Place == witness.Place && player.Place == Settlement.CurrentSettlement;
            if (Geometry.SameAnchor(player, witness)) return true;
            bool nativeEncounter = PlayerEncounter.IsActive && PlayerEncounter.EncounteredParty == witness.Carrier;
            // The existing accepted lord approach opens a dedicated chat
            // without creating a PlayerEncounter. Require its live actor as
            // well as the same traversable contact bound.
            bool acceptedApproach = speaker.IsLord && ReignIndividualChatScreenManager.ActiveHero == speaker
                && !string.IsNullOrEmpty(payload.Value<string>("approachRequestId"));
            return (nativeEncounter || acceptedApproach)
                && Geometry.TryDistance(player, witness, Geometry.EncounterDistance, out _);
        }

        private static bool DirectlyVisible(Hero speaker, Hero target)
        {
            Mission mission = Mission.Current;
            Agent player = Agent.Main;
            if (mission?.Scene == null || player?.IsActive() != true) return false;
            Agent observer = mission.Agents.FirstOrDefault(agent => agent.IsHuman && agent.IsActive() && AgentHero(agent) == speaker);
            Agent subject = mission.Agents.FirstOrDefault(agent => agent.IsHuman && agent.IsActive() && AgentHero(agent) == target);
            return observer != null && subject != null && VisibleFrom(mission, player, subject)
                && VisibleFrom(mission, observer, subject);
        }

        private static bool VisibleFrom(Mission mission, Agent observer, Agent subject)
        {
            if ((observer.Position - subject.Position).LengthSquared > 16f) return false;
            return !mission.Scene.RayCastForClosestEntityOrTerrain(observer.GetEyeGlobalPosition(), subject.GetEyeGlobalPosition(),
                out float _, 0.01f, BodyFlags.CameraCollisionRayCastExludeFlags);
        }

        private static Hero AgentHero(Agent agent) => ReignServices.EncounteredResidents?.ResolveAgent(agent)
            ?? (agent.Character as CharacterObject)?.HeroObject;

        private static bool Concealed(Hero hero)
        {
            var resident = ReignServices.EncounteredResidents?.Find(hero);
            if (resident?.Initialized == true && !resident.Retired) return false;
            return hero.IsSpecial || hero.HiddenInEncyclopedia || hero.CharacterObject?.HiddenInEncyclopedia == true;
        }

        private static string StableKey(Hero hero)
        {
            if (string.IsNullOrWhiteSpace(hero.StringId) || !ReferenceEquals(hero, Hero.Find(hero.StringId))) return null;
            var houseStaff = ReignServices.TavernHouse?.GetPerson(hero);
            if (houseStaff != null)
                return houseStaff.Initialized && !houseStaff.Retired && !string.IsNullOrWhiteSpace(houseStaff.TownId)
                    ? "tavern:" + houseStaff.TownId + ":" + houseStaff.Slot.ToString(CultureInfo.InvariantCulture)
                        + ":" + houseStaff.Generation.ToString(CultureInfo.InvariantCulture)
                    : null;
            var residents = ReignServices.EncounteredResidents;
            var resident = residents?.Find(hero);
            if (resident == null) return hero.StringId;
            if (!resident.Initialized || resident.Retired || string.IsNullOrWhiteSpace(resident.SlotKey)) return null;

            // The recorded origin slot is deterministic. Existing replacement
            // suffixes contain random GUIDs, so use their saved generation order.
            string origin = resident.SlotKey.Split(new[] { "|replacement|" }, StringSplitOptions.None)[0];
            int generation = 0;
            foreach (var row in residents.Records)
            {
                if (ReferenceEquals(row, resident))
                    return "resident:" + origin + ":" + generation.ToString(CultureInfo.InvariantCulture);
                if (row.SlotKey == origin || row.SlotKey?.StartsWith(origin + "|replacement|", StringComparison.Ordinal) == true)
                    generation++;
            }
            return null;
        }

        private static Hero ResolvePicked(JToken selected, string speech, out string name)
        {
            name = "";
            if (selected.Type != JTokenType.String || !LocalSightingInquiry.IsKey((string)selected)) return null;
            Hero hero = Hero.Find((string)selected);
            string display = hero?.Name?.ToString();
            if (hero?.IsLord != true || hero.StringId != (string)selected || !LocalSightingInquiry.IsSafeLabel(display)
                || !LocalSightingInquiry.IsPickerQuestion(speech, display)) return null;
            name = display;
            return hero;
        }
    }
}
