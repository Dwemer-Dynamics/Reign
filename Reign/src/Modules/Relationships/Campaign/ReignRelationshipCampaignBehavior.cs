using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Shared;
#if !REIGN_EXCLUDE_COURT
using Reign.Client.Court;
#endif
using Reign.Client.UI;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Reign.Client.Characters.Campaign;
using Reign.Client.Dialogue.Integration;
using Reign.Client.Dialogue.UI;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Settings;
using Reign.Client.Relationships.Integration;
using Reign.Client.WorldSimulation.Campaign;
#if !REIGN_EXCLUDE_COURT
using Reign.Client.Court.Campaign;
#endif
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Relationships.Campaign
{
    public sealed partial class ReignRelationshipCampaignBehavior : CampaignBehaviorBase
    {
        public static ReignRelationshipCampaignBehavior Instance => ReignServices.Relationship;

        private bool _tickInFlight;
        private bool _replyTickInFlight;
        internal bool CorrespondenceApplyPending => _tickInFlight || _replyTickInFlight;
        private List<string> _appliedMailRelationEffects = new List<string>();
        private List<string> _announcedLetterIds = new List<string>();
        private List<string> _nativeConversationEffectJournal = new List<string>();
        private List<NativeRelationEffectReceipt> _nativeConversationEffectCache;
        private readonly HashSet<string> _mailReceiptAcks = new HashSet<string>(StringComparer.Ordinal);
        private bool _autonomousMailEvaluationInFlight;
        private int _lastAutonomousMailSlot = -1;
        private float _lastTickDay = -1000f;
        private double _lastCorrespondencePollHour = double.NegativeInfinity;
        private float _lastDirectorSnapshotDay = -1000f;
        private bool _directorSnapshotInFlight;
        private float _lastAmbientSnapshotDay = -1000f;
        private int _lastAmbientCapturedDay = -1000;
        private string _lastAmbientCapturedTimelineId = "";
        private bool _ambientSnapshotInFlight;
        private bool _ambientConfirmedCadenceInitialized;
        private bool _saveSyncResumePending;
        private bool _initialRelationshipBaselinesApplied;
        private readonly Queue<ReignLetter> _pendingMail = new Queue<ReignLetter>();
        private bool _mailInquiryOpen;
        private bool _standardMailInquiryOpen;
        private const int NativeSyncNormalMaxPerFrame = 256;
        private const int NativeSyncBacklogMaxPerFrame = 1024;
        private const int NativeSyncBacklogThreshold = 256;
        private const double NativeSyncNormalFrameBudgetMilliseconds = 5d;
        private const double NativeSyncBacklogFrameBudgetMilliseconds = 8d;
        private readonly object _nativeSyncLock = new object();
        private readonly Dictionary<string, ReignNativeRelationSyncTarget> _nativeSyncTargets =
            new Dictionary<string, ReignNativeRelationSyncTarget>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _nativeSyncOrder = new Queue<string>();
        private string _nativeSyncPlanId = string.Empty;
        private string _nativeSyncTimelineId = "main";
        private int _nativeSyncApplied;
        private int _nativeSyncAlreadyAligned;
        private int _nativeSyncObsolete;
        private int _nativeSyncFailed;
        private long _nativeSyncDurationMs;
        private string _nativeSyncLastError = string.Empty;
        private readonly List<string> _nativeSyncObsoletePairKeys = new List<string>();
        private readonly List<ReignNativeRelationSyncFailure> _nativeSyncFailedPairs =
            new List<ReignNativeRelationSyncFailure>();
        private string _nativeSyncHeroCachePlanId = string.Empty;
        private Dictionary<string, Hero> _nativeSyncHeroCache =
            new Dictionary<string, Hero>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<JObject> _nativeSyncReceipts = new Queue<JObject>();
        private bool _initializationProjectionAllowed;
        private int _directorActionPollInFlight;
        private readonly Reign.Client.Platform.Integration.ReignHttpTransport.ActionCadence _directorCadence = new Reign.Client.Platform.Integration.ReignHttpTransport.ActionCadence();
        private long _lastDirectorActionPollUtcTicks;
        private static readonly long DirectorActionPollIntervalTicks =
            TimeSpan.FromSeconds(1d).Ticks;

        public void ApplicationTick(float deltaTime)
        {
            TryScheduleRealtimeDirectorActionPoll();
            if (ReignSettings.Instance?.PassiveRelationshipDirectorEnabled != false) _ = UploadDirectorPeriodAsync();
            OnTick(deltaTime);
        }

        private void TryScheduleRealtimeDirectorActionPoll()
        {
            if (ReignCampaignInitializationGate.IsPending
                || TaleWorlds.CampaignSystem.Campaign.Current == null
                || Hero.MainHero == null
                || ReignSettings.Instance?.PassiveRelationshipDirectorEnabled == false)
                return;
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _lastDirectorActionPollUtcTicks);
            if (Volatile.Read(ref _directorActionPollInFlight) != 0 ||
                !_directorCadence.ShouldRead(now, last, DirectorActionPollIntervalTicks, CampaignTime.Now.ToHours,
                    _pendingDirectorReceipts != null)) return;
            if (Interlocked.CompareExchange(ref _directorActionPollInFlight, 1, 0) != 0)
                return;
            Interlocked.Exchange(ref _lastDirectorActionPollUtcTicks, now);
            _ = DrainRelationshipDirectorActionsAsync();
        }

        private sealed class DirectorReceiptBatch
        {
            internal ReignRelationshipDirectorClient.DirectorActionOwner Owner;
            internal string Origin;
            internal JArray Receipts;
        }

        private DirectorReceiptBatch _pendingDirectorReceipts;

        private async Task DrainRelationshipDirectorActionsAsync()
        {
            try
            {
                var owner = new ReignRelationshipDirectorClient.DirectorActionOwner();
                bool Owns(ReignRelationshipDirectorClient.DirectorActionOwner captured) =>
                    ReferenceEquals(Instance, this) && captured.IsCurrent();
                bool OwnsBatch(DirectorReceiptBatch batch) => Owns(batch.Owner)
                    && ReignHttpTransport.IsAllowedPinnedOrigin(batch.Origin);

                var batch = await ReignMainThread.InvokeAsync(() =>
                {
                    if (_pendingDirectorReceipts != null && !OwnsBatch(_pendingDirectorReceipts))
                        _pendingDirectorReceipts = null;
                    return _pendingDirectorReceipts;
                }).ConfigureAwait(false);

                if (batch == null)
                {
                    var poll = await ReignRelationshipDirectorClient.PollOwnedDirectorActionsAsync(
                        owner, () => Owns(owner)).ConfigureAwait(false);
                    _directorCadence.Complete(poll.Actions.Count == 0);
                    if (poll.Actions.Count == 0) return;
                    batch = await ReignMainThread.InvokeAsync(() =>
                    {
                        var pending = new DirectorReceiptBatch { Owner = owner, Origin = poll.Origin, Receipts = new JArray() };
                        try
                        {
                            foreach (ReignDirectorAction action in poll.Actions)
                            {
                                if (!OwnsBatch(pending)) return null;
                                pending.Receipts.Add(ApplyDirectorAction(action));
                            }
                        }
                        catch
                        {
                            // A later native callback can fail after earlier effects were observed.
                            if (pending.Receipts.Count > 0 && OwnsBatch(pending))
                                _pendingDirectorReceipts = pending;
                            throw;
                        }
                        if (!OwnsBatch(pending)) return null;
                        return _pendingDirectorReceipts = pending;
                    }).ConfigureAwait(false);
                }
                if (batch == null) return;

                // After a transport failure, keep these observed results and retry
                // the same endpoint before polling actions that may already have run.
                await ReignRelationshipDirectorClient.ReportOwnedDirectorActionsAsync(
                    batch.Owner, batch.Origin, batch.Receipts, () => OwnsBatch(batch)).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_pendingDirectorReceipts, batch)) _pendingDirectorReceipts = null;
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Real-time relationship director action poll failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _directorActionPollInFlight, 0);
            }
        }

        public void MergeNativeSyncTargets(string timelineId, IEnumerable<ReignNativeRelationSyncTarget> targets)
        {
            if (targets == null) return;
            lock (_nativeSyncLock)
            {
                _nativeSyncTimelineId = string.IsNullOrWhiteSpace(timelineId) ? "main" : timelineId;
                bool added = false;
                HashSet<(string Trader, string Observer)> changedMarketPairs = null;
                foreach (ReignNativeRelationSyncTarget target in targets)
                {
                    if (target == null || string.IsNullOrWhiteSpace(target.PairKey)
                        || string.IsNullOrWhiteSpace(target.HeroAId)
                        || string.IsNullOrWhiteSpace(target.HeroBId))
                        continue;
                    if (_nativeSyncTargets.TryGetValue(target.PairKey, out ReignNativeRelationSyncTarget existing)
                        && existing.Revision >= target.Revision)
                        continue;
                    if (!_nativeSyncTargets.ContainsKey(target.PairKey))
                        _nativeSyncOrder.Enqueue(target.PairKey);
                    _nativeSyncTargets[target.PairKey] = target;
                    if (_markets.Count > 0)
                    {
                        if (changedMarketPairs == null) changedMarketPairs = new HashSet<(string, string)>();
                        changedMarketPairs.Add((target.HeroAId, target.HeroBId));
                        changedMarketPairs.Add((target.HeroBId, target.HeroAId));
                    }
                    added = true;
                }
                if (added)
                {
                    InvalidateMarketPairs(changedMarketPairs);
                    _nativeSyncPlanId = "continuous_native_targets";
                    if (_nativeSyncHeroCache.Count == 0) _nativeSyncHeroCachePlanId = string.Empty;
                }
            }
        }

        public JArray DrainNativeSyncReceipts()
        {
            JArray receipts = new JArray();
            lock (_nativeSyncLock)
            {
                while (_nativeSyncReceipts.Count > 0 && receipts.Count < NativeSyncBacklogMaxPerFrame)
                    receipts.Add(_nativeSyncReceipts.Dequeue());
            }
            return receipts;
        }

        internal void RequeueNativeSyncReceipts(JArray receipts)
        {
            if (receipts == null || receipts.Count == 0) return;
            lock (_nativeSyncLock)
            {
                foreach (JObject receipt in receipts.OfType<JObject>())
                    _nativeSyncReceipts.Enqueue(receipt);
            }
        }

        internal async Task<ReignAmbientRelationshipRunResult> StartInitialRelationshipRunAsync(
            string generationId)
        {
            ReignAmbientRelationshipRunResult result =
                await ReignRelationshipDirectorClient.SubmitCampaignOpeningRelationshipSeedAsync(
                    generationId).ConfigureAwait(false);
            if (!result.Ok)
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(result.Error)
                        ? "The initial relationship snapshot was rejected."
                        : result.Error);
            await ReignMainThread.InvokeAsync(() =>
            {
                float day = (float)CampaignTime.Now.ToDays;
                _lastAmbientSnapshotDay = day;
                _lastAmbientCapturedDay =
                    (int)Math.Floor(day + 0.000001f);
                _lastAmbientCapturedTimelineId =
                    ReignServices.WorldHistory?.TimelineId ?? "main";
                _lastDirectorSnapshotDay = day;
                _ambientConfirmedCadenceInitialized = true;
                ReplaceNativeSyncPlan(result.NativeSyncPlan);
            }).ConfigureAwait(false);
            return result;
        }

        internal void ProcessInitializationProjectionFrame()
        {
            _initializationProjectionAllowed = true;
            try
            {
                OnTick(0f);
            }
            finally
            {
                _initializationProjectionAllowed = false;
            }
        }

        internal ReignNativeRelationSyncProgress InitializationProgress()
        {
            return NativeSyncProgressSnapshot();
        }

        internal int PendingNativeReceiptCount
        {
            get
            {
                lock (_nativeSyncLock) return _nativeSyncReceipts.Count;
            }
        }

        // Game thread, read-only. What the persisted journal (never the replay cache, which a
        // save or load discards) proves about one native effect identity: absent, complete,
        // incomplete or mismatch, or unreadable (any entry fails to parse) or unpersisted (the
        // cache recorded an attempt whose persisted entry failed, after the native call).
        internal string ClassifyConversationRelation(string receiptId, string subjectId, string targetId, int? delta)
        {
            List<NativeRelationEffectReceipt> persisted;
            try
            {
                persisted = _nativeConversationEffectJournal.Select(value => JObject.Parse(value).ToObject<NativeRelationEffectReceipt>()).ToList();
            }
            catch (Exception) { return "unreadable"; }
            if (persisted.Any(entry => entry == null || entry.ReceiptIds == null)) return "unreadable";
            var ids = new[] { receiptId };
            NativeRelationEffectClass result = NativeRelationEffectLedger.Classify(persisted, ids, subjectId, targetId, delta);
            if (result == NativeRelationEffectClass.Absent && _nativeConversationEffectCache != null
                && NativeRelationEffectLedger.Classify(_nativeConversationEffectCache, ids, subjectId, targetId, null) != NativeRelationEffectClass.Absent)
                return "unpersisted";
            return result == NativeRelationEffectClass.Absent ? "absent" : result == NativeRelationEffectClass.Complete ? "complete"
                : result == NativeRelationEffectClass.Incomplete ? "incomplete" : "mismatch";
        }

        internal JObject ApplyConversationRelationOnce(IEnumerable<string> receiptIds, Hero subject, Hero target, int delta, bool show)
        {
            if (subject == null || target == null || subject == target)
                throw new InvalidOperationException("The native relationship participants are unavailable.");
            if (_nativeConversationEffectCache == null)
                _nativeConversationEffectCache = _nativeConversationEffectJournal.Select(value => JObject.Parse(value).ToObject<NativeRelationEffectReceipt>()).ToList();
            var receipt = NativeRelationEffectLedger.Apply(_nativeConversationEffectCache, receiptIds,
                subject.StringId, target.StringId, delta, () => subject.GetRelation(target),
                value => ReignNativePlayerRelation.ApplySettled(subject, target, value, show),
                value => _nativeConversationEffectJournal.Add(JObject.FromObject(value).ToString(Newtonsoft.Json.Formatting.None)), out bool replayed);
            if (!receipt.ObservationComplete)
                throw new InvalidOperationException("The native relationship effect is recorded but its result could not be observed; it will not be applied again.");
            return new JObject
            {
                ["schema"] = "reign-native-relationship-receipt-v2", ["subjectId"] = receipt.SubjectId, ["targetId"] = receipt.TargetId,
                ["delta"] = receipt.RequestedDelta, ["requestedDelta"] = receipt.RequestedDelta,
                ["priorNativeRelation"] = receipt.Before, ["nativeRelation"] = receipt.After,
                ["observedDelta"] = receipt.After - receipt.Before,
                ["modifierOrCapDifference"] = receipt.After - receipt.Before - receipt.RequestedDelta,
                ["measurementStatus"] = "observed_before_and_after", ["applicationError"] = receipt.ApplicationError,
                ["appliedUtc"] = receipt.AppliedUtc, ["idempotentReplay"] = replayed
            };
        }

        public override void RegisterEvents()
        {
            ReignServices.Relationship = this;
            ReignRulerRecruitmentNative.Install();
            RegisterMarketOpinions();
            CampaignEvents.TickEvent.AddNonSerializedListener(this, OnTick);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, OnHourlyTick);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
            CampaignEvents.OnNewGameCreatedPartialFollowUpEndEvent.AddNonSerializedListener(this, OnNewGameCreatedPartialFollowUpEnd);
        }

        public override void SyncData(IDataStore dataStore)
        {
            if (dataStore.IsLoading) ResetMarketOpinions();
            dataStore.SyncData("_reignMarriageJournalV1", ref _marriageJournal);
            SyncWeddings(dataStore);
            SyncMarriageOffers(dataStore);
            SyncRulerInvitations(dataStore);
            SyncMarriageOutbox(dataStore);
            dataStore.SyncData("_reignMarriageCapturePeriodV1", ref _lastDirectorCapturePeriod);
            dataStore.SyncData("_reignMarriageCaptureTimelineV1", ref _directorCaptureTimeline);
            dataStore.SyncData("_reignMarriageCaptureGapsV1", ref _directorCaptureGaps);
            dataStore.SyncData("_reignMarriageCompletedPeriodV1",ref _lastDirectorCompletedPeriod);
            if(_marriageJournal==null)_marriageJournal=new List<string>();
            if(_directorOutbox==null)_directorOutbox=new List<string>();
            dataStore.SyncData("_reignRelationship_lastTickDay", ref _lastTickDay);
            dataStore.SyncData("_reignRelationship_appliedMailRelationEffects", ref _appliedMailRelationEffects);
            dataStore.SyncData("_reignRelationship_announcedLetterIds", ref _announcedLetterIds);
            dataStore.SyncData("_reignRelationship_nativeConversationEffectJournal", ref _nativeConversationEffectJournal);
            if (_nativeConversationEffectJournal == null) _nativeConversationEffectJournal = new List<string>();
            _nativeConversationEffectCache = null;
            if (_appliedMailRelationEffects == null) _appliedMailRelationEffects = new List<string>();
            if (_announcedLetterIds == null) _announcedLetterIds = new List<string>();
            dataStore.SyncData("_reignRelationship_lastDirectorSnapshotDay", ref _lastDirectorSnapshotDay);
            dataStore.SyncData("_reignRelationship_lastAmbientSnapshotDay", ref _lastAmbientSnapshotDay);
            dataStore.SyncData("_reignRelationship_lastAmbientCapturedDay", ref _lastAmbientCapturedDay);
            dataStore.SyncData("_reignRelationship_lastAmbientCapturedTimelineId", ref _lastAmbientCapturedTimelineId);
            dataStore.SyncData("_reignRelationship_ambientConfirmedCadenceInitialized", ref _ambientConfirmedCadenceInitialized);
            dataStore.SyncData("_reignRelationship_initialBaselinesApplied", ref _initialRelationshipBaselinesApplied);
        }

        private void OnNewGameCreatedPartialFollowUpEnd(CampaignGameStarter starter)
        {
            // The readiness coordinator applies this idempotent baseline before
            // timeline draining and before gameplay is released.
        }

        internal void PrepareInitialBaselines()
        {
            // The server owns the opening baseline plus deterministic MBTI seed.
            // Keeping this save flag preserves old save compatibility without
            // writing an intermediate native relation before the final projection.
            _initialRelationshipBaselinesApplied = true;
        }

        private sealed class StartingRelationshipPair
        {
            public StartingRelationshipPair(Hero first, Hero second, int target)
            {
                First = first;
                Second = second;
                Target = target;
            }

            public Hero First { get; }
            public Hero Second { get; }
            public int Target { get; }
        }

        private void OnTick(float deltaTime)
        {
            if (ReignCampaignInitializationGate.IsPending && !_initializationProjectionAllowed) return;
            if (TaleWorlds.CampaignSystem.Campaign.Current == null) return;
            TickWeddings(deltaTime);
            string currentPlanId;
            int queuedTargetCount;
            lock (_nativeSyncLock)
            {
                if (_nativeSyncTargets.Count == 0) return;
                currentPlanId = _nativeSyncPlanId;
                queuedTargetCount = _nativeSyncTargets.Count;
            }
            if (!string.Equals(_nativeSyncHeroCachePlanId, currentPlanId, StringComparison.OrdinalIgnoreCase))
            {
                _nativeSyncHeroCache = Hero.AllAliveHeroes
                    .Where(x => x != null && !string.IsNullOrWhiteSpace(x.StringId))
                    .GroupBy(x => x.StringId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
                _nativeSyncHeroCachePlanId = currentPlanId;
            }
            Stopwatch timer = Stopwatch.StartNew();
            int processed = 0;
            bool backlogMode = queuedTargetCount >= NativeSyncBacklogThreshold;
            int maxPerFrame = backlogMode
                ? NativeSyncBacklogMaxPerFrame
                : NativeSyncNormalMaxPerFrame;
            double frameBudgetMilliseconds = backlogMode
                ? NativeSyncBacklogFrameBudgetMilliseconds
                : NativeSyncNormalFrameBudgetMilliseconds;
            while (processed < maxPerFrame
                && timer.Elapsed.TotalMilliseconds < frameBudgetMilliseconds)
            {
                ReignNativeRelationSyncTarget target;
                string planId;
                lock (_nativeSyncLock)
                {
                    target = null;
                    while (_nativeSyncOrder.Count > 0 && target == null)
                    {
                        string pairKey = _nativeSyncOrder.Dequeue();
                        if (_nativeSyncTargets.TryGetValue(pairKey, out target))
                            _nativeSyncTargets.Remove(pairKey);
                    }
                    if (target == null) break;
                    planId = _nativeSyncPlanId;
                }

                bool applied = false, alreadyAligned = false, obsolete = false;
                bool nativeSetterInvoked = false;
                int? nativeBefore = null, nativeAfter = null;
                int observedRelation = 0;
                string error = string.Empty;
                try
                {
                    _nativeSyncHeroCache.TryGetValue(target.HeroAId, out Hero actor);
                    _nativeSyncHeroCache.TryGetValue(target.HeroBId, out Hero other);
                    if (actor == null || other == null)
                    {
                        obsolete = true;
                    }
                    else
                    {
                        observedRelation = actor.GetRelation(other);
                        nativeBefore = observedRelation;
                        nativeAfter = observedRelation;
                        if (observedRelation == target.TargetRelation)
                        {
                            alreadyAligned = true;
                        }
                        else
                        {
                            nativeAfter = null;
                            SetRelationWithoutGameplayRewards(actor, other, target.TargetRelation, out nativeSetterInvoked);
                            observedRelation = actor.GetRelation(other);
                            nativeAfter = observedRelation;
                            if (observedRelation != target.TargetRelation)
                                throw new InvalidOperationException("Bannerlord did not retain the projected native relation.");
                            applied = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                string disposition = applied ? "applied" : alreadyAligned ? "already_aligned" : obsolete ? "obsolete" : "failed";
                ReignTestHarness.Current.ObserveNativeRelationshipTarget(this, target, nativeSetterInvoked,
                    nativeBefore, nativeAfter, disposition);

                lock (_nativeSyncLock)
                {
                    // A newer daily plan replaces the entire old generation. If
                    // it arrived while this one target was being applied, its
                    // queue contains the authoritative replacement and these
                    // stale counters must not be attributed to the new plan.
                    if (!string.Equals(planId, _nativeSyncPlanId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (applied) _nativeSyncApplied++;
                    else if (alreadyAligned) _nativeSyncAlreadyAligned++;
                    else if (obsolete)
                    {
                        _nativeSyncObsolete++;
                        if (_nativeSyncObsoletePairKeys.Count < 1000)
                            _nativeSyncObsoletePairKeys.Add(target.PairKey);
                    }
                    else
                    {
                        _nativeSyncFailed++;
                        _nativeSyncLastError = error;
                        if (_nativeSyncFailedPairs.Count < 250)
                            _nativeSyncFailedPairs.Add(new ReignNativeRelationSyncFailure
                            {
                                PairKey = target.PairKey,
                                Error = error
                            });
                    }
                    _nativeSyncReceipts.Enqueue(new JObject
                    {
                        ["pairKey"] = target.PairKey,
                        ["revision"] = target.Revision,
                        ["status"] = disposition,
                        ["observedRelation"] = applied || alreadyAligned ? target.TargetRelation : observedRelation,
                        ["error"] = error ?? string.Empty
                    });
                }
                processed++;
            }
            timer.Stop();
            if (processed > 0)
            {
                lock (_nativeSyncLock)
                    _nativeSyncDurationMs += timer.ElapsedMilliseconds;
            }
        }

        private void OnHourlyTick()
        {
            if (ReignCampaignInitializationGate.IsPending) return;
            if (Hero.MainHero == null || ReignSaveSyncCoordinator.IsAlignmentPending) return;
            float day = (float)CampaignTime.Now.ToDays;
            TrySchedulePassiveRelationshipSnapshots(day);
            TryScheduleAutonomousMail(day);
            ScheduleRulerCorrespondence();
            if (_tickInFlight) return;
            double hour = CampaignTime.Now.ToHours;
            if (!CorrespondenceTransitPolicy.ShouldPollAtHour(hour, _lastCorrespondencePollHour)) return;
            _lastCorrespondencePollHour = hour;
            // Keep the old saved field for compatibility, not as the cadence gate.
            _lastTickDay = day;
            _tickInFlight = true;
            _ = PollAsync("delivery");
        }

        private void TryScheduleAutonomousMail(float day)
        {
            if (ReignSettings.Instance?.CorrespondenceEnabled == false
                || !ReignCampaignPreparationCampaignBehavior.AreAutonomousWorldSystemsUnlocked(day)
                || ReignSaveSyncCoordinator.IsAlignmentPending
                || _autonomousMailEvaluationInFlight) return;
            int slot = (int)Math.Floor(day / 3f);
            if (slot == _lastAutonomousMailSlot) return;
            _autonomousMailEvaluationInFlight = true;
            _ = EvaluateAutonomousMailAsync(slot);
        }

        private async Task EvaluateAutonomousMailAsync(int slot)
        {
            try
            {
                if (await ReignCorrespondenceClient.EvaluateAutonomousCorrespondenceAsync().ConfigureAwait(false))
                    _lastAutonomousMailSlot = slot;
            }
            finally
            {
                _autonomousMailEvaluationInFlight = false;
            }
        }

        private async Task PollAsync(string phase)
        {
            var nativeCampaign = TaleWorlds.CampaignSystem.Campaign.Current;
            string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            List<string> sentAcks;
            lock (_mailReceiptAcks) sentAcks = _mailReceiptAcks.Take(100).ToList();
            try
            {
                ReignCorrespondenceTickResult result = await ReignCorrespondenceClient.TickCorrespondenceAsync(phase, sentAcks).ConfigureAwait(false);
                if (!result.Ok) return;
                JArray nativeApplications = new JArray();
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(nativeCampaign, TaleWorlds.CampaignSystem.Campaign.Current)
                        || !ReferenceEquals(this, Instance) || ReignSaveSyncCoordinator.IsAlignmentPending
                        || timeline != (ReignServices.WorldHistory?.TimelineId ?? "main")
                        || result.TimelineId != timeline) return;
                    lock (_mailReceiptAcks) foreach (string id in sentAcks) _mailReceiptAcks.Remove(id);
                    bool applied = true;
                    foreach (ReignNativeRelationChange change in result.NativeRelationChanges ?? new List<ReignNativeRelationChange>())
                    {
                        Hero subject = FindHero(change.SubjectId);
                        Hero target = FindHero(change.TargetId);
                        string effect = change.EventId + "|" + change.SubjectId + "|" + change.TargetId;
                        if (_appliedMailRelationEffects.Contains(effect)) continue;
                        if (string.IsNullOrWhiteSpace(change.EventId) || subject == null || target == null)
                        { applied = false; continue; }
                        if (change.Delta != 0)
                        {
                            // Preserve normal Bannerlord rewards and notifications.
                            // Positive gains can be modified by its diplomacy model;
                            // capture the observed result rather than calling that
                            // difference a duplicate or silently stripping bonuses.
                            JObject observation = ApplyConversationRelationOnce(new[] { "mail:" + effect }, subject, target, change.Delta, true);
                            observation["eventId"] = change.EventId;
                            observation["applicationPath"] = "bannerlord_gameplay_relation";
                            observation["timelineId"] = timeline;
                            nativeApplications.Add(observation);
                        }
                        _appliedMailRelationEffects.Add(effect);
                    }
                    foreach (ReignLetter letter in result.DeliveredLetters ?? new List<ReignLetter>())
                    {
                        if (letter.RecipientId != Hero.MainHero?.StringId || !ObserveRulerInvitationLetter(letter)) continue;
                        if (_announcedLetterIds.Contains(letter.LetterId)) continue;
                        _announcedLetterIds.Add(letter.LetterId);
                        _pendingMail.Enqueue(letter);
                    }
                    if (result.QueuedActions != null && result.QueuedActions.Count > 0)
                    {
                        int queued = ReignServices.AI?.EnqueueAndExecuteServerActions(result.QueuedActions) ?? 0;
                        ReignLog.Info("Immediate correspondence action import actions=" + result.QueuedActions.Count + " queued=" + queued);
                        if (ReignServices.AI == null) applied = false;
                    }
                    if (applied) lock (_mailReceiptAcks) foreach (string id in result.DeliveryReceiptIds) _mailReceiptAcks.Add(id);
                    TryShowMailInquiry();
                    if (phase == "delivery" && result.PendingReplyCount > 0 && !_replyTickInFlight)
                    {
                        _replyTickInFlight = true;
                        _ = PollAsync("replies");
                    }
                }).ConfigureAwait(false);
                foreach (JObject receipt in nativeApplications.OfType<JObject>())
                    await ReignServerClient.IngestAuditAsync(receipt.Value<string>("eventId"), "correspondence",
                        "native.relationship_receipt", "completed", "Applied one correspondence relationship receipt through Bannerlord's normal relation path.",
                        receipt, receipt.Value<string>("subjectId"), eventId: receipt.Value<string>("eventId")).ConfigureAwait(false);
                ReignNativeRelationSyncProgress nativeProgress = NativeSyncProgressSnapshot();
                if (nativeProgress != null)
                    await ReignRelationshipDirectorClient.ReportNativeRelationSyncProgressAsync(nativeProgress).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Relationship/correspondence campaign poll failed: " + ex.Message);
            }
            finally
            {
                if (phase == "replies") _replyTickInFlight = false;
                else _tickInFlight = false;
            }
        }

        private void OnDailyTick()
        {
            if (ReignCampaignInitializationGate.IsPending) return;
            if (Hero.MainHero == null) return;
            float day = (float)CampaignTime.Now.ToDays;
            TrySchedulePassiveRelationshipSnapshots(day);
        }

        private void TrySchedulePassiveRelationshipSnapshots(float day)
        {
            if (ReignCampaignInitializationGate.IsPending) return;
            if (ReignSettings.Instance?.PassiveRelationshipDirectorEnabled == false) return;
            if (!_ambientConfirmedCadenceInitialized)
            {
                // Older builds persisted the attempt day before the server accepted
                // the snapshot. That makes a failed upload look current after loading
                // the save and suppresses recovery. Invalidate it once; all subsequent
                // cadence timestamps represent confirmed server success only.
                _lastAmbientSnapshotDay = -1000f;
                _ambientConfirmedCadenceInitialized = true;
                ReignLog.Info("Relationship producer migrated to confirmed-success cadence; an immediate ambient snapshot will be scheduled.");
            }
            if (ReignSaveSyncCoordinator.IsAlignmentPending)
            {
                ScheduleAfterSaveSyncAlignment();
                return;
            }
            int dayKey = (int)Math.Floor(day + 0.000001f);
            string currentTimelineId = ReignServices.WorldHistory?.TimelineId ?? "main";
            if (!currentTimelineId.Equals(_lastAmbientCapturedTimelineId, StringComparison.OrdinalIgnoreCase))
            {
                _lastAmbientCapturedDay = -1000;
                _lastAmbientCapturedTimelineId = currentTimelineId;
            }
            if (ReignSettings.Instance?.AmbientRelationshipDriftEnabled != false
                && dayKey > _lastAmbientCapturedDay)
            {
                try
                {
                    ReignRelationshipDirectorClient.CaptureAmbientRelationshipDailyInput();
                    _lastAmbientCapturedDay = dayKey;
                }
                catch (Exception ex)
                {
                    ReignLog.Warn("Ambient relationship daily input capture failed: " + ex.Message);
                }
            }
            // Capture observed weekly state independently of uploads and ambient processing.
            CaptureDirectorPeriod(CampaignTime.Now.ToDays);
            bool ambientDue=ReignSettings.Instance?.AmbientRelationshipDriftEnabled!=false && day-_lastAmbientSnapshotDay>=0.9f;
            if(!_ambientSnapshotInFlight&&ambientDue)
            {
                _ambientSnapshotInFlight=true;
                _=SubmitAmbientSnapshotAsync(day);
            }
        }

        private void ScheduleAfterSaveSyncAlignment()
        {
            if (_saveSyncResumePending) return;
            _saveSyncResumePending = true;
            ReignSaveSyncCoordinator.RunAfterCurrentAlignmentOnMainThread(() =>
            {
                if (!ReferenceEquals(Instance, this) || TaleWorlds.CampaignSystem.Campaign.Current == null) return;
                _saveSyncResumePending = false;
                ReignLog.Info("Save Sync alignment completed; resuming deferred passive relationship producers.");
                TrySchedulePassiveRelationshipSnapshots((float)CampaignTime.Now.ToDays);
            });
        }

        private async Task SubmitAmbientSnapshotAsync(float scheduledDay)
        {
            try
            {
                ReignAmbientRelationshipRunResult result = await ReignRelationshipDirectorClient.SubmitAmbientRelationshipSnapshotAsync().ConfigureAwait(false);
                if (!result.Ok)
                {
                    ReignLog.Warn("Ambient relationship drift failed: "
                        + (!string.IsNullOrWhiteSpace(result.Error) ? result.Error : "The server did not accept the snapshot."));
                }
                else
                {
                    _lastAmbientSnapshotDay = scheduledDay;
                    ReplaceNativeSyncPlan(result.NativeSyncPlan);
                    ReignLog.Info("Ambient relationship drift run=" + result.RunId + " pairs=" + result.ProcessedPairs + " directions=" + result.ChangedDirections + " nativeQueued=" + result.NativeChangesQueued + " ms=" + result.DurationMs + ".");
                }
            }
            catch (Exception ex) { ReignLog.Warn("Ambient relationship drift failed: " + ex.Message); }
            finally { _ambientSnapshotInFlight = false; }
        }

        private void ReplaceNativeSyncPlan(ReignNativeRelationSyncPlan plan)
        {
            if (plan == null || string.IsNullOrWhiteSpace(plan.PlanId)) return;
            lock (_nativeSyncLock)
            {
                if (string.Equals(_nativeSyncPlanId, plan.PlanId, StringComparison.OrdinalIgnoreCase))
                    return;
                _nativeSyncTargets.Clear();
                _nativeSyncOrder.Clear();
                _nativeSyncPlanId = plan.PlanId;
                _nativeSyncTimelineId = string.IsNullOrWhiteSpace(plan.TimelineId) ? "main" : plan.TimelineId;
                _nativeSyncApplied = 0;
                _nativeSyncAlreadyAligned = 0;
                _nativeSyncObsolete = 0;
                _nativeSyncFailed = 0;
                _nativeSyncDurationMs = 0;
                _nativeSyncLastError = string.Empty;
                _nativeSyncHeroCachePlanId = string.Empty;
                _nativeSyncObsoletePairKeys.Clear();
                _nativeSyncFailedPairs.Clear();
                foreach (ReignNativeRelationSyncTarget target in plan.Targets)
                {
                    if (target == null || string.IsNullOrWhiteSpace(target.PairKey)
                        || string.IsNullOrWhiteSpace(target.HeroAId)
                        || string.IsNullOrWhiteSpace(target.HeroBId))
                        continue;
                    if (!_nativeSyncTargets.ContainsKey(target.PairKey))
                        _nativeSyncOrder.Enqueue(target.PairKey);
                    _nativeSyncTargets[target.PairKey] = target;
                }
                ReignLog.Info("Native relationship bulk-sync plan=" + _nativeSyncPlanId
                    + " targets=" + _nativeSyncTargets.Count + ".");
            }
        }

        private ReignNativeRelationSyncProgress NativeSyncProgressSnapshot()
        {
            lock (_nativeSyncLock)
            {
                if (string.IsNullOrWhiteSpace(_nativeSyncPlanId)) return null;
                ReignNativeRelationSyncProgress progress = new ReignNativeRelationSyncProgress
                {
                    PlanId = _nativeSyncPlanId,
                    TimelineId = _nativeSyncTimelineId,
                    AppliedCount = _nativeSyncApplied,
                    AlreadyAlignedCount = _nativeSyncAlreadyAligned,
                    ObsoleteCount = _nativeSyncObsolete,
                    FailedCount = _nativeSyncFailed,
                    RemainingCount = _nativeSyncTargets.Count,
                    DurationMs = _nativeSyncDurationMs,
                    LastError = _nativeSyncLastError
                };
                progress.ObsoletePairKeys.AddRange(_nativeSyncObsoletePairKeys);
                foreach (ReignNativeRelationSyncFailure failure in _nativeSyncFailedPairs)
                    progress.FailedPairs.Add(new ReignNativeRelationSyncFailure
                    {
                        PairKey = failure.PairKey,
                        Error = failure.Error
                    });
                return progress;
            }
        }

        private static bool IsObsoleteManagedConceptionError(string error,
            Hero mother, Hero biologicalFather)
        {
            return string.Equals(error, "Mother is already pregnant.",
                    StringComparison.OrdinalIgnoreCase)
                || mother == null
                || biologicalFather == null
                || !mother.IsAlive
                || !biologicalFather.IsAlive
                || mother.Age > 45f;
        }

        private JObject ApplyDirectorAction(ReignDirectorAction action)
        {
            if (action == null) return new JObject();
            if (action.ActionType == "player_marriage_offer")
            {
                string reason = "weddings_unavailable";
                bool offered = WeddingFeatureReady && PreparePlayerMarriageOffer(action.DirectorActionId,
                    FindHero(action.ActorId), FindHero(action.TargetId), FindHero(action.Payload?.Value<string>("leaderAId")), out reason);
                var receipt = new JObject
                {
                    ["directorActionId"] = action.DirectorActionId, ["worldDay"] = CampaignTime.Now.ToDays,
                    ["status"] = offered ? "wedding_offer_pending" : "obsolete", ["timelineId"] = WeddingTimeline
                };
                if (!offered)
                {
                    receipt["stage"] = "offer_preparation";
                    receipt["reasonCode"] = reason;
                    receipt["scheduledWorldDay"] = action.Payload?["scheduledWorldDay"];
                }
                return receipt;
            }
            if(action.ActionType=="marriage"&&action.Payload?.Value<string>("route")=="arranged") return ApplyArrangedMarriage(action);
            if (action.ActionType == "marriage" && WeddingFeatureReady)
            {
                var match = Wedding(action.DirectorActionId);
                if (match != null) return WeddingDirectorReceipt(match);
                var first = FindHero(action.ActorId);
                var second = FindHero(action.TargetId);
                if (first != Hero.MainHero && second != Hero.MainHero
                    && RequestWedding(action.DirectorActionId, first, second, null, "", 0, out match))
                {
                    match.DirectorAction = true;
                    return WeddingDirectorReceipt(match);
                }
                return new JObject { ["directorActionId"] = action.DirectorActionId, ["status"] = "obsolete",
                    ["timelineId"] = WeddingTimeline, ["worldDay"] = CampaignTime.Now.ToDays };
            }
            string status = "completed", error = string.Empty;
            try
            {
                if (action.ActionType == "native_relation")
                {
                    Hero actor = FindHero(action.ActorId), target = FindHero(action.TargetId);
                    int delta = action.Payload?.Value<int?>("delta") ?? 0;
                    int? targetRelation = action.Payload?.Value<int?>("targetNativeRelation");
                    if (actor == null || target == null)
                    {
                        // A pair can disappear between a server snapshot and the
                        // next native poll because of death, save branching, or a
                        // mod removing a hero. It is no longer an actionable error.
                        status = "obsolete";
                        error = "One or both heroes are no longer present in the loaded campaign.";
                    }
                    else if (targetRelation.HasValue)
                    {
                        SetRelationWithoutGameplayRewards(actor, target,
                            Math.Max(-100, Math.Min(100, targetRelation.Value)));
                    }
                    else if (delta != 0)
                    {
                        SetRelationWithoutGameplayRewards(actor, target,
                            actor.GetRelation(target) + Math.Max(-100, Math.Min(100, delta)));
                    }
                }
                else if (action.ActionType == "start_conception")
                {
                    Hero mother = FindHero(action.Payload?.Value<string>("motherId"));
                    Hero bio = FindHero(action.Payload?.Value<string>("biologicalFatherId"));
                    Hero legal = FindHero(action.Payload?.Value<string>("legalFatherId")) ?? bio;
                    if (ReignServices.Family == null)
                        throw new InvalidOperationException("Reign family campaign behavior is unavailable.");
                    if (!ReignServices.Family.TryStartManagedConception(
                            action.Payload?.Value<string>("conceptionId"), mother, bio, legal,
                            action.Payload?.Value<float?>("conceptionDay") ?? (float)CampaignTime.Now.ToDays,
                            action.Payload?.Value<float?>("dueDay") ?? (float)CampaignTime.Now.ToDays + 36f,
                            action.Payload?.Value<float?>("secrecy") ?? 0f,
                            action.Payload?.Value<bool?>("playerInvolved") == true, out error,
                            action.Payload?.Value<string>("legalFatherId")))
                    {
                        if (IsObsoleteManagedConceptionError(error, mother, bio))
                            status = "obsolete";
                        else throw new InvalidOperationException(error);
                    }
                }
                else if (action.ActionType == "marriage")
                {
                    Hero first = FindHero(action.ActorId), second = FindHero(action.TargetId);
                    if (first == null || second == null)
                    {
                        status = "obsolete";
                        error = "One or both marriage candidates are no longer present in the loaded campaign.";
                    }
                    else if (first == Hero.MainHero || second == Hero.MainHero)
                    {
                        status = "invalid";
                        error = "Automatic NPC marriage actions cannot include the player.";
                    }
                    else
                    {
                        if (first.Spouse != null || second.Spouse != null)
                        {
                            status = "obsolete";
                            error = "A marriage candidate married before this action was applied.";
                        }
                        else if (TaleWorlds.CampaignSystem.Campaign.Current?.Models?.MarriageModel == null
                            || !TaleWorlds.CampaignSystem.Campaign.Current.Models.MarriageModel
                                .IsCoupleSuitableForMarriage(first, second))
                        {
                            status = "invalid";
                            error = "Native marriage model rejected the couple.";
                        }
                        else
                        {
                            MarriageAction.Apply(first, second, true);
                            if (first.Spouse != second || second.Spouse != first)
                            {
                                // Bannerlord can reject an otherwise non-throwing
                                // MarriageAction. Never report that silent no-op as
                                // completed, and roll back a possible one-sided link.
                                if (first.Spouse == second) first.Spouse = null;
                                if (second.Spouse == first) second.Spouse = null;
                                status = "invalid";
                                error = "Native marriage action did not establish reciprocal spouse state.";
                            }
                        }
                    }
                }
                else if (action.ActionType == "divorce")
                {
                    Hero first = FindHero(action.ActorId), second = FindHero(action.TargetId);
                    if (first == null || second == null || first == Hero.MainHero || second == Hero.MainHero || first.Spouse != second) throw new InvalidOperationException("Divorce action could not resolve the staged NPC marriage.");
                    first.Spouse = null;
                    second.Spouse = null;
					// MarriageAction leaves its MatchMadeByFamily/Marriage romance
					// record behind when Reign performs a direct NPC divorce. That
					// stale record made both former spouses appear to remain in an
					// active courtship and distorted later marriage selection.
					if (Romance.RomanticStateList != null)
					{
						foreach (Romance.RomanticState romance in Romance.RomanticStateList
							.Where(x => x != null
								&& ((x.Person1 == first && x.Person2 == second)
									|| (x.Person1 == second && x.Person2 == first))).ToList())
							Romance.RomanticStateList.Remove(romance);
					}
                }
                else if (action.ActionType == "reveal_parentage")
                {
                    if (ReignServices.Family == null || !ReignServices.Family.RevealBiologicalFather(action.Payload?.Value<string>("childId"), out error)) throw new InvalidOperationException(error);
                }
                else throw new InvalidOperationException("Unknown relationship director action: " + action.ActionType);
            }
            catch (Exception ex) { status = "failed"; error = ex.Message; ReignLog.Warn("Relationship director action failed: " + ex.Message); }
            return new JObject
            {
                ["directorActionId"] = action.DirectorActionId ?? string.Empty,
                ["status"] = status,
                ["error"] = error,
				["worldDay"] = CampaignTime.Now.ToDays,
				["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main"
            };
        }

        private void TryShowMailInquiry()
        {
            if (_mailInquiryOpen || _pendingMail.Count == 0) return;
            ReignLetter letter = _pendingMail.Dequeue();
            Hero sender = FindHero(letter.SenderId);
            _mailInquiryOpen = true;
#if !REIGN_EXCLUDE_COURT
            if (ReignServices.Court?.TryHandleRegentLetter(letter, () =>
            {
                _mailInquiryOpen = false;
                _standardMailInquiryOpen = false;
                TryShowMailInquiry();
            }) == true) return;
#endif
            _standardMailInquiryOpen = true;
            InformationManager.ShowInquiry(new InquiryData(
                "A Letter Has Arrived",
                "A letter has arrived from " + (!string.IsNullOrWhiteSpace(letter.SenderName) ? letter.SenderName : sender?.Name?.ToString() ?? "an unknown sender") + ".",
                true,
                true,
                "Read Letter",
                "Not Now",
                () =>
                {
                    _mailInquiryOpen = false;
                    _standardMailInquiryOpen = false;
                    ReignCorrespondenceScreenManager.Open(sender);
                    TryShowMailInquiry();
                },
                () =>
                {
                    _mailInquiryOpen = false;
                    _standardMailInquiryOpen = false;
                    TryShowMailInquiry();
                },
                string.Empty,
                0f,
                null,
                null), true);
        }

        public static bool TryAcknowledgeMailInquiryForLiveHarness()
        {
            ReignRelationshipCampaignBehavior behavior = Instance;
            if (behavior == null || !behavior._mailInquiryOpen
                || !behavior._standardMailInquiryOpen)
                return false;
            InformationManager.HideInquiry();
            behavior._mailInquiryOpen = false;
            behavior._standardMailInquiryOpen = false;
            behavior.TryShowMailInquiry();
            return true;
        }

        private static void SetRelationWithoutGameplayRewards(Hero first, Hero second, int target) =>
            SetRelationWithoutGameplayRewards(first, second, target, out _);

        private static void SetRelationWithoutGameplayRewards(Hero first, Hero second, int target, out bool nativeSetterInvoked)
        {
            nativeSetterInvoked = false;
            if (first == null || second == null || first == second || TaleWorlds.CampaignSystem.Campaign.Current == null) return;
            TaleWorlds.CampaignSystem.Campaign.Current.Models.DiplomacyModel.GetHeroesForEffectiveRelation(first, second, out Hero effectiveFirst, out Hero effectiveSecond);
            if (effectiveFirst == null || effectiveSecond == null || effectiveFirst == effectiveSecond) return;
            nativeSetterInvoked = true;
            effectiveFirst.SetPersonalRelation(effectiveSecond, Math.Max(-100, Math.Min(100, target)));
        }

        private static Hero FindHero(string id)
        {
            return Hero.AllAliveHeroes.FirstOrDefault(x => x != null && string.Equals(x.StringId, id, StringComparison.OrdinalIgnoreCase));
        }
    }
}
