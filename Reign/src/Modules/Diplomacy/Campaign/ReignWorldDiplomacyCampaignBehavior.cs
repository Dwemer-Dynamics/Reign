using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Newtonsoft.Json.Linq;
using Reign.Client.UI;
using Reign.Client.World;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;
using Reign.Client.Dialogue.UI;
using Reign.Client.Diplomacy.Integration;
using Reign.Client.Diplomacy.Runtime;
using Reign.Client.Diplomacy.UI;
using Reign.Client.Diplomacy.World;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Settings;
using Reign.Client.WorldSimulation.News;
using Reign.Client.WorldSimulation.UI;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Diplomacy.Campaign
{
    public sealed class ReignWorldDiplomacyCampaignBehavior : CampaignBehaviorBase
    {
        private const int OutageNotificationFailureThreshold = 3;
        public static ReignWorldDiplomacyCampaignBehavior Instance => ReignServices.WorldDiplomacy;
        private readonly object _announcementLock = new object();
        private readonly SemaphoreSlim _publicAnnouncementSync = new SemaphoreSlim(1, 1);
        private readonly object _evaluationCatchUpLock = new object();
        private readonly object _pressureGenerationLock = new object();
        private readonly object _pressurePollLock = new object();
        private readonly Queue<ReignDiplomacyAnnouncement> _pendingAnnouncements = new Queue<ReignDiplomacyAnnouncement>();
        private readonly HashSet<string> _knownAnnouncementIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private float _lastEvaluationDay = -1000f;
        private float _lastAnnouncementPollDay = -1000f;
        private float _lastPressurePollDay = -1000f;
        private float _lastPressureGenerationDay = -1000f;
        private float _lastPressureGenerationAttemptDay = -1000f;
        private float _lastRetryDay = -1000f;
        private float _lastSuccessfulEvaluationDay = -1000f;
        private volatile bool _evaluationInFlight;
        private volatile bool _announcementPollInFlight;
        private volatile bool _pressurePollInFlight;
        private volatile bool _pressureGenerationInFlight;
        private float _pendingPressureGenerationDay = -1000f;
        private float _pendingEvaluationDay = -1000f;
        private bool _outageShown;
        private bool _providerQueueDeferred;
        private int _consecutiveEvaluationFailures;
        private string _lastError = string.Empty;
        private List<string> _processedPressureNoticeIds = new List<string>();
        private List<string> _processedPressureEffectIds = new List<string>();
        private List<string> _processedClanConflictNoticeIds = new List<string>();

        private bool EvaluationRetryPending => _providerQueueDeferred || !string.IsNullOrWhiteSpace(_lastError);

        public bool EvaluationInFlight => _evaluationInFlight;
        public bool AnnouncementPollInFlight => _announcementPollInFlight;
        public bool PressurePollInFlight => _pressurePollInFlight;
        public bool HasInFlightRequest =>
            _evaluationInFlight || _announcementPollInFlight
            || _pressurePollInFlight || _pressureGenerationInFlight;

        public override void RegisterEvents()
        {
            ReignServices.WorldDiplomacy = this;
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSessionLaunched);
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDailyTick);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, OnHourlyTick);
        }

        public override void SyncData(IDataStore dataStore)
        {
            dataStore.SyncData("_reignDiplomacy_lastEvaluationDay", ref _lastEvaluationDay);
            dataStore.SyncData("_reignDiplomacy_lastAnnouncementPollDay", ref _lastAnnouncementPollDay);
            dataStore.SyncData("_reignDiplomacy_lastPressurePollDay", ref _lastPressurePollDay);
            dataStore.SyncData("_reignDiplomacy_lastPressureGenerationDay",
                ref _lastPressureGenerationDay);
            dataStore.SyncData("_reignDiplomacy_lastPressureGenerationAttemptDay",
                ref _lastPressureGenerationAttemptDay);
            dataStore.SyncData("_reignDiplomacy_lastRetryDay", ref _lastRetryDay);
            dataStore.SyncData("_reignDiplomacy_providerQueueDeferred", ref _providerQueueDeferred);
            dataStore.SyncData("_reignDiplomacy_lastSuccessfulEvaluationDay", ref _lastSuccessfulEvaluationDay);
            dataStore.SyncData("_reignDiplomacy_processedPressureNotices", ref _processedPressureNoticeIds);
            dataStore.SyncData("_reignDiplomacy_processedPressureEffects", ref _processedPressureEffectIds);
            dataStore.SyncData("_reignDiplomacy_processedClanConflictNotices",
                ref _processedClanConflictNoticeIds);
            if (dataStore.IsLoading)
            {
                _processedPressureNoticeIds = _processedPressureNoticeIds ?? new List<string>();
                _processedPressureEffectIds = _processedPressureEffectIds ?? new List<string>();
                _processedClanConflictNoticeIds = _processedClanConflictNoticeIds
                    ?? new List<string>();
            }
        }

        private void OnSessionLaunched(CampaignGameStarter starter)
        {
            // Prepared by ReignCampaignPreparationCampaignBehavior.
        }

        internal void PrepareInitialState()
        {
            ReignDiplomacyPatches.CancelUnresolvedNpcDiplomacy();
            ReignServices.AI?.ImportNativeDiplomaticAgreements();
        }

        private void OnDailyTick()
        {
            if (ReignCampaignInitializationGate.IsPending
                || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress
                || TaleWorlds.CampaignSystem.Campaign.Current?.TimeControlMode == CampaignTimeControlMode.Stop
                || !IsEnabled() || ReignSaveSyncCoordinator.IsAlignmentPending)
            {
                return;
            }

            float now = CurrentDay();
            if (!ReignCampaignPreparationCampaignBehavior
                .AreAutonomousWorldSystemsUnlocked(now))
            {
                return;
            }
            TrySchedulePoliticalPressureGeneration(now);
            if (_evaluationInFlight)
            {
                RememberPendingEvaluationDay(now);
                return;
            }
            if (EvaluationRetryPending || now - _lastEvaluationDay < 0.9f)
            {
                return;
            }

            _lastEvaluationDay = now;
            _evaluationInFlight = true;
            _ = EvaluateAsync();
        }

        private void OnHourlyTick()
        {
            if (ReignCampaignInitializationGate.IsPending
                || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress
                || TaleWorlds.CampaignSystem.Campaign.Current?.TimeControlMode == CampaignTimeControlMode.Stop
                || !IsEnabled() || ReignSaveSyncCoordinator.IsAlignmentPending)
            {
                return;
            }

            float now = CurrentDay();
            if (!ReignCampaignPreparationCampaignBehavior
                .AreAutonomousWorldSystemsUnlocked(now))
            {
                return;
            }
            TrySchedulePoliticalPressureGeneration(now);
            if (_evaluationInFlight)
                RememberPendingEvaluationDay(now);
            if (!_evaluationInFlight && EvaluationRetryPending && now - _lastRetryDay >= 0.25f)
            {
                _lastRetryDay = now;
                _evaluationInFlight = true;
                _ = EvaluateAsync(true);
            }
            else if (!_evaluationInFlight && !EvaluationRetryPending
                && now - _lastEvaluationDay >= 0.9f)
            {
                // A model request can span several campaign days at maximum map
                // speed. DailyTick events that occur while it is in flight are
                // intentionally skipped, so the first following hourly tick must
                // catch the evaluation producer up instead of waiting another day.
                _lastEvaluationDay = now;
                _evaluationInFlight = true;
                _ = EvaluateAsync();
            }

            if (!_announcementPollInFlight && now - _lastAnnouncementPollDay >= 0.04f)
            {
                _lastAnnouncementPollDay = now;
                _announcementPollInFlight = true;
                _ = PollAnnouncementsAsync();
            }
            if (now - _lastPressurePollDay >= 0.04f
                && TryBeginPoliticalPressurePoll())
            {
                _lastPressurePollDay = now;
                _ = PollPoliticalPressureAsync();
            }

            TryShowNextAnnouncement();
        }

        private void TrySchedulePoliticalPressureGeneration(float now)
        {
            if (_pressureGenerationInFlight)
            {
                lock (_pressureGenerationLock)
                    _pendingPressureGenerationDay = Math.Max(
                        _pendingPressureGenerationDay, now);
                return;
            }
            if (now - _lastPressureGenerationDay < 0.9f
                || now - _lastPressureGenerationAttemptDay < 0.25f)
                return;
            _lastPressureGenerationAttemptDay = now;
            _pressureGenerationInFlight = true;
            _ = EvaluatePoliticalPressureAsync(now);
        }

        private async Task EvaluatePoliticalPressureAsync(float requestedDay)
        {
            var fence = ReignServerClient.RequestFence.Capture();
            string server = ReignServerEndpoint.ConfiguredBaseUrl();
            bool OwnsProducer() => ReferenceEquals(Instance, this) && fence.IsCurrentActionPoll()
                && server == ReignServerEndpoint.ConfiguredBaseUrl();
            try
            {
                ReignDiplomacyEvaluationResult result =
                    await ReignDiplomacyServerClient.EvaluatePoliticalPressureAsync(fence.SharedActivityGeneration, OwnsProducer)
                        .ConfigureAwait(false);
                if (!result.Ok)
                {
                    ReignLog.Warn("Political pressure producer deferred: "
                        + (string.IsNullOrWhiteSpace(result.Error)
                            ? result.Status : result.Error));
                    return;
                }
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (OwnsProducer()) _lastPressureGenerationDay = requestedDay;
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Political pressure producer failed: "
                    + ex.Message);
            }
            finally
            {
                _pressureGenerationInFlight = false;
                float pendingDay;
                lock (_pressureGenerationLock)
                {
                    pendingDay = _pendingPressureGenerationDay;
                    _pendingPressureGenerationDay = -1000f;
                }
                if (pendingDay - _lastPressureGenerationDay >= 0.9f)
                {
                    await ReignMainThread.InvokeAsync(() =>
                    {
                        if (OwnsProducer()) TrySchedulePoliticalPressureGeneration(pendingDay);
                    })
                        .ConfigureAwait(false);
                }
            }
        }

        private async Task EvaluateAsync(bool retry = false)
        {
            try
            {
                ReignDiplomacyEvaluationResult result = await ReignDiplomacyServerClient.EvaluateWorldDiplomacyAsync(retry).ConfigureAwait(false);
                if (!result.Ok)
                {
                    if (result.Status == "provider_queue_timeout")
                    {
                        _providerQueueDeferred = true;
                        return;
                    }
                    RecordEvaluationFailure(result.Error);
                    return;
                }

                _providerQueueDeferred = false;
                _lastError = string.Empty;
                _consecutiveEvaluationFailures = 0;
                _outageShown = false;
                _lastSuccessfulEvaluationDay = _lastEvaluationDay;
                if (!_announcementPollInFlight)
                {
                    _lastAnnouncementPollDay = _lastEvaluationDay;
                    _announcementPollInFlight = true;
                    await PollAnnouncementsAsync().ConfigureAwait(false);
                    await ReignMainThread.InvokeAsync(TryShowNextAnnouncement)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                if (ReignSaveSyncCoordinator.IsAlignmentPending)
                {
                    // Save Sync owns the campaign while it aligns an older native save. This is
                    // an expected deferral, not a diplomacy outage.
                    return;
                }
                RecordEvaluationFailure(ex.Message);
            }
            finally
            {
                _evaluationInFlight = false;
                float pendingDay;
                lock (_evaluationCatchUpLock)
                {
                    pendingDay = _pendingEvaluationDay;
                    _pendingEvaluationDay = -1000f;
                }
                if (!EvaluationRetryPending && pendingDay - _lastEvaluationDay >= 0.9f)
                {
                    await ReignMainThread.InvokeAsync(() =>
                    {
                        if (_evaluationInFlight)
                        {
                            RememberPendingEvaluationDay(pendingDay);
                            return;
                        }
                        _lastEvaluationDay = pendingDay;
                        _evaluationInFlight = true;
                        _ = EvaluateAsync();
                    }).ConfigureAwait(false);
                }
            }
        }

        private void RememberPendingEvaluationDay(float day)
        {
            lock (_evaluationCatchUpLock)
                _pendingEvaluationDay = Math.Max(_pendingEvaluationDay, day);
        }

        private void RecordEvaluationFailure(string error)
        {
            _providerQueueDeferred = false;
            _lastError = string.IsNullOrWhiteSpace(error)
                ? "The Reign diplomacy service did not return a usable response."
                : error;
            _consecutiveEvaluationFailures++;
            // A reused loopback connection can occasionally be closed between
            // requests even though the server is healthy. Hourly retry already
            // recovers that condition. Reserve the campaign-pausing inquiry for a
            // sustained outage so normal play and unattended World Tests are not
            // interrupted by one transient transport failure.
            if (_consecutiveEvaluationFailures >= OutageNotificationFailureThreshold)
                _ = ReignMainThread.InvokeAsync(ShowOutageOnce);
        }

        internal async Task SynchronizePublicAnnouncementsForDialogueAsync()
        {
            if (!await PollAnnouncementsAsync().ConfigureAwait(false))
                throw new InvalidOperationException("Public diplomatic announcements could not be synchronized yet.");
        }

        private async Task<bool> PollAnnouncementsAsync()
        {
            if (!await _publicAnnouncementSync.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false)) return false;
            _announcementPollInFlight = true;
            var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            CancellationToken deadlineToken = deadline.Token;
            try
            {
                var ownerRead = ReignMainThread.InvokeAsync(() => TaleWorlds.CampaignSystem.Campaign.Current);
                await AwaitPublicAnnouncementPhase(ownerRead, deadlineToken).ConfigureAwait(false);
                var owner = await ownerRead.ConfigureAwait(false);
                var fetch = ReignDiplomacyServerClient.FetchDiplomacyAnnouncementsAsync(publicHistory: true);
                await AwaitPublicAnnouncementPhase(fetch, deadlineToken).ConfigureAwait(false);
                List<ReignDiplomacyAnnouncement> announcements = await fetch.ConfigureAwait(false);
                var apply = ReignMainThread.InvokeAsync(() => {
                    deadlineToken.ThrowIfCancellationRequested();
                    if (Instance != this || owner != TaleWorlds.CampaignSystem.Campaign.Current)
                        throw new OperationCanceledException("Diplomatic announcements belong to a previous loaded campaign.");
                    if (ReignServices.News == null) throw new InvalidOperationException("Public news history is unavailable.");
                    foreach (var announcement in announcements.Where(x => x != null && x.IsValid))
                    {
                        deadlineToken.ThrowIfCancellationRequested();
                        ReignServices.News.RecordPublicDiplomacyAnnouncement(announcement);
                    }
                    lock (_announcementLock)
                    {
                        foreach (ReignDiplomacyAnnouncement announcement in announcements.Where(x => x != null && x.IsValid && !x.Acknowledged))
                            if (_knownAnnouncementIds.Add(announcement.EventId)) _pendingAnnouncements.Enqueue(announcement);
                    }
                });
                await AwaitPublicAnnouncementPhase(apply, deadlineToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Diplomacy announcement poll failed: " + ex.Message);
                return false;
            }
            finally
            {
                _announcementPollInFlight = false;
                deadline.Cancel();
                deadline.Dispose();
                // The captured token rejects any queued late callback before writes.
                _publicAnnouncementSync.Release();
            }
        }
        private static async Task AwaitPublicAnnouncementPhase(Task phase, CancellationToken cancellation)
        {
            var expired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellation.Register(() => expired.TrySetResult(true)))
            {
                if (await Task.WhenAny(phase, expired.Task).ConfigureAwait(false) != phase)
                {
                    _ = phase.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    throw new TimeoutException("Public diplomatic synchronization did not finish within eight seconds.");
                }
                await phase.ConfigureAwait(false);
            }
        }

        private async Task PollPoliticalPressureAsync()
        {
            try
            {
                var owner = await ReignMainThread.InvokeAsync(() => (
                    Fence: ReignServerClient.RequestFence.Capture(),
                    CampaignId: ReignServerClient.GetCampaignId(),
                    TimelineId: ReignServices.WorldHistory?.TimelineId ?? "main",
                    ConfiguredServer: ReignServerEndpoint.ConfiguredBaseUrl(),
                    ObservedDay: CampaignTime.Now.ToDays)).ConfigureAwait(false);
                bool OwnsPoll() => ReferenceEquals(Instance, this) && owner.Fence.IsCurrentActionPoll()
                    && owner.ConfiguredServer == ReignServerEndpoint.ConfiguredBaseUrl();
                await ReignRequestOwnership.EnsureAsync(OwnsPoll, "political pressure notice polling").ConfigureAwait(false);

                var pressure = await ReignDiplomacyServerClient.FetchPoliticalPressureNoticesAsync(
                    owner.CampaignId, owner.TimelineId, owner.Fence.SharedActivityGeneration, owner.ObservedDay, OwnsPoll)
                    .ConfigureAwait(false);
                bool OwnsPressure() => OwnsPoll() && ReignHttpTransport.IsAllowedPinnedOrigin(pressure.Origin);
                foreach (ReignPoliticalPressureNotice notice in pressure.Notices)
                {
                    var applied = await ReignMainThread.InvokeAsync(() =>
                    {
                        ReignRequestOwnership.Ensure(OwnsPressure, "political pressure notice application");
                        bool display = !_processedPressureNoticeIds.Contains(
                            notice.IncidentId, StringComparer.OrdinalIgnoreCase);
                        return (Receipts: ApplyPoliticalPressureNotice(notice, display), Day: CurrentDay());
                    }).ConfigureAwait(false);
                    await ReignDiplomacyServerClient.AcknowledgePoliticalPressureNoticeAsync(pressure.Origin,
                        owner.CampaignId, owner.TimelineId, owner.Fence.SharedActivityGeneration, notice.IncidentId,
                        applied.Day, applied.Receipts, OwnsPressure).ConfigureAwait(false);
                }

                await ReignRequestOwnership.EnsureAsync(OwnsPoll, "clan conflict notice polling").ConfigureAwait(false);
                var clan = await ReignDiplomacyServerClient.FetchClanConflictNoticesAsync(
                    owner.CampaignId, owner.TimelineId, owner.Fence.SharedActivityGeneration).ConfigureAwait(false);
                bool OwnsClan() => OwnsPoll() && ReignHttpTransport.IsAllowedPinnedOrigin(clan.Origin);
                foreach (ReignClanConflictNotice notice in clan.Notices)
                {
                    float day = await ReignMainThread.InvokeAsync(() =>
                    {
                        ReignRequestOwnership.Ensure(OwnsClan, "clan conflict notice application");
                        if (!_processedClanConflictNoticeIds.Contains(notice.IncidentId, StringComparer.OrdinalIgnoreCase))
                            ApplyClanConflictNotice(notice);
                        return CurrentDay();
                    }).ConfigureAwait(false);
                    await ReignDiplomacyServerClient.AcknowledgeClanConflictNoticeAsync(clan.Origin,
                        owner.CampaignId, owner.TimelineId, owner.Fence.SharedActivityGeneration,
                        notice.IncidentId, day, OwnsClan).ConfigureAwait(false);
                }
            }
            catch (ReignRequestOwnerAbandonedException) { }
            catch (Exception ex)
            {
                ReignLog.Warn("Political pressure notice poll failed: " + ex.Message);
            }
            finally
            {
                lock (_pressurePollLock)
                    _pressurePollInFlight = false;
            }
        }

        internal async Task PollPoliticalPressureForLiveHarnessAsync()
        {
            // Campaign time is stopped at a World Test checkpoint, so the
            // ordinary hourly poll cannot drain effects produced at the final
            // boundary. Join any poll already in flight, then perform one full
            // idempotent fetch/apply/receipt cycle without advancing time.
            while (!TryBeginPoliticalPressurePoll())
                await Task.Delay(50).ConfigureAwait(false);
            await PollPoliticalPressureAsync().ConfigureAwait(false);
        }

        private bool TryBeginPoliticalPressurePoll()
        {
            lock (_pressurePollLock)
            {
                if (_pressurePollInFlight) return false;
                _pressurePollInFlight = true;
                return true;
            }
        }

        private JArray ApplyPoliticalPressureNotice(
            ReignPoliticalPressureNotice notice, bool displayNotice = true)
        {
            JArray receipts = new JArray();
            foreach (ReignPoliticalPressureNativeEffect effect in notice.NativeEffects)
            {
                if (effect == null || string.IsNullOrWhiteSpace(effect.EffectId)) continue;
                if (_processedPressureEffectIds.Contains(effect.EffectId,
                    StringComparer.OrdinalIgnoreCase))
                {
                    receipts.Add(new JObject { ["effectId"] = effect.EffectId,
                        ["ok"] = true, ["before"] = -1, ["after"] = -1 });
                    continue;
                }
                bool ok = false;
                float before = -1f;
                float after = -1f;
                string error = string.Empty;
                try
                {
                    if (string.Equals(effect.EffectType, "settlement_loyalty",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        // Town.AllTowns excludes castle administration objects in
                        // Bannerlord. Political pressure intentionally targets both
                        // towns and castles, so resolve through the complete native
                        // settlement registry before reading its Town component.
                        Settlement settlement = Settlement.All.FirstOrDefault(x =>
                            x != null && string.Equals(x.StringId, effect.TargetId,
                                StringComparison.OrdinalIgnoreCase));
                        Town town = settlement?.Town;
                        if (town == null) throw new InvalidOperationException(
                            "Settlement " + effect.TargetId + " was not found.");
                        before = town.Loyalty;
                        town.Loyalty = MBMath.ClampFloat(before + effect.Amount, 0f, 100f);
                        after = town.Loyalty;
                        ok = true;
                    }
                    else throw new InvalidOperationException(
                        "Unsupported political pressure effect " + effect.EffectType + ".");
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    ReignLog.Warn("Political pressure native effect failed: " + error);
                }
                if (ok) AddBoundedProcessedId(_processedPressureEffectIds, effect.EffectId);
                receipts.Add(new JObject { ["effectId"] = effect.EffectId,
                    ["ok"] = ok, ["before"] = before, ["after"] = after,
                    ["error"] = error });
            }

            if (!displayNotice) return receipts;

            ReignServices.News?.ForeignRuling(notice);
            AddBoundedProcessedId(_processedPressureNoticeIds, notice.IncidentId);
            return receipts;
        }

        private void ApplyClanConflictNotice(ReignClanConflictNotice notice)
        {
            ReignServices.News?.ClanRuling(notice);
            AddBoundedProcessedId(_processedClanConflictNoticeIds, notice.IncidentId);
        }

        private static void AddBoundedProcessedId(List<string> values, string id)
        {
            if (values == null || string.IsNullOrWhiteSpace(id)
                || values.Contains(id, StringComparer.OrdinalIgnoreCase)) return;
            values.Add(id);
            if (values.Count > 2000) values.RemoveRange(0, values.Count - 2000);
        }

        public async Task<bool> WaitForAnnouncementAndShowForTestAsync(string eventId)
        {
            if (string.IsNullOrWhiteSpace(eventId))
            {
                return false;
            }

            for (int attempt = 0; attempt < 24; attempt++)
            {
                try
                {
                    List<ReignDiplomacyAnnouncement> announcements = await ReignDiplomacyServerClient.FetchDiplomacyAnnouncementsAsync().ConfigureAwait(false);
                    await ReignMainThread.InvokeAsync(() => {
                        foreach (var announcement in announcements.Where(x => x != null && x.IsValid))
                            ReignServices.News?.RecordPublicDiplomacyAnnouncement(announcement);
                    }).ConfigureAwait(false);
                    bool matched = false;
                    lock (_announcementLock)
                    {
                        foreach (ReignDiplomacyAnnouncement announcement in announcements.Where(x => x != null && x.IsValid))
                        {
                            if (_knownAnnouncementIds.Add(announcement.EventId))
                            {
                                _pendingAnnouncements.Enqueue(announcement);
                            }
                            if (string.Equals(announcement.EventId, eventId, StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                            }
                        }
                    }
                    if (matched)
                    {
                        await ReignMainThread.InvokeAsync(TryShowNextAnnouncement).ConfigureAwait(false);
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    ReignLog.Warn("Diplomacy debug announcement wait failed: " + ex.Message);
                }
                await Task.Delay(250).ConfigureAwait(false);
            }
            return false;
        }

        private void TryShowNextAnnouncement()
        {
            if (ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress
                || !ReignNewsClient.NewsOptionsConfirmed || ReignDiplomacyAnnouncementScreenManager.IsOpen || !CanOpenOnCampaignMap())
            {
                return;
            }

            ReignDiplomacyAnnouncement next = null;
            lock (_announcementLock)
            {
                if (_pendingAnnouncements.Count > 0)
                {
                    next = _pendingAnnouncements.Dequeue();
                }
            }

            if (next != null)
            {
                InformationManager.DisplayMessage(new InformationMessage("[Reign Herald] " + next.Title + ": " + next.Summary + "\n" + next.Terms));
                if (ReignNewsClient.NewsOptionsConfirmed && !ReignNewsClient.NewsOptions.Allows(Reign.Core.Contracts.World.ReignNewsCategories.Diplomacy))
                {
                    _ = AcknowledgeDiplomacyAnnouncementAndContinueAsync(next.EventId);
                    return;
                }
                ReignDiplomacyAnnouncementScreenManager.Open(
                    next,
                    () => _ = AcknowledgeDiplomacyAnnouncementAndContinueAsync(
                        next.EventId),
                    () =>
                    {
                        lock (_announcementLock)
                        {
                            _knownAnnouncementIds.Remove(next.EventId);
                        }
                        TryShowNextAnnouncement();
                    });
            }
        }

        internal async Task PollAndShowNextAnnouncementForLiveHarnessAsync()
        {
            if (!_announcementPollInFlight)
            {
                _announcementPollInFlight = true;
                await PollAnnouncementsAsync().ConfigureAwait(false);
            }
            await ReignMainThread.InvokeAsync(TryShowNextAnnouncement)
                .ConfigureAwait(false);
        }

        private async Task AcknowledgeDiplomacyAnnouncementAndContinueAsync(
            string eventId)
        {
            try
            {
                await ReignDiplomacyServerClient.AcknowledgeDiplomacyAnnouncementAsync(
                    eventId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Diplomacy announcement acknowledgement failed: "
                    + ex.Message);
                lock (_announcementLock)
                    _knownAnnouncementIds.Remove(eventId);
            }
            finally
            {
                await ReignMainThread.InvokeAsync(TryShowNextAnnouncement)
                    .ConfigureAwait(false);
            }
        }

        private void ShowOutageOnce()
        {
            if (_outageShown || string.IsNullOrWhiteSpace(_lastError)
                || _consecutiveEvaluationFailures < OutageNotificationFailureThreshold)
            {
                return;
            }

            _outageShown = true;
            InformationManager.ShowInquiry(new InquiryData(
                "Bannerlord Reign Diplomacy Paused",
                "Ruler-driven diplomacy could not reach the Reign AI service. No new NPC diplomatic decisions will occur until it recovers.\n\n" + _lastError + "\n\nLast successful evaluation: " + (_lastSuccessfulEvaluationDay < 0f ? "none in this save" : "campaign day " + _lastSuccessfulEvaluationDay.ToString("0.0")) + ".\n\nCheck the local server window and configured diplomacy model.",
                true,
                false,
                "Acknowledge",
                string.Empty,
                null,
                null), true);
        }

        private static bool CanOpenOnCampaignMap()
        {
            if (TaleWorlds.CampaignSystem.Campaign.Current == null || Mission.Current != null || CharacterObject.OneToOneConversationCharacter != null)
            {
                return false;
            }

            if (ReignIndividualChatScreenManager.IsOpen || ReignPartyChatScreenManager.IsOpen || ReignSocialEventScreenManager.IsOpen || ReignCorrespondenceScreenManager.IsOpen)
            {
                return false;
            }

            string topName = ScreenManager.TopScreen?.GetType().Name ?? string.Empty;
            return topName.IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool IsEnabled()
        {
            ReignSettings settings = ReignSettings.Instance;
            return (settings == null || settings.Enabled)
                && (settings == null || settings.AllowAutonomousWorldTicks)
                && (settings == null || settings.UseLocalServer)
                && (settings == null || settings.ExecuteDiplomacyActions);
        }

        private static float CurrentDay()
        {
            return TaleWorlds.CampaignSystem.Campaign.Current == null ? 0f : (float)CampaignTime.Now.ToDays;
        }
    }
}
