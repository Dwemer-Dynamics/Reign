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
        private const int MaxIdentities = 20000;
        private const long HoldMinutes = 120;
        private const int MaxHolds = 512;
        private static readonly Dictionary<(string Witness, string Subject), AcceptedSighting> Holds =
            new Dictionary<(string Witness, string Subject), AcceptedSighting>();
        private static readonly Dictionary<string, AcceptedSighting> Antecedents =
            new Dictionary<string, AcceptedSighting>(StringComparer.Ordinal);
        private static readonly ConditionalWeakTable<JObject, object> BoundFollowUps =
            new ConditionalWeakTable<JObject, object>();
        private static readonly ConditionalWeakTable<JObject, SampleIdentity> Samples =
            new ConditionalWeakTable<JObject, SampleIdentity>();
        private static ReignServerClient.RequestFence _holdFence;
        private static string _session, _contribution;
        private static (string Turn, string Speech, long Minute, int Count, Hero Hero, string Name) _resolution;

        private sealed class SampleIdentity
        {
            internal string Session, Turn, NativeTargetId, CarrierKey, NativeStatus, LandmarkId;
        }

        private sealed class AcceptedSighting
        {
            internal long Minute;
            internal JObject Fact;
            internal SampleIdentity Identity;
            internal string ReceiptId;
        }

        internal static bool TranscriptOnly(JObject response) => response?.Value<bool>("localSightingTranscriptOnly") == true;

        internal static bool IsInquiry(JObject payload)
        {
            if (payload.Value<bool>("approachOpening") || payload.Value<bool>("partyChatWait")) return false;
            string speech = payload.Value<string>("playerText");
            return LocalSightingInquiry.IsFollowUp(speech)
                ? BoundFollowUps.TryGetValue(payload, out _) : LocalSightingInquiry.IsSearch(speech);
        }

        internal static bool MayBeFollowUp(JObject payload) => LocalSightingInquiry.IsFollowUp(payload.Value<string>("playerText"));

        // Only the live campaign thread can establish generic follow-up intent
        // from the exact speaker's accepted and still-current receipt.
        internal static bool BindFollowUp(JObject payload, Hero speaker)
        {
            if (!MayBeFollowUp(payload) || speaker == null || _holdFence?.IsCurrent() != true) return false;
            if (BoundFollowUps.TryGetValue(payload, out _)) return true;
            if (_session != Session(payload) || !Antecedents.TryGetValue(speaker.StringId, out var previous)
                || previous.Identity.Turn == payload.Value<string>("sceneTurnId")) return false;
            BoundFollowUps.GetValue(payload, _ => new object());
            return true;
        }

        internal static void ObserveOtherContribution(JObject payload)
        {
            if (string.IsNullOrWhiteSpace(payload.Value<string>("playerText"))) return;
            Antecedents.Clear();
            _session = Session(payload);
            _contribution = payload.Value<string>("sceneTurnId");
        }

        // The server projects the original input again for this speaker. Give native
        // facts only to a contribution this client can also prove is plain public speech.
        internal static void Capture(JObject payload, Hero speaker, Func<bool> requestOwner,
            bool socialAttendance = false)
        {
            payload.Remove(Field);
            BindFollowUp(payload, speaker);
            string speech = payload.Value<string>("playerText") ?? "";
            string turn = payload.Value<string>("sceneTurnId") ?? "";
            string session = Session(payload);
            bool follow = LocalSightingInquiry.IsFollowUp(speech);
            ResetOldHolds();
            if (_session != session || (_contribution != turn && !follow)) Antecedents.Clear();
            _session = session;
            _contribution = turn;
            AcceptedSighting previous = null;
            if (speaker != null)
            {
                Antecedents.TryGetValue(speaker.StringId, out previous);
                Antecedents.Remove(speaker.StringId);
            }
            Samples.Remove(payload);
            if (requestOwner == null || !ReignServerClient.RequestOwnerCurrent(requestOwner)
                || speaker == null || !IsInquiry(payload)
                || ReignSaveSyncCoordinator.IsAlignmentPending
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
                string name;
                Hero target;
                if (follow)
                {
                    if (payload[PickedSubjectField] != null) return;
                    name = previous?.Fact.Value<string>("name") ?? "";
                    target = previous == null || previous.Identity.Turn == turn || session.Length == 0
                        ? null : Hero.Find(previous.Identity.NativeTargetId);
                }
                else if (payload[PickedSubjectField] != null)
                    target = ResolvePicked(payload[PickedSubjectField], speech, out name);
                else target = ResolveForTurn(turn, speech, minute, out name);
                if (target == null)
                {
                    record["result"] = "unclear";
                    return;
                }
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
                    || !LocalSightingInquiry.IsSafeLabel(name)) return;
                string carrier = targetAnchor.Carrier?.Id ?? targetAnchor.Place?.StringId ?? "";
                var identity = new SampleIdentity { Session = session, Turn = turn,
                    NativeTargetId = target.StringId, CarrierKey = carrier, NativeStatus = targetAnchor.Status };
                if (follow && (previous.Fact.Value<string>("subjectId") != subjectKey
                    || previous.Fact.Value<string>("witnessKey") != witnessKey || previous.Identity.CarrierKey != carrier
                    || previous.Identity.NativeStatus != targetAnchor.Status || (target.Name?.ToString() != name && target.FirstName?.ToString() != name))) return;
                if (!follow && !target.IsPrisoner && DirectlyVisible(speaker, target))
                {
                    WriteSubject(record, "present", subjectKey, witnessKey, name);
                    Samples.Add(payload, identity);
                    return;
                }
                if (!Geometry.TryDistance(playerAnchor, targetAnchor, distance, out _)
                    || (!Geometry.SameAnchor(playerAnchor, speakerAnchor)
                        && !Geometry.TryDistance(speakerAnchor, targetAnchor, distance, out _))) return;
                int level = follow ? PriorLevel(previous.Fact.Value<string>("result"))
                    : LocalSightingInquiry.Draw(campaign, witnessKey, subjectKey, minute);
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
                if (follow && (previous.Identity.LandmarkId != identity.LandmarkId
                    || !JToken.DeepEquals(Descriptor(previous.Fact), detail))) return;
                WriteSubject(record, level == 0 ? "familiar" : level == 1 ? "partial" : "precise",
                    subjectKey, witnessKey, name);
                foreach (JProperty property in detail.Properties()) record.Add(property.Name, property.Value.DeepClone());
                if (follow) record["antecedentReceiptId"] = previous.ReceiptId;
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
            var accepted = new AcceptedSighting { Minute = minute, Fact = (JObject)fact.DeepClone(),
                Identity = identity, ReceiptId = receiptId };
            if (identity.Session.Length != 0 && _session == identity.Session && _contribution == identity.Turn)
                Antecedents[observer] = accepted;

            if (result != "precise") return;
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
                    || !JToken.DeepEquals(Descriptor(accepted.Fact), detail));
        }

        private static void ResetOldHolds()
        {
            if (_holdFence?.IsCurrent() == true) return;
            Holds.Clear();
            Antecedents.Clear();
            _session = _contribution = null;
            _resolution = default;
            _holdFence = ReignServerClient.RequestFence.Capture();
        }

        private static JObject Descriptor(JObject fact)
        {
            var detail = new JObject();
            foreach (string field in new[] { "status", "relation", "landmark", "bearing" })
                if (fact[field] is JToken value) detail[field] = value.DeepClone();
            return detail;
        }

        private static string Session(JObject payload)
        {
            string session = payload.Value<string>("conversationSessionId") ?? "";
            if (session.Length != 0) return session;
            return payload.Value<string>("mode") == "social_event"
                ? (payload.Value<string>("eventId") ?? "") + "|" + (payload.Value<string>("phaseId") ?? "") : "";
        }

        private static int PriorLevel(string result)
        {
            switch (result)
            {
                case "familiar": return 0;
                case "partial": return 1;
                case "precise": return 2;
                default: return -1;
            }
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

        private static Hero ResolveForTurn(string turn, string speech, long minute, out string name)
        {
            int count = Hero.AllAliveHeroes.Count + Hero.DeadOrDisabledHeroes.Count;
            if (_resolution.Turn != turn || _resolution.Speech != speech || _resolution.Minute != minute
                || _resolution.Count != count)
            {
                Hero target = Resolve(speech, out string displayName);
                _resolution = (turn, speech, minute, count, target, displayName);
            }
            name = _resolution.Name;
            return _resolution.Hero;
        }

        private static Hero Resolve(string speech, out string displayName)
        {
            displayName = "";
            // Re-read the localized names and clans each sample. Rename, death
            // and alias churn must not make a namesake silently disappear.
            var alive = Hero.AllAliveHeroes;
            var dead = Hero.DeadOrDisabledHeroes;
            if (alive.Count + dead.Count > MaxIdentities) return null;
            string words = " " + LocalSightingInquiry.SubjectWords(speech) + " ";
            var matches = new List<(Hero Hero, string Name, int Start, int End)>();
            foreach (Hero hero in alive.Concat(dead).Distinct())
            {
                if (hero == null) continue;
                string qualifier = LocalSightingInquiry.Normalize(hero.Clan?.Name?.ToString());
                foreach (string name in new[] { hero.Name?.ToString(), hero.FirstName?.ToString() }
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct())
                {
                    string normalized = LocalSightingInquiry.Normalize(name);
                    if (normalized.Length == 0) continue;
                    string span = " " + normalized + " ";
                    int start = words.IndexOf(span, StringComparison.Ordinal);
                    while (start >= 0)
                    {
                        int end = start + span.Length - 1;
                        const string clanCue = " of ";
                        if (words.IndexOf(clanCue, end, StringComparison.Ordinal) == end)
                        {
                            string clan = clanCue + qualifier + " ";
                            if (qualifier.Length != 0 && words.IndexOf(clan, end, StringComparison.Ordinal) == end)
                                matches.Add((hero, name, start, end + clan.Length - 1));
                        }
                        else matches.Add((hero, name, start, end));
                        start = words.IndexOf(span, start + 1, StringComparison.Ordinal);
                    }
                }
            }

            // Prefer the longest name at a single occurrence, preserving a
            // second independent occurrence even if it shares a shorter name.
            var best = matches.Where(row => !matches.Any(other => other.Start <= row.Start && other.End >= row.End
                && (other.Start < row.Start || other.End > row.End))).ToList();
            if (best.Select(row => row.Hero).Distinct().Count() != 1) return null;
            var winner = best.OrderByDescending(row => row.End - row.Start).First();
            displayName = winner.Name;
            return winner.Hero;
        }
    }
}
