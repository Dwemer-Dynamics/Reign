using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Campaign;
using TaleWorlds.CampaignSystem;
using static Reign.Client.Platform.Integration.ReignServerClient;
using Reign.Client.Characters.Campaign;
using Reign.Client.Characters.Integration;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Dialogue.Integration
{
    internal static class ReignCommunicationClient
    {
        internal static int _communicationInFlight;
        private static DateTime _communicationNextPoll;
        private static string _communicationScope = "", _communicationGeneration = "";
        internal static string _communicationCampaign = "", _communicationTimeline = "";
        internal static readonly ReignCommunicationPollHold CommunicationPollHold = new ReignCommunicationPollHold();
        private static readonly CommunicationIdleWindow IdleWindow = new CommunicationIdleWindow();
        private static int _communicationPulseRequested;
        internal static string CommunicationPollScope() => GetCampaignId() + "|"
            + (ReignServices.WorldHistory?.TimelineId ?? "main") + "|"
            + (ReignCampaignInitializationGate.Snapshot().Value<string>("generationId") ?? "");

        internal static JObject CheckpointCommunicationPollHold(string token, int seconds, bool pulse)
        {
            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
            if (seconds != 0 && (campaign == null || campaign.TimeControlMode != CampaignTimeControlMode.Stop))
                throw new InvalidOperationException("Periodic poll holds require a paused campaign.");
            string scope = campaign == null ? "" : CommunicationPollScope();
            bool released = false;
            if (seconds == 0) released = CommunicationPollHold.Release(campaign, scope, token, DateTime.UtcNow);
            else CommunicationPollHold.Acquire(campaign, scope, token, seconds, DateTime.UtcNow);
            if (campaign != null && (pulse || released)) RequestCommunicationPulse();
            return new JObject { ["version"] = 1, ["held"] = CommunicationPollHold.Active(campaign, scope, DateTime.UtcNow),
                ["untilUtc"] = CommunicationPollHold.UntilUtc, ["released"] = released,
                ["inFlightClearedByHold"] = false, ["queuesCleared"] = false };
        }

        public static void RequestCommunicationPulse()
        {
            Interlocked.Exchange(ref _communicationPulseRequested, 1);
            _communicationNextPoll = DateTime.MinValue;
            PulseCommunications();
        }
        internal static void ApplyCommunicationCloseWork(JObject response)
        {
            var lives = ReignServices.NpcLives;
            if (response.Value<string>("communicationCampaignId") == GetCampaignId()
                && response.Value<string>("communicationTimelineId") == (ReignServices.WorldHistory?.TimelineId ?? "main")
                && lives != null && lives.Generation.Length > 0 && response.Value<string>("communicationGeneration") == lives.Generation
                && response["communicationHostReservations"] is JArray hosts)
                lives.ReconcileCommunicationHosts(hosts);
            RequestCommunicationPulse();
        }

        // The game thread freezes presence; encoding and HTTP run on a worker.
        public static void PulseCommunications()
        {
            bool requested = Volatile.Read(ref _communicationPulseRequested) != 0;
            if (CommunicationPollHold.HasLease && CommunicationPollHold.Suppresses(TaleWorlds.CampaignSystem.Campaign.Current,
                CommunicationPollScope(), DateTime.UtcNow, requested,
                ReignServices.NpcLives?.HasPendingCommunicationReceipts == true)) return;
            if ((!requested && DateTime.UtcNow < _communicationNextPoll) || ReignSaveSyncCoordinator.IsAlignmentPending
                || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress || ReignCampaignInitializationGate.IsPending
                || TaleWorlds.CampaignSystem.Campaign.Current == null || Hero.MainHero == null || Interlocked.CompareExchange(ref _communicationInFlight, 1, 0) != 0) return;
            requested = Interlocked.Exchange(ref _communicationPulseRequested, 0) != 0;
            ReignPersonalGossipClient.PersonalGossipPresenceSnapshot snapshot = null;
            try
            {
                var owner = TaleWorlds.CampaignSystem.Campaign.Current;
                var now = DateTime.UtcNow;
                _communicationNextPoll = now.AddSeconds(10);
                string scope = CommunicationPollScope();
                if (IdleWindow.CanProbe(owner, scope, _communicationGeneration, Hero.MainHero.StringId,
                    CampaignTime.Now.ToDays, now, requested, ReignServices.NpcLives?.HasPendingCommunicationReceipts == true))
                {
                    var probe = ReignNpcLivesClient.CaptureNpcLivesContext(_communicationGeneration);
                    probe["checkIdle"] = true;
                    _ = ProbeCommunicationAsync(owner, scope, probe);
                    return;
                }
                IdleWindow.Clear();
                snapshot = ReignPersonalGossipClient.CapturePersonalGossipPresence();
                if (_communicationScope != scope) { _communicationScope = scope; _communicationGeneration = ""; }
                _communicationCampaign = snapshot.CampaignId; _communicationTimeline = snapshot.Timeline;
                var context = ReignNpcLivesClient.CaptureNpcLivesContext(_communicationGeneration);
                _ = PumpCommunicationAsync(snapshot, context, scope, owner);
            }
            catch
            {
                snapshot?.DisposeCapture();
                Interlocked.Exchange(ref _communicationInFlight, 0);
                _communicationNextPoll = DateTime.UtcNow.AddSeconds(10);
            }
        }

        private static async Task ProbeCommunicationAsync(object owner, string scope, JObject probe)
        {
            bool Current() => ReferenceEquals(owner, TaleWorlds.CampaignSystem.Campaign.Current)
                && !ReignCampaignInitializationGate.IsPending && !ReignSaveSyncCoordinator.IsAlignmentPending
                && !ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress && CommunicationPollScope() == scope;
            JObject response = null;
            try
            {
                response = await PostJsonAsync("/communications/scope", probe,
                    () => ReignMainThread.InvokeAsync(Current)).ConfigureAwait(false);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Reign communication scope: " + ex.Message); }
            finally
            {
                try
                {
                    await ReignMainThread.InvokeAsync(() =>
                    {
                        if (Current() && response?.Value<bool?>("ok") == true
                            && response.Value<string>("generation") == _communicationGeneration
                            && response.Value<bool?>("communicationIdle") == true
                            && IdleWindow.CanProbe(owner, scope, _communicationGeneration, Hero.MainHero?.StringId,
                                CampaignTime.Now.ToDays, DateTime.UtcNow, false, ReignServices.NpcLives?.HasPendingCommunicationReceipts == true))
                            return;
                        // Re-enter the normal gated path on the next frame. Never
                        // dispatch with an old snapshot or consume a concurrent pulse.
                        IdleWindow.Clear();
                        _communicationNextPoll = DateTime.MinValue;
                    }).ConfigureAwait(false);
                }
                finally { Interlocked.Exchange(ref _communicationInFlight, 0); }
            }
        }

        private static async Task PumpCommunicationAsync(ReignPersonalGossipClient.PersonalGossipPresenceSnapshot snapshot, JObject payload, string scope, object owner)
        {
            bool Current() => ReferenceEquals(owner, TaleWorlds.CampaignSystem.Campaign.Current)
                && _communicationScope == scope && ReignPersonalGossipClient.PersonalGossipSnapshotCurrent(snapshot);
            try
            {
                if (string.IsNullOrEmpty(payload.Value<string>("generation")))
                {
                    var boot = await PostJsonAsync("/communications/scope", payload,
                        () => ReignMainThread.InvokeAsync(Current)).ConfigureAwait(false);
                    if (boot.Value<bool?>("ok") != true) return;
                    payload["generation"] = boot.Value<string>("generation") ?? "";
                }
                payload["gossipPresence"] = await ReignPersonalGossipClient.EncodePersonalGossipPresenceAsync(snapshot).ConfigureAwait(false);
                var response = await PostJsonAsync("/communications/tick", payload,
                    () => ReignMainThread.InvokeAsync(Current)).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (!Current()) return;
                    if (response.Value<string>("generation") is string generation) _communicationGeneration = generation;
                    if (response.Value<bool?>("ok") != true) return;
                    var lives = ReignServices.NpcLives;
                    if (lives == null || lives.Generation != _communicationGeneration) return;
                    if (response["hostReservations"] is JArray hosts) lives.ReconcileCommunicationHosts(hosts);
                    foreach (var work in (response["summons"] as JArray ?? new JArray()).Children<JObject>())
                        lives.StartCommunicationSummons(work);
                    if (response.Value<bool?>("communicationIdle") == true
                        && payload.Value<string>("generation") == _communicationGeneration
                        && response["hostReservations"] is JArray { Count: 0 } && response["summons"] is JArray { Count: 0 })
                        IdleWindow.Acknowledge(owner, scope, _communicationGeneration, payload.Value<string>("playerId"),
                            snapshot.WorldDay, DateTime.UtcNow);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The durable server outbox and native receipt queue own retries.
                System.Diagnostics.Debug.WriteLine("Reign communication: " + ex.Message);
            }
            finally { snapshot.DisposeCapture(); Interlocked.Exchange(ref _communicationInFlight, 0); }
        }
    }
}
