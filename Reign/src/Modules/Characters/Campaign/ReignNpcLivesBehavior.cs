using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Reign.Client.Actions;
using Reign.Shared.Characters;
using Reign.Client.UI;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;
using Reign.Client.Characters.Integration;
using Reign.Client.Characters.UI;
using Reign.Client.Dialogue.Runtime;
using Reign.Client.Dialogue.UI;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Persistence.Save;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.Relationships.UI;
using Reign.Client.WorldSimulation.Actions;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.WorldSimulation.UI;

namespace Reign.Client.Characters.Campaign
{
    public sealed partial class ReignNpcLivesBehavior : CampaignBehaviorBase
    {
        public static ReignNpcLivesBehavior Instance => ReignServices.NpcLives;
        internal NpcLivesState State { get; private set; } = new NpcLivesState();
        internal string Generation { get; private set; } = "";
        internal string _campaign = "", _timeline = "";
        private List<string> _chunks = new List<string>();
        internal List<JObject> _outbox = new List<JObject>();
        internal HashSet<string> _nativeEffects = new HashSet<string>(StringComparer.Ordinal);
        internal HashSet<string> _acceptedOperations = new HashSet<string>(StringComparer.Ordinal);
        internal Dictionary<string, string> _failedOperations = new Dictionary<string, string>(StringComparer.Ordinal);
        private Dictionary<string, double> _shownUntil = new Dictionary<string, double>(StringComparer.Ordinal);
        internal int _epoch;
        internal bool _busy, _initialized;
        private bool _checkpointMutationInFlight;
        private double _real, _nextEvaluation;
        internal double _nextPoll;
        // Process-local announcement delivery hold armed by the test harness; never saved.
        internal sealed class NativeAnnouncementDeliveryHold
        {
            internal NativeCampaign Owner;
            internal int Epoch;
            internal string Campaign, Timeline, Generation, SaveName, Operation;
            internal System.Diagnostics.Stopwatch Clock;
            internal JObject Receipt;
        }
        internal NativeAnnouncementDeliveryHold _nativeAnnouncementDeliveryHold;
        private bool HoldAnnouncementDeliveryForNativeTest(JObject row) => ReignTestHarness.Current.HoldNpcLivesAnnouncementDelivery(this, row);
        public override void RegisterEvents()
        {
            ReignServices.NpcLives = this;
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, AddLifeMenus);
            CampaignEvents.OnHideoutBattleCompletedEvent.AddNonSerializedListener(this, OnStoryHideoutCompleted);
            CampaignEvents.CanMoveToSettlementEvent.AddNonSerializedListener(this, OnMeetingCanMoveToSettlement);
            CampaignEvents.OnHeroGetsBusyEvent.AddNonSerializedListener(this, OnMeetingHeroGetsBusy);
            CampaignEvents.OnHeroTeleportationRequestedEvent.AddNonSerializedListener(this, OnMeetingTeleportRequested);
        }
        public override void SyncData(IDataStore store)
        {
            if (store.IsSaving) _chunks = ReignSavePayloadCodec.Encode(JsonConvert.SerializeObject(new {
                version = 1, state = State, outbox = _outbox, nativeEffects = _nativeEffects, acceptedOperations = _acceptedOperations, failedOperations = _failedOperations,
                shownUntil = _shownUntil, travel = _personalTravel, meetings = _meetingTravel, duties = _lifeDuties, weddingAttendance = _weddingAttendance, encounters = _storyEncounters, bindings = _storyBindings,
                communicationHosts = _communicationHosts, trackedPersonalStory = _trackedStoryId
            }));
            store.SyncData("ReignNpcLivesV1", ref _chunks);
            if (store.IsLoading)
            {
                _meetingMovement.Clear();
                _trackedStoryId = "";
                _epoch++; _initialized = _busy = _checkpointMutationInFlight = false; Generation = ""; _nextPoll = _nextEvaluation = 0;
                if (_chunks == null || _chunks.Count == 0) return;
                var saved = JObject.Parse(ReignSavePayloadCodec.Decode(_chunks));
                if (saved.Value<int>("version") != 1) throw new InvalidOperationException("Unsupported NPC Lives save format.");
                _trackedStoryId = saved.Value<string>("trackedPersonalStory") ?? "";
                State = saved["state"]?.ToObject<NpcLivesState>() ?? new NpcLivesState();
                _outbox = saved["outbox"]?.ToObject<List<JObject>>() ?? new List<JObject>();
                _nativeEffects = saved["nativeEffects"]?.ToObject<HashSet<string>>() ?? new HashSet<string>(StringComparer.Ordinal);
                _acceptedOperations = saved["acceptedOperations"]?.ToObject<HashSet<string>>() ?? new HashSet<string>(StringComparer.Ordinal);
                _failedOperations = saved["failedOperations"]?.ToObject<Dictionary<string, string>>() ?? new Dictionary<string, string>(StringComparer.Ordinal);
                _shownUntil = saved["shownUntil"]?.ToObject<Dictionary<string, double>>() ?? new Dictionary<string, double>(StringComparer.Ordinal);
                RestoreLifeTravel(saved);
            }
        }
        internal bool Current(NativeCampaign owner, int epoch) => Instance == this && ReferenceEquals(owner, NativeCampaign.Current) && epoch == _epoch
            && _campaign == ReignServerClient.GetCampaignId() && _timeline == (ReignServices.WorldHistory?.TimelineId ?? "main");
        private static bool Ready() => NativeCampaign.Current != null && MobileParty.MainParty != null && Hero.MainHero?.IsAlive == true
            && !ReignCampaignInitializationGate.IsPending && Platform.Settings.ReignSettings.Instance?.UseLocalServer != false;
        internal static bool QuietMap() => ReignPlayerApproachPopup.CanPresentOnMap() && !ReignPlayerApproachPopup.IsOpen
            && !ReignPartyChatScreenManager.IsOpenOrPending && !ReignIndividualChatScreenManager.IsOpen && !ReignSocialEventScreenManager.IsOpen
            && Mission.Current == null && NativeCampaign.Current?.ConversationManager?.IsConversationInProgress != true
            && MobileParty.MainParty?.MapEvent == null && Hero.MainHero?.IsPrisoner == false;
        public void ApplicationTick(float dt)
        {
            _real += Math.Max(0, dt);
            if (!Ready() || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress) return;
            string campaign = ReignServerClient.GetCampaignId(), timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            if (_campaign != campaign || _timeline != timeline)
            { _epoch++; _busy = _initialized = _checkpointMutationInFlight = false; _campaign = campaign; _timeline = timeline; Generation = ""; _nextPoll = _nextEvaluation = 0; }
            if (ReignTestHarness.Current.OwnsAutomationSession && !NpcLivesTestOwnsSession
                && !ReignTestHarness.Current.OwnsPassiveWorldSession) return;
            if (_initialized) { AdvanceCommunicationHosts(); AdvanceLifeTravel(); }
            if (_busy || _real < _nextPoll) return;
            _nextPoll = _real + 5;
            if (!_initialized) { Request("state", ReignNpcLivesClient.CaptureNpcLivesContext("")); return; }
            ApplyLifeRewards();
            if (_outbox.Count > 0)
            {
                var row = _outbox[0];
                if (HoldAnnouncementDeliveryForNativeTest(row)) return;
                var p = (JObject)row["payload"].DeepClone();
                p["generation"] = Generation;
                Request(row.Value<string>("route"), p, row.Value<string>("operationId")); return;
            }
            double day = CampaignTime.Now.ToDays;
            if (QuietMap() && ReignNpcLivesClient.NpcLivesOptionsConfirmed && day >= _nextEvaluation)
            {
                _nextEvaluation = day + 1d / 24;
                Request("evaluate", CaptureEvaluationContext());
                return;
            }
            Request("state", ReignNpcLivesClient.CaptureNpcLivesContext(Generation));
        }

        private JObject CaptureEvaluationContext()
        {
            var context = ReignNpcLivesClient.CaptureNpcLivesContext(Generation, true, leaveDestinations: true);
            context["locations"] = ReignNpcLivesClient.CaptureNpcStoryLocations();
            return context;
        }

        internal bool TryStartSoloCheckpointEvaluation()
        {
            if (!Ready() || _busy || !QuietMap() || !ReignNpcLivesClient.NpcLivesOptionsConfirmed
                || PassiveCheckpointBlocker(_campaign, _timeline, out _).Length != 0)
                return false;
            var context = CaptureEvaluationContext();
            if (!(context["members"] is JArray { Count: 0 })) return false;

            // Exercise the actual request boundary without scheduling or inventing an NPC commitment.
            Request("evaluate", context);
            return _checkpointMutationInFlight;
        }
        private void Request(string route, JObject payload, string operation = "")
        {
            _busy = true;
            // The state endpoint is read-only, including after the initial snapshot.
            _checkpointMutationInFlight = route != "state";
            NativeCampaign owner = NativeCampaign.Current; int epoch = _epoch;
            _ = Run();
            async Task Run()
            {
                try
                {
                    var response = await ReignNpcLivesClient.NpcLivesRequestAsync(route, payload).ConfigureAwait(false);
                    await ReignMainThread.InvokeAsync(() => {
                        if (!Current(owner, epoch)) return;
                        if (response.Value<bool?>("ok") != true)
                        {
                            if (operation.Length > 0 && response.Value<string>("status") == "rejected" && response.Value<string>("operationId") == operation)
                            {
                                _failedOperations[operation] = response.Value<string>("error") ?? "This request requires review.";
                                _outbox.RemoveAll(r => r.Value<string>("operationId") == operation);
                                InformationManager.DisplayMessage(new InformationMessage("Personal matter needs review: " + _failedOperations[operation]));
                            }
                            if (response.Value<string>("status") == "stale_generation") { _initialized = false; Generation = ""; }
                            throw new InvalidOperationException(response.Value<string>("error") ?? "NPC Lives request was not accepted.");
                        }
                        string generation = response.Value<string>("generation") ?? "";
                        var state = response["state"]?.ToObject<NpcLivesState>();
                        if (state == null || state.CampaignId != _campaign || state.TimelineId != _timeline || generation.Length == 0)
                            throw new InvalidOperationException("NPC Lives returned a different campaign.");
                        ApplyLifeSnapshot(state, generation);
                        if (operation.Length > 0) { _acceptedOperations.Add(operation); _outbox.RemoveAll(r => r.Value<string>("operationId") == operation); }
                        if (route == "announcement")
                        {
                            payload["contributionId"] = operation; payload["playerHeroStringId"] = payload["playerId"]?.DeepClone();
                            ReignConversationInputJournal.Acknowledge(payload, response);
                        }
                        ReignServices.Agreement?.RecheckPendingAgreements();
                        if (QuietMap()) PresentLifeInvitation(response.Value<string>("invitationId"));
                    }).ConfigureAwait(false);
                }
                catch (Exception ex) { ReignLog.Warn("NPC Lives request awaiting retry: " + ex.Message); }
                finally { await ReignMainThread.InvokeAsync(() => { if (Current(owner, epoch)) _busy = _checkpointMutationInFlight = false; }).ConfigureAwait(false); }
            }
        }
        internal void QueueLifeOperation(string route, JObject p, string operation)
        {
            if (_acceptedOperations.Contains(operation) || _failedOperations.ContainsKey(operation) || _outbox.Any(r => r.Value<string>("operationId") == operation)) return;
            p["operationId"] = operation;
            _outbox.Add(new JObject { ["route"] = route, ["operationId"] = operation, ["payload"] = p.DeepClone() });
            _nextPoll = 0;
        }
        private void ApplyLifeSnapshot(NpcLivesState state, string generation)
        {
            bool hadStoryLocations = StoryLocationsAvailable();
            bool changed = !_initialized || generation != Generation || state.Revision > State.Revision;
            if (generation != Generation || state.Revision >= State.Revision) State = state;
            Generation = generation;
            _initialized = true;
            RefreshStoryLocationMenu(hadStoryLocations);
            if (!changed) return;
            ReconcileQuestStoryMarker();
            ReignPersonalStoryQuestsMixin.StoryStateChanged(this);
        }

        internal async Task RefreshLifeSnapshotAsync()
        {
            NativeCampaign owner = null; int epoch = 0;
            var p = await ReignMainThread.InvokeAsync(() => { owner = NativeCampaign.Current; epoch = _epoch; return ReignNpcLivesClient.CaptureNpcLivesContext(Generation); }).ConfigureAwait(false);
            var response = await ReignNpcLivesClient.NpcLivesRequestAsync("state", p).ConfigureAwait(false);
            await ReignMainThread.InvokeAsync(() => {
                if (!Current(owner, epoch)) throw new InvalidOperationException("The campaign changed while loading personal lives.");
                if (response.Value<bool?>("ok") != true) throw new InvalidOperationException(response.Value<string>("error") ?? "Personal lives are unavailable.");
                var state = response["state"]?.ToObject<NpcLivesState>(); string generation = response.Value<string>("generation") ?? "";
                if (state == null || state.CampaignId != _campaign || state.TimelineId != _timeline || generation.Length == 0)
                    throw new InvalidOperationException("Personal lives returned a different campaign.");
                ApplyLifeSnapshot(state, generation);
            }).ConfigureAwait(false);
        }
        internal JObject PassiveCheckpointSnapshot() => PassiveCheckpointTelemetry(ReadPassiveCheckpointWork());

        private JObject PassiveCheckpointTelemetry(
            (bool Ready, int Rewards, int PersonalTravel, int MeetingReleases, NpcSummonedMeeting SingleDueMeeting,
                int WeddingAttendanceReleases) sample, bool meetingOnly = false)
        {
            var telemetry = new JObject
            {
                ["schema"] = meetingOnly ? NpcLivesCheckpointPolicy.MeetingObservationSchema : NpcLivesCheckpointPolicy.Schema,
                ["campaignId"] = _campaign,
                ["timelineId"] = _timeline,
                ["snapshotReady"] = sample.Ready,
                ["mutationInFlight"] = _checkpointMutationInFlight,
                ["pendingReceipts"] = _outbox.Count,
                ["dueNativeRewards"] = sample.Rewards,
                ["dueNativePersonalTravel"] = sample.PersonalTravel,
                ["dueNativeMeetingRelease"] = sample.MeetingReleases
            };
            if (!meetingOnly)
                telemetry["dueNativeWeddingAttendanceRelease"] = sample.WeddingAttendanceReleases;
            return telemetry;
        }

        internal const string MeetingReleaseCheckpointBlocker = "npc_lives_native_meeting_release_due";

        internal string PassiveCheckpointBlocker(string campaign, string timeline, out NpcSummonedMeeting blockingMeeting)
        {
            blockingMeeting = null;
            if (string.IsNullOrWhiteSpace(campaign) || string.IsNullOrWhiteSpace(timeline)
                || _campaign != campaign || _timeline != timeline)
                return NpcLivesCheckpointPolicy.TelemetryUnavailable;

            var sample = ReadPassiveCheckpointWork();
            string blocker = NpcLivesCheckpointPolicy.Blocker(NpcLivesCheckpointPolicy.Schema, true, sample.Ready,
                _checkpointMutationInFlight, _outbox.Count, sample.Rewards, sample.PersonalTravel, sample.MeetingReleases,
                sample.WeddingAttendanceReleases);
            if (blocker == MeetingReleaseCheckpointBlocker)
                blockingMeeting = sample.SingleDueMeeting;
            return blocker;
        }

        private (bool Ready, int Rewards, int PersonalTravel, int MeetingReleases, NpcSummonedMeeting SingleDueMeeting,
            int WeddingAttendanceReleases) ReadPassiveCheckpointWork(bool meetingOnly = false)
        {
            bool ready = NativeCampaign.Current != null && Current(NativeCampaign.Current, _epoch)
                && _initialized && Generation.Length > 0 && State.CampaignId == _campaign && State.TimelineId == _timeline;
            if (!ready) return default;
            int rewards = CountCheckpointLifeRewards();
            int personalTravel = CountDuePersonalTravel();
            int meetings = CountDueMeetingReleases(out var singleDueMeeting);
            int weddingReleases = meetingOnly ? 0 : CountDueWeddingAttendanceReleases();
            return (true, rewards, personalTravel, meetings, singleDueMeeting, weddingReleases);
        }

#if !REIGN_EXCLUDE_VERIFICATION
        internal JObject ObserveMeetingReleaseCheckpoint(string meetingId, int revision, string campaign, string timeline)
        {
            if (_campaign != campaign || _timeline != timeline)
                throw new InvalidOperationException("Meeting observation requires the exact loaded NPC Lives scope.");
            var sample = ReadPassiveCheckpointWork(meetingOnly: true);
            if (!sample.Ready)
                throw new InvalidOperationException("Meeting observation requires ready NPC Lives state on the exact loaded scope.");
            var rows = _meetingTravel.Values.Select(journey => journey?.Meeting)
                .Where(meeting => meeting != null && meeting.Id == meetingId).Take(2).ToArray();
            if (rows.Length != 1 || rows[0].Revision != revision)
                throw new InvalidOperationException("The exact retained meeting and revision were unavailable or ambiguous.");
            return new JObject
            {
                ["npcLives"] = PassiveCheckpointTelemetry(sample, meetingOnly: true),
                ["meeting"] = DescribeCheckpointMeeting(rows[0]),
                ["selectedMeetingDue"] = sample.MeetingReleases > 1 ? JValue.CreateNull()
                    : new JValue(ReferenceEquals(rows[0], sample.SingleDueMeeting))
            };
        }

        internal static JObject DescribeCheckpointMeeting(NpcSummonedMeeting meeting) => new JObject
        {
            ["meetingId"] = meeting.Id, ["revision"] = meeting.Revision,
            ["issuerId"] = meeting.IssuerId, ["targetId"] = meeting.TargetId, ["proposalId"] = meeting.ProposalId,
            ["settlementId"] = meeting.DestinationId, ["status"] = meeting.Status,
            ["arrivalDay"] = meeting.ArrivalDay, ["releaseDay"] = meeting.ReleaseDay
        };
#endif

        private int CountCheckpointLifeRewards()
        {
            var ids = new List<string>();
            foreach (var effect in State.Effects)
            {
                if (effect == null || effect.Status != "pending" || effect.Kind != "skill_xp"
                    || ReignActionService.HeroById(effect.HeroId)?.IsAlive != true) continue;
                if (effect.Amount == 0 || _nativeEffects.Contains(effect.Id)
                    || effect.Amount > 0 && !string.IsNullOrEmpty(effect.Skill) && ResolveLifeRewardSkill(effect.Skill) != null)
                    ids.Add(effect.Id);
            }
            if (ids.Count == 0) return 0;
            string operation = LifeRewardReceiptOperationId(ids);
            return _acceptedOperations.Contains(operation) || _failedOperations.ContainsKey(operation) ? 0 : ids.Count;
        }

        private static SkillObject ResolveLifeRewardSkill(string name) =>
            typeof(DefaultSkills).GetProperty(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)?.GetValue(null) as SkillObject;

        private static string LifeRewardReceiptOperationId(IEnumerable<string> ids) => "xp_ack:" + string.Join("|", ids);

        private void ApplyLifeRewards()
        {
            var receipts = new JArray();
            foreach (var effect in State.Effects.Where(e => e.Status == "pending" && e.Kind == "skill_xp"))
            {
                Hero hero = ReignActionService.HeroById(effect.HeroId);
                if (hero == null || !hero.IsAlive) continue;
                if (effect.Amount == 0) _nativeEffects.Add(effect.Id);
                if (!_nativeEffects.Contains(effect.Id))
                {
                    var skill = ResolveLifeRewardSkill(effect.Skill);
                    if (skill == null || effect.Amount <= 0) { ReignLog.Warn("Unsupported personal-story reward: " + effect.Skill); continue; }
                    hero.AddSkillXp(skill, effect.Amount);
                    _nativeEffects.Add(effect.Id);
                    ReignLog.Info("NPC Lives reward receipt=" + effect.Id + " hero=" + hero.StringId + " skill=" + effect.Skill + " xp=" + effect.Amount);
                }
                receipts.Add(new JObject { ["id"] = effect.Id, ["heroId"] = effect.HeroId, ["nativeReceipt"] = effect.Id });
            }
            if (receipts.Count == 0) return;
            var p = ReignNpcLivesClient.CaptureNpcLivesContext(Generation); p["receipts"] = receipts;
            QueueLifeOperation("acknowledge", p, LifeRewardReceiptOperationId(receipts.OfType<JObject>().Select(r => r.Value<string>("id"))));
        }
        private void PresentLifeInvitation(string requested)
        {
            if (!QuietMap()) return;
            var story = State.Stories.FirstOrDefault(s => s.Id == requested) ?? State.Stories.FirstOrDefault(s => s.Status == "invited"
                && ReignNpcLivesClient.NpcLivesOptions.Allows(s.Definition.Category));
            var leave = State.Leaves.FirstOrDefault(l => l.Id == requested) ?? State.Leaves.FirstOrDefault(l => l.Status == "discussing"
                && ReignNpcLivesClient.NpcLivesOptions.Allows("leave"));
            if (story != null && (story.Status != "invited" || !ReignNpcLivesClient.NpcLivesOptions.Allows(story.Definition.Category))) story = null;
            if (leave != null && (leave.Status != "discussing" || !ReignNpcLivesClient.NpcLivesOptions.Allows("leave"))) leave = null;
            string id = story?.Id ?? leave?.Id; if (id == null) return;
            int revision = story?.Revision ?? leave.Revision; string displayKey = id + ":" + revision;
            if (_shownUntil.TryGetValue(displayKey, out var until) && CampaignTime.Now.ToDays < until) return;
            Hero hero = ReignActionService.HeroById(story?.HeroId ?? leave.HeroId);
            if (hero == null || hero.IsPrisoner || !MobileParty.MainParty.MemberRoster.Contains(hero.CharacterObject)) return;
            var prior = NativeCampaign.Current.TimeControlMode; var owner = NativeCampaign.Current; int epoch = _epoch;
            void Release() { if (Current(owner, epoch) && !owner.TimeControlModeLock) owner.TimeControlMode = prior; }
            ReignPlayerApproachPopup.TryPresentOnMap(() => {
                owner.TimeControlMode = CampaignTimeControlMode.Stop;
                var popup = new ReignPlayerApproachPopup("A PERSONAL MATTER", hero.Name + " would like a moment with you.",
                    "Approach", "Another time", accept => {
                        Release(); if (!Current(owner, epoch)) return;
                        _shownUntil[displayKey] = CampaignTime.Now.ToDays + NpcLivesPolicy.ReaskDelay(ReignNpcLivesClient.NpcLivesOptions);
                        if (accept) ReignIndividualChatScreenManager.OpenForHero(hero,
                            new JObject { ["npcLifeRequestId"] = id, ["npcStoryId"] = story?.Id ?? "", ["npcLivesRevision"] = revision,
                                ["npcLifeInvitationEntry"] = true }, null);
                    }, () => { Release(); if (Current(owner, epoch)) _shownUntil[displayKey] = CampaignTime.Now.ToDays + NpcLivesPolicy.ReaskDelay(ReignNpcLivesClient.NpcLivesOptions); });
                ScreenManager.PushScreen(popup);
                if (!popup.Initialized) { ScreenManager.PopScreen(); Release(); }
            });
        }
        internal async Task<JObject> AnnounceAsync(string text, string operationId)
        {
            if (!ReignNpcLivesClient.NpcLivesOptions.Allows("announcement")) throw new InvalidOperationException("Party announcements are disabled.");
            if (!_initialized) throw new InvalidOperationException("Party information is still loading. Try again in a moment.");
            // The exact roster and words are saved in the outbox before transport.
            var p = ReignNpcLivesClient.CaptureNpcLivesContext(Generation, true); p["text"] = text;
            QueueLifeOperation("announcement", p, operationId);
            return await Task.FromResult(new JObject { ["ok"] = true, ["status"] = "queued", ["operationId"] = operationId });
        }
        internal bool NpcLivesTestOwnsSession => ReignTestHarness.Current.OwnsNpcLivesSession;
    }
}
