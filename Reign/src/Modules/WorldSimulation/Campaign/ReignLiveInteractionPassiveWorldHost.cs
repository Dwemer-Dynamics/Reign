using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.UI;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapNotificationTypes;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Reign.Client.Characters.Integration;
using Reign.Client.Dialogue.Integration;
using Reign.Client.Diplomacy.Campaign;
using Reign.Client.Diplomacy.UI;
using Reign.Client.KingdomEvents.Campaign;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.Relationships.Campaign;
using Reign.Client.WorldSimulation.Domain;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.WorldSimulation.Campaign
{
    public static partial class ReignLiveInteractionTestHost
    {
        private const int RestoreWindowCommand = 9;
        private static ReignPassiveWorldAdvanceBoundary _passiveWorldAdvanceBoundary;

        private static void EnforcePassiveWorldAdvanceBoundary(TaleWorlds.CampaignSystem.Campaign campaign)
        {
            var boundary = _passiveWorldAdvanceBoundary;
            if (boundary == null) return;
            if (!boundary.Owns(campaign, _activeRunId))
            {
                _passiveWorldAdvanceBoundary = null;
                return;
            }
            // ApplicationTick runs even while an HTTP cancellation/status request waits.
            // Keep the clock stopped until this exact command has finished its cleanup.
            if (boundary.Observe(campaign, _activeRunId, CampaignTime.Now.ToDays, DateTime.UtcNow))
                PausePassiveWorldCampaign(campaign);
        }

        private static void PausePassiveWorldCampaign(TaleWorlds.CampaignSystem.Campaign campaign)
        {
            if (campaign == null) return;
            campaign.TimeControlMode = CampaignTimeControlMode.Stop;
            ReignDiplomacyAnnouncementScreenManager.KeepCampaignPausedForLiveHarness();
        }
        private const string NativeDiplomacyNoticeConfirmation =
            "acknowledge Bannerlord diplomacy notices on disposable save";
        private static readonly FieldInfo NativeMapNoticesField =
            typeof(CampaignInformationManager).GetField("_mapNotices",
                BindingFlags.Instance | BindingFlags.NonPublic);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr windowHandle, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr windowHandle);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr windowHandle);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(
            IntPtr windowHandle,
            out uint processId);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(
            uint sourceThreadId,
            uint targetThreadId,
            bool attach);

        private static async Task<LiveCommandResult> ExecutePassiveWorldCommandAsync(JObject command)
        {
            string operation = (command?.Value<string>("operation") ?? string.Empty).Trim().ToLowerInvariant();
            if (operation == "world_advance")
                return await PassiveWorldAdvanceAsync(command).ConfigureAwait(false);
            if (operation == "world_acknowledge_diplomacy_announcement")
                return await PassiveWorldAcknowledgeDiplomacyAnnouncementAsync(command)
                    .ConfigureAwait(false);
            if (operation == "world_acknowledge_native_diplomacy_notices")
                return await PassiveWorldAcknowledgeNativeDiplomacyNoticesAsync(command)
                    .ConfigureAwait(false);
            if (operation == "world_drain_political_pressure")
                return await PassiveWorldDrainPoliticalPressureAsync()
                    .ConfigureAwait(false);
            if (operation == "world_delete_checkpoint")
                return await PassiveWorldDeleteCheckpointAsync(command)
                    .ConfigureAwait(false);
            return await ReignMainThread.InvokeAsync(() =>
            {
                try
                {
                    switch (operation)
                    {
                        case "world_time_control":
                            if (command["campaignTestSource"] is JObject source && !CheckpointSourceMatches(source))
                                return LiveCommandResult.Failed("The loaded campaign-test source changed before the native drain.");
                        {
                            if (command["periodicCommunicationHoldSeconds"] != null)
                            {
                                // Existing armed passive-world command and exact Current gates still apply.
                                if (command.Value<string>("timeMode") != "stop")
                                    throw new InvalidOperationException("A checkpoint hold cannot advance campaign time.");
                                int holdSeconds = command.Value<int>("periodicCommunicationHoldSeconds");
                                if (!_armed || command.Value<string>("gameInstanceId") != GameInstanceId
                                    || (holdSeconds != 0 && (command.Value<string>("periodicCommunicationExpectedSaveName") != ActiveSaveName()
                                        || string.IsNullOrEmpty(command.Value<string>("periodicCommunicationExpectedSaveName"))
                                        || command.Value<string>("periodicCommunicationExpectedTimeline") != (ReignServices.WorldHistory?.TimelineId ?? "main"))))
                                    throw new InvalidOperationException("A checkpoint hold requires the armed exact native instance, save and timeline.");
                                var hold = ReignCommunicationClient.CheckpointCommunicationPollHold(
                                    command.Value<string>("periodicCommunicationHoldToken"),
                                    holdSeconds,
                                    command.Value<bool?>("communicationPulse") == true);
                                return LiveCommandResult.Completed("Periodic communication checkpoint scheduling updated.", hold);
                            }
                            LiveCommandResult result = SocialBalanceTimeControl(command, "passive-world test campaign");
                            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
                            if (result.Status == "completed" && campaign?.TimeControlMode == CampaignTimeControlMode.Stop)
                                PausePassiveWorldCampaign(campaign);
                            return result;
                        }
                        case "world_snapshot":
                            return PassiveWorldSnapshot(command);
                        case "world_economy_test":
                        {
                            var evidence = Reign.Client.WorldSimulation.Economy.ReignWarEconomyTestHost.Run(command, GameInstanceId);
                            return evidence.Value<bool?>("ok") == true
                                ? LiveCommandResult.Completed("Economy evidence captured.", evidence)
                                : LiveCommandResult.Failed("Economy evidence did not satisfy the requested assertion.", evidence);
                        }
                        default:
                            return LiveCommandResult.Failed(
                                "Unsupported passive-world operation '" + operation + "'.");
                    }
                }
                catch (Exception ex)
                {
                    if (operation == "world_economy_test")
                        Reign.Client.Platform.Integration.ReignLog.Exception("Native war economy observation", ex);
                    return LiveCommandResult.Failed(
                        "Passive-world native command failed: " + ex.Message);
                }
            }).ConfigureAwait(false);
        }

        private static async Task<LiveCommandResult> PassiveWorldAdvanceAsync(JObject command)
        {
            double startDay = await ReignMainThread.InvokeAsync(
                () => CampaignTime.Now.ToDays).ConfigureAwait(false);
            double requestedTarget = command.Value<double?>("targetWorldDay")
                ?? (startDay + Math.Max(0d, command.Value<double?>("days") ?? 1d));
            double targetDay = Math.Max(startDay, requestedTarget);
            int timeoutSeconds = Math.Max(30,
                Math.Min(21600, command.Value<int?>("timeoutSeconds") ?? 7200));
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            ReignPassiveWorldAdvanceBoundary boundary = null;

            try
            {
                int focusAttempts = 1;
                int focusSuccesses = TryFocusBannerlordWindowForLiveAdvance() ? 1 : 0;
                int escapeMenuRecoveryCount = 0;

                _activeMode = "passive_world";
                _autoAcknowledgeDiplomacyAnnouncements = true;
                JObject startCommand = new JObject(command)
                {
                    ["timeMode"] = "fast",
                    ["settlementWait"] = true,
                    ["autoAcknowledgeDiplomacyAnnouncements"] = true
                };
                LiveCommandResult started = await ReignMainThread.InvokeAsync(() =>
                {
                    if (command["campaignTestSource"] is JObject source
                        && (!CheckpointSourceMatches(source) || string.IsNullOrWhiteSpace(source.Value<string>("sourcePointId"))))
                        return LiveCommandResult.Failed("The loaded campaign-test checkpoint changed before native advancement.");
                    if (CloseNativeMapEscapeMenuIfOpen()) escapeMenuRecoveryCount++;
                    LiveCommandResult startResult = SocialBalanceTimeControl(startCommand,
                        "passive-world test campaign");
                    if (startResult.Status == "completed")
                    {
                        // Arm only after the existing disposable-campaign checks pass,
                        // in the same main-thread callback that starts native waiting.
                        boundary = new ReignPassiveWorldAdvanceBoundary(
                            TaleWorlds.CampaignSystem.Campaign.Current,
                            command.Value<string>("runId"), targetDay, deadline);
                        _passiveWorldAdvanceBoundary = boundary;
                        EnforcePassiveWorldAdvanceBoundary(TaleWorlds.CampaignSystem.Campaign.Current);
                    }
                    return startResult;
                }).ConfigureAwait(false);
                if (started.Status != "completed") return started;

                double currentDay = startDay;
                int announcementsAcknowledged = 0;
                int kingdomEventAnnouncementsAcknowledged = 0;
                int nativeDiplomacyNoticesAcknowledged = 0;
                int mailInquiriesAcknowledged = 0;
                int timeModeReassertions = 0;
                var governmentNewsObserved = new HashSet<string>(StringComparer.Ordinal);
                double lastProgressDay = startDay;
                DateTime lastProgressUtc = DateTime.UtcNow;
                DateTime nextFocusRecoveryUtc = DateTime.UtcNow.AddSeconds(2);
                DateTime nextCancellationCheckUtc = DateTime.MinValue;
                while (currentDay + 0.000001d < targetDay)
                {
                    if (DateTime.UtcNow >= nextCancellationCheckUtc)
                    {
                        nextCancellationCheckUtc = DateTime.UtcNow.AddMilliseconds(500);
                        string runId = command.Value<string>("runId") ?? string.Empty;
                        try
                        {
                            JObject status = await ReignLiveTestServerClient
                                .GetLiveTestRunStatusAsync(runId).ConfigureAwait(false);
                            if (status.Value<bool?>("cancelRequested") == true
                                || string.Equals(status.Value<string>("status"),
                                    "cancelled", StringComparison.OrdinalIgnoreCase))
                            {
                                await ReignMainThread.InvokeAsync(() =>
                                {
                                    TaleWorlds.CampaignSystem.Campaign campaign =
                                        TaleWorlds.CampaignSystem.Campaign.Current;
                                    PausePassiveWorldCampaign(campaign);
                                    return true;
                                }).ConfigureAwait(false);
                                return LiveCommandResult.Cancelled(
                                    "Passive-world advancement was cancelled and campaign time was paused.",
                                    new JObject
                                    {
                                        ["startWorldDay"] = startDay,
                                        ["targetWorldDay"] = targetDay,
                                        ["worldDay"] = currentDay
                                    });
                            }
                        }
                        catch (Exception ex)
                        {
                            ReignLog.Warn("Passive-world cancellation check deferred: "
                                + ex.Message);
                        }
                    }

                    if (DateTime.UtcNow >= deadline)
                    {
                        await ReignMainThread.InvokeAsync(() =>
                        {
                            TaleWorlds.CampaignSystem.Campaign campaign =
                                TaleWorlds.CampaignSystem.Campaign.Current;
                            PausePassiveWorldCampaign(campaign);
                            return true;
                        }).ConfigureAwait(false);
                        return LiveCommandResult.Failed(
                            "Timed out while advancing the passive-world campaign at day "
                            + currentDay.ToString("0.###") + ".");
                    }

                    JObject observation = await ReignMainThread.InvokeAsync(() =>
                    {
                        bool escapeMenuRecovered = CloseNativeMapEscapeMenuIfOpen();
                        bool acknowledged = ReignDiplomacyAnnouncementScreenManager
                            .TryAcknowledgeForLiveHarness(true, out string eventId, _observeGovernmentNews);
                        string governmentNewsEventId = ReignDiplomacyAnnouncementScreenManager.ActiveGovernmentNewsEventId;
                        bool holdForGovernmentNews = Reign.Core.Contracts.World.PassiveWorldAnnouncementPolicy
                            .ShouldHoldClock(_observeGovernmentNews, ReignDiplomacyAnnouncementScreenManager.IsGovernmentNewsOpen);
                        bool kingdomEventAcknowledged = ReignKingdomEventsCampaignBehavior
                            .TryAcknowledgeAnnouncementForLiveHarness(out string kingdomEventId);
                        bool mailInquiryAcknowledged = ReignRelationshipCampaignBehavior
                            .TryAcknowledgeMailInquiryForLiveHarness();
                        int nativeDiplomacyNotices =
                            AcknowledgeNativeDiplomacyMapNotices();
                        TaleWorlds.CampaignSystem.Campaign campaign =
                            TaleWorlds.CampaignSystem.Campaign.Current;
                        EnforcePassiveWorldAdvanceBoundary(campaign);
                        bool boundaryStopped = boundary.TargetReached || boundary.TimedOut;
                        bool timeModeReasserted = false;
                        GameMenu waitMenu = campaign?.CurrentMenuContext?.GameMenu;
                        if (holdForGovernmentNews && campaign != null)
                            campaign.TimeControlMode = CampaignTimeControlMode.Stop;
                        if (!boundaryStopped && campaign != null && !holdForGovernmentNews && waitMenu?.IsWaitMenu == true
                            && campaign.TimeControlMode != CampaignTimeControlMode.UnstoppableFastForward)
                        {
                            // Native settlement waiting owns UnstoppableFastForward.
                            // Production announcements and menus can pause it while
                            // leaving IsWaitActive set, so restart the native wait
                            // instead of replacing its mode with a stoppable mode.
                            waitMenu.StartWait();
                            timeModeReasserted = true;
                        }
                        else if (!boundaryStopped && campaign != null && !holdForGovernmentNews && waitMenu?.IsWaitMenu != true
                            && campaign.TimeControlMode != CampaignTimeControlMode.StoppableFastForward)
                        {
                            campaign.TimeControlMode = CampaignTimeControlMode.StoppableFastForward;
                            timeModeReasserted = true;
                        }
                        return new JObject
                        {
                            ["worldDay"] = CampaignTime.Now.ToDays,
                            ["acknowledged"] = acknowledged,
                            ["governmentNewsHeld"] = holdForGovernmentNews,
                            ["governmentNewsEventId"] = holdForGovernmentNews ? governmentNewsEventId : string.Empty,
                            ["kingdomEventAcknowledged"] = kingdomEventAcknowledged,
                            ["kingdomEventId"] = kingdomEventId,
                            ["mailInquiryAcknowledged"] = mailInquiryAcknowledged,
                            ["nativeDiplomacyNoticesAcknowledged"] =
                                nativeDiplomacyNotices,
                            ["eventId"] = eventId,
                            ["escapeMenuRecovered"] = escapeMenuRecovered,
                            ["timeModeReasserted"] = timeModeReasserted
                        };
                    }).ConfigureAwait(false);
                    currentDay = observation.Value<double?>("worldDay") ?? currentDay;
                    string observedGovernmentNewsId = observation.Value<string>("governmentNewsEventId") ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(observedGovernmentNewsId) && governmentNewsObserved.Count < 32)
                        governmentNewsObserved.Add(observedGovernmentNewsId);
                    if (currentDay > lastProgressDay + 0.000001d)
                    {
                        lastProgressDay = currentDay;
                        lastProgressUtc = DateTime.UtcNow;
                    }
                    if (observation.Value<bool?>("acknowledged") == true)
                        announcementsAcknowledged++;
                    if (observation.Value<bool?>("kingdomEventAcknowledged") == true)
                        kingdomEventAnnouncementsAcknowledged++;
                    if (observation.Value<bool?>("mailInquiryAcknowledged") == true)
                        mailInquiriesAcknowledged++;
                    nativeDiplomacyNoticesAcknowledged += Math.Max(0,
                        observation.Value<int?>("nativeDiplomacyNoticesAcknowledged") ?? 0);
                    if (observation.Value<bool?>("timeModeReasserted") == true)
                        timeModeReassertions++;
                    if (observation.Value<bool?>("escapeMenuRecovered") == true)
                        escapeMenuRecoveryCount++;
                    if (DateTime.UtcNow >= nextFocusRecoveryUtc
                        && DateTime.UtcNow - lastProgressUtc >= TimeSpan.FromSeconds(2))
                    {
                        nextFocusRecoveryUtc = DateTime.UtcNow.AddSeconds(2);
                        focusAttempts++;
                        if (TryFocusBannerlordWindowForLiveAdvance()) focusSuccesses++;
                    }
                    await Task.Delay(50).ConfigureAwait(false);
                }

                LiveCommandResult stopped = await ReignMainThread.InvokeAsync(() =>
                {
                    TaleWorlds.CampaignSystem.Campaign campaign =
                        TaleWorlds.CampaignSystem.Campaign.Current;
                    if (campaign == null)
                        return LiveCommandResult.Failed("The campaign closed during passive-world advancement.");
                    PausePassiveWorldCampaign(campaign);
                    return LiveCommandResult.Completed(
                        "Reached and paused at the passive-world checkpoint.",
                        new JObject
                        {
                            ["startWorldDay"] = startDay,
                            ["targetWorldDay"] = targetDay,
                            ["worldDay"] = CampaignTime.Now.ToDays,
                            ["announcementsAcknowledged"] = announcementsAcknowledged,
                            ["observeGovernmentNews"] = _observeGovernmentNews,
                            ["governmentNewsObservedEventIds"] = new JArray(governmentNewsObserved),
                            ["governmentNewsObservedLimit"] = 32,
                            ["kingdomEventAnnouncementsAcknowledged"] =
                                kingdomEventAnnouncementsAcknowledged,
                            ["nativeDiplomacyNoticesAcknowledged"] =
                                nativeDiplomacyNoticesAcknowledged,
                            ["mailInquiriesAcknowledged"] = mailInquiriesAcknowledged,
                            ["timeModeReassertions"] = timeModeReassertions,
                            ["focusAttempts"] = focusAttempts,
                            ["focusSuccesses"] = focusSuccesses,
                            ["escapeMenuRecoveryCount"] = escapeMenuRecoveryCount,
                            ["localBoundaryReached"] = boundary.TargetReached,
                            ["localBoundaryTimedOut"] = boundary.TimedOut,
                            ["timeMode"] = campaign.TimeControlMode.ToString(),
                            ["settlementId"] = Hero.MainHero?.CurrentSettlement?.StringId ?? string.Empty
                        });
                }).ConfigureAwait(false);
                return stopped;
            }
            finally
            {
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_passiveWorldAdvanceBoundary, boundary))
                    {
                        var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
                        if (boundary != null && boundary.Owns(campaign, _activeRunId))
                            PausePassiveWorldCampaign(campaign);
                        _passiveWorldAdvanceBoundary = null;
                    }
                    return true;
                }).ConfigureAwait(false);
            }
        }

        private static bool CloseNativeMapEscapeMenuIfOpen()
        {
            Type mapScreenType = Type.GetType(
                "SandBox.View.Map.MapScreen, SandBox.View", false);
            object mapScreen = mapScreenType?
                .GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?
                .GetValue(null, null);
            PropertyInfo openProperty = mapScreenType?
                .GetProperty("IsEscapeMenuOpened",
                    BindingFlags.Public | BindingFlags.Instance);
            if (mapScreen == null || openProperty == null
                || !(openProperty.GetValue(mapScreen, null) is bool isOpen)
                || !isOpen)
                return false;

            MethodInfo closeMethod = mapScreenType.GetMethod("CloseEscapeMenu",
                BindingFlags.Public | BindingFlags.Instance);
            if (closeMethod == null)
                throw new InvalidOperationException(
                    "Bannerlord's native map Escape menu could not be closed for guarded advancement.");
            closeMethod.Invoke(mapScreen, null);
            return true;
        }

        private static bool TryFocusBannerlordWindowForLiveAdvance()
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    process.Refresh();
                    IntPtr windowHandle = process.MainWindowHandle;
                    if (windowHandle == IntPtr.Zero) return false;

                    IntPtr foregroundWindow = GetForegroundWindow();
                    if (foregroundWindow == windowHandle) return true;

                    uint bannerlordProcessId;
                    uint bannerlordThreadId = GetWindowThreadProcessId(
                        windowHandle,
                        out bannerlordProcessId);
                    uint foregroundProcessId;
                    uint foregroundThreadId = foregroundWindow == IntPtr.Zero
                        ? 0u
                        : GetWindowThreadProcessId(foregroundWindow,
                            out foregroundProcessId);
                    bool inputAttached = foregroundThreadId != 0u
                        && bannerlordThreadId != 0u
                        && foregroundThreadId != bannerlordThreadId
                        && AttachThreadInput(foregroundThreadId,
                            bannerlordThreadId, true);
                    try
                    {
                        ShowWindowAsync(windowHandle, RestoreWindowCommand);
                        BringWindowToTop(windowHandle);
                        SetForegroundWindow(windowHandle);
                        return GetForegroundWindow() == windowHandle;
                    }
                    finally
                    {
                        if (inputAttached)
                            AttachThreadInput(foregroundThreadId,
                                bannerlordThreadId, false);
                    }
                }
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Passive-world focus recovery deferred: " + ex.Message);
                return false;
            }
        }

        private static async Task<LiveCommandResult>
            PassiveWorldAcknowledgeDiplomacyAnnouncementAsync(JObject command)
        {
            ReignWorldDiplomacyCampaignBehavior behavior =
                ReignServices.WorldDiplomacy;
            if (behavior != null)
                await behavior.PollAndShowNextAnnouncementForLiveHarnessAsync()
                    .ConfigureAwait(false);
            return await ReignMainThread.InvokeAsync(() =>
            {
                bool acknowledged = ReignDiplomacyAnnouncementScreenManager
                    .TryAcknowledgeForLiveHarness(false, out string eventId,
                        command.Value<bool?>("observeGovernmentNews") == true);
                bool governmentNewsHeld = command.Value<bool?>("observeGovernmentNews") == true
                    && ReignDiplomacyAnnouncementScreenManager.IsGovernmentNewsOpen;
                return LiveCommandResult.Completed(
                    acknowledged
                        ? "Acknowledged the active Reign diplomacy announcement."
                        : governmentNewsHeld ? "Government news is open for manual observation."
                        : "No Reign diplomacy announcement was open.",
                    new JObject
                    {
                        ["acknowledged"] = acknowledged,
                        ["governmentNewsHeld"] = governmentNewsHeld,
                        ["governmentNewsEventId"] = ReignDiplomacyAnnouncementScreenManager.ActiveGovernmentNewsEventId,
                        ["eventId"] = eventId
                    });
            }).ConfigureAwait(false);
        }

        private static async Task<LiveCommandResult>
            PassiveWorldAcknowledgeNativeDiplomacyNoticesAsync(JObject command)
        {
            string confirmation = command?.Value<string>("confirmation") ?? string.Empty;
            if (!string.Equals(confirmation, NativeDiplomacyNoticeConfirmation,
                StringComparison.Ordinal))
            {
                return LiveCommandResult.Failed(
                    "Native Bannerlord diplomacy notices require the exact disposable-save confirmation.",
                    new JObject
                    {
                        ["requiredConfirmation"] = NativeDiplomacyNoticeConfirmation
                    });
            }

            return await ReignMainThread.InvokeAsync(() =>
            {
                int acknowledged = AcknowledgeNativeDiplomacyMapNotices();
                return LiveCommandResult.Completed(
                    acknowledged > 0
                        ? "Acknowledged Bannerlord's pending war/peace map notice(s)."
                        : "No Bannerlord war/peace map notice was pending.",
                    new JObject
                    {
                        ["acknowledged"] = acknowledged,
                        ["remaining"] = CountNativeDiplomacyMapNotices(),
                        ["worldDay"] = CampaignTime.Now.ToDays
                    });
            }).ConfigureAwait(false);
        }

        private static int AcknowledgeNativeDiplomacyMapNotices()
        {
            List<InformationData> notices = NativeMapNotices();
            if (notices == null || notices.Count == 0) return 0;

            InformationData[] diplomacyNotices = notices
                .Where(IsNativeDiplomacyMapNotice)
                .ToArray();
            foreach (InformationData notice in diplomacyNotices)
                MBInformationManager.MapNoticeRemoved(notice);
            return diplomacyNotices.Length;
        }

        private static int CountNativeDiplomacyMapNotices()
        {
            List<InformationData> notices = NativeMapNotices();
            return notices?.Count(IsNativeDiplomacyMapNotice) ?? 0;
        }

        private static List<InformationData> NativeMapNotices()
        {
            CampaignInformationManager manager =
                TaleWorlds.CampaignSystem.Campaign.Current?.CampaignInformationManager;
            return manager == null || NativeMapNoticesField == null
                ? null
                : NativeMapNoticesField.GetValue(manager) as List<InformationData>;
        }

        private static bool IsNativeDiplomacyMapNotice(InformationData notice)
        {
            return notice is WarMapNotification || notice is PeaceMapNotification;
        }

        private static async Task<LiveCommandResult>
            PassiveWorldDrainPoliticalPressureAsync()
        {
            ReignWorldDiplomacyCampaignBehavior behavior =
                ReignServices.WorldDiplomacy;
            if (behavior == null)
                return LiveCommandResult.Failed(
                    "The Reign diplomacy campaign behavior is not available.");

            await behavior.PollPoliticalPressureForLiveHarnessAsync()
                .ConfigureAwait(false);
            double worldDay = await ReignMainThread.InvokeAsync(
                () => CampaignTime.Now.ToDays).ConfigureAwait(false);
            return LiveCommandResult.Completed(
                "Drained pending Reign political-pressure effects while campaign time remained paused.",
                new JObject { ["worldDay"] = worldDay });
        }

        private static LiveCommandResult PassiveWorldSnapshot(JObject command)
        {
            TaleWorlds.CampaignSystem.Campaign campaign =
                TaleWorlds.CampaignSystem.Campaign.Current;
            if (campaign == null)
                return LiveCommandResult.Failed("No campaign is loaded.");

            Settlement settlement = Hero.MainHero?.CurrentSettlement;
            GameMenu menu = campaign.CurrentMenuContext?.GameMenu;
            string campaignId = ReignCampaignIdentity.CurrentCampaignId();
            string saveName = ActiveSaveName();
            string timelineId = ReignServices.WorldHistory?.TimelineId ?? "main";
            string pointId = ReignServices.SaveSync?.CurrentSavePointId ?? string.Empty;
            var snapshot = new JObject
            {
                ["campaignId"] = campaignId,
                ["activeSaveName"] = saveName,
                ["checkpointGameInstanceId"] = _gameInstanceId,
                ["checkpointSavePointId"] = pointId,
                ["timelineId"] = timelineId,
                ["worldDay"] = CampaignTime.Now.ToDays,
                ["timeMode"] = campaign.TimeControlMode.ToString(),
                ["settlementId"] = settlement?.StringId ?? string.Empty,
                ["settlementName"] = settlement?.Name?.ToString() ?? string.Empty,
                ["safeSettlement"] = settlement != null && (settlement.IsTown || settlement.IsCastle),
                ["waitMenu"] = menu?.IsWaitMenu == true,
                ["waitActive"] = menu?.IsWaitActive == true,
                ["diplomacyAnnouncementOpen"] =
                    ReignDiplomacyAnnouncementScreenManager.IsOpen,
                ["nativeDiplomacyNoticesPending"] =
                    CountNativeDiplomacyMapNotices(),
                ["saveSyncReady"] = ReignSaveSyncCoordinator.IsReadyForCampaign(campaignId),
                ["saveSyncAlignmentPending"] = ReignSaveSyncCoordinator.IsAlignmentPending
            };
            if (IsPostArmCurrentDiagnosticSnapshot(command))
            {
                snapshot["snapshotMode"] = PostArmCurrentDiagnosticMode;
                var current = ObservePassiveWorldCurrentLoad(command, campaign, campaignId, timelineId, saveName, pointId);
                if (current != null) snapshot["verifiedCurrentLoadObservation"] = current;
            }
            return LiveCommandResult.Completed("Captured the passive-world native checkpoint state.", snapshot);
        }

        private static LiveCommandResult ObserveNotableStartupTraits(JObject command)
        {
            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
            var scope = command["notableStartupScope"] as JObject;
            if (campaign == null || scope == null || command.Value<string>("mode") != NotableStartupObservationMode
                || command.Value<string>("effects") != "observed" || command.Value<string>("presentation") != "headless")
                return LiveCommandResult.Failed("The exact notable startup observation was not issued.");

            string campaignId = ReignCampaignIdentity.CurrentCampaignId();
            string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            string save = ActiveSaveName();
            string point = ReignServices.SaveSync?.CurrentSavePointId ?? string.Empty;
            JObject current = ObservePassiveWorldCurrentLoad(command, campaign, campaignId, timeline, save, point);
            if (current?.Value<string>("loadResult") != "rolled_back"
                || scope.Value<string>("source") != "reign_mcp_notable_startup_observation"
                || scope.Value<string>("disposableSaveName") != save
                || scope.Value<string>("protectedBaselineSaveName") == save)
                return LiveCommandResult.Failed("The paused owned Current has no verified rollback.");
            string[] fields = { "campaignId", "timelineId", "gameInstanceId", "clientProcessInstanceId", "savePointId",
                "loadSessionSha256", "restoreGenerationSha256", "origin" };
            foreach (string field in fields)
            {
                bool matches = field.EndsWith("Sha256", StringComparison.Ordinal)
                    ? string.Equals(scope.Value<string>(field), current.Value<string>(field), StringComparison.OrdinalIgnoreCase)
                    : JToken.DeepEquals(scope[field], current[field]);
                if (!matches) return LiveCommandResult.Failed("The issued rollback scope changed.");
            }

            string heroId = scope.Value<string>("heroId");
            Hero hero = string.IsNullOrEmpty(heroId) ? null : Hero.AllAliveHeroes.SingleOrDefault(
                candidate => candidate != null && candidate.StringId == heroId && candidate.IsAlive && candidate.IsNotable);
            if (hero == null) return LiveCommandResult.Failed("The exact living notable could not be resolved.");
            var definitions = new Dictionary<string, TraitObject>
            {
                ["valor"] = DefaultTraits.Valor, ["generosity"] = DefaultTraits.Generosity,
                ["honor"] = DefaultTraits.Honor, ["mercy"] = DefaultTraits.Mercy,
                ["calculating"] = DefaultTraits.Calculating
            };
            if (definitions.Values.Any(trait => trait == null) || definitions.Values.Distinct().Count() != 5)
                return LiveCommandResult.Failed("The native trait definitions are incomplete.");
            var traits = new JObject();
            foreach (var entry in definitions)
            {
                int level = hero.GetTraitLevel(entry.Value);
                if (level < -2 || level > 2)
                    return LiveCommandResult.Failed("The native trait vector is outside the supported range.");
                traits[entry.Key] = level;
            }
            JObject after = ObservePassiveWorldCurrentLoad(command, campaign, campaignId, timeline, save, point);
            if (!JToken.DeepEquals(current, after))
                return LiveCommandResult.Failed("The verified native rollback changed during observation.");
            return LiveCommandResult.Completed("Observed the exact notable on the paused registered rollback.", new JObject
            {
                ["heroId"] = heroId, ["traits"] = traits, ["timeMode"] = "Stop", ["loadResult"] = "rolled_back",
                ["gameInstanceId"] = current["gameInstanceId"], ["clientProcessInstanceId"] = current["clientProcessInstanceId"],
                ["savePointId"] = current["savePointId"], ["coordinatorGeneration"] = current["coordinatorGeneration"],
                ["origin"] = current["origin"], ["loadSessionSha256"] = scope["loadSessionSha256"], ["restoreGenerationSha256"] = scope["restoreGenerationSha256"]
            });
        }

        private static JObject ObservePassiveWorldCurrentLoad(JObject command, TaleWorlds.CampaignSystem.Campaign campaign,
            string campaignId, string timelineId, string saveName, string pointId)
        {
            if (!_armed || !ReferenceEquals(campaign, _observedCampaign)
                || command.Value<string>("gameInstanceId") != _gameInstanceId
                || command.Value<string>("campaignId") != campaignId || campaign.TimeControlMode != CampaignTimeControlMode.Stop
                || string.IsNullOrEmpty(saveName) || !saveName.StartsWith("ReignTest_", StringComparison.Ordinal)
                || !saveName.EndsWith("_Current", StringComparison.Ordinal) || !Guid.TryParseExact(pointId, "N", out _)
                || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress || ReignSaveSyncCoordinator.IsSaveFinalizationPending
                || ReignSaveSyncCoordinator.IsAlignmentPending || !ReignSaveSyncCoordinator.IsReadyForCampaign(campaignId))
                return null;

            var load = ReignSaveSyncCoordinator.CurrentVerifiedLoad;
            string configuredOrigin = ReignHttpTransport.PinnableOrigin(ReignServerEndpoint.ConfiguredBaseUrl());
            string activityGeneration = ReignServices.WorldHistory?.SharedActivityGeneration;
            if (load == null || load.CampaignId != campaignId || load.SavePointId != pointId
                || load.Result != "no_op" && load.Result != "rolled_back"
                || load.CoordinatorGeneration < 1 || !Guid.TryParseExact(load.LoadSessionId, "N", out _)
                || string.IsNullOrEmpty(activityGeneration) || load.RestoreGeneration != activityGeneration
                || load.Origin != configuredOrigin || !Uri.TryCreate(load.Origin, UriKind.Absolute, out Uri origin)
                || !origin.IsLoopback || origin.Scheme != Uri.UriSchemeHttp)
                return null;

            // Report observation digests. The raw session and restore identifiers can bind production terminal reports.
            using (var process = Process.GetCurrentProcess())
            using (var hash = SHA256.Create())
            {
                var observation = new JObject
                {
                    ["schema"] = "reign-native-verified-current-observation-v1",
                    ["campaignId"] = campaignId, ["timelineId"] = timelineId, ["saveName"] = saveName,
                    ["savePointId"] = pointId, ["gameInstanceId"] = _gameInstanceId,
                    ["nativeProcessId"] = process.Id, ["clientProcessInstanceId"] = PartyAgencyClientProcessInstanceId,
                    ["coordinatorGeneration"] = load.CoordinatorGeneration, ["origin"] = load.Origin,
                    ["loadResult"] = load.Result,
                    ["loadSessionSha256"] = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(load.LoadSessionId)))
                        .Replace("-", string.Empty),
                    ["restoreGenerationSha256"] = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(activityGeneration)))
                        .Replace("-", string.Empty)
                };
                return ReferenceEquals(load, ReignSaveSyncCoordinator.CurrentVerifiedLoad)
                    && !ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress && !ReignSaveSyncCoordinator.IsSaveFinalizationPending
                    ? observation : null;
            }
        }

        private static async Task<LiveCommandResult> PassiveWorldDeleteCheckpointAsync(
            JObject command)
        {
            string saveName = (command?.Value<string>("saveName") ?? string.Empty).Trim();
            string prefix = (command?.Value<string>("expectedPrefix") ?? string.Empty).Trim();
            string confirmation = command?.Value<string>("confirmation") ?? string.Empty;
            if (!string.Equals(confirmation, "delete Reign campaign-test checkpoint",
                    StringComparison.Ordinal))
                return LiveCommandResult.Failed("Exact campaign-test checkpoint deletion confirmation is required.");
            bool runOwnedCheckpoint = !string.IsNullOrWhiteSpace(prefix)
                && prefix.StartsWith("ReignTest_", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(saveName)
                && saveName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            JObject ownership = command["checkpointOwnership"] as JObject;
            bool exactLegacySpymasterCheckpoint = string.Equals(
                    prefix,
                    "Reign_Spymaster_Organic_",
                    StringComparison.Ordinal)
                && string.Equals(
                    saveName,
                    "Reign_Spymaster_Organic_Midrun_A",
                    StringComparison.Ordinal);
            if (!runOwnedCheckpoint && !exactLegacySpymasterCheckpoint)
                return LiveCommandResult.Failed("Checkpoint deletion is outside the enrolled ReignTest_ run namespace.");

            return await ReignMainThread.InvokeAsync(() =>
            {
                string active = ActiveSaveName();
                if (string.Equals(active, saveName, StringComparison.OrdinalIgnoreCase))
                    return LiveCommandResult.Failed("The currently loaded Bannerlord save cannot be deleted.");
                if (runOwnedCheckpoint)
                {
                    string baseline = ownership?.Value<string>("baselineSaveName");
                    string point = ownership?.Value<string>("savePointId");
                    if (string.IsNullOrWhiteSpace(baseline) || CheckpointNamesEqual(saveName, baseline)
                        || !saveName.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase)
                        || string.IsNullOrWhiteSpace(active) || !Guid.TryParseExact(point, "N", out _)
                        || !CheckpointScopeMatches(ownership)
                        || !NativeSaveHasPoint(saveName, ownership.Value<string>("campaignId"), point)
                        || string.IsNullOrWhiteSpace(ownership.Value<string>("sha256"))
                        || !CheckpointNamesEqual(NativeCheckpointHash(saveName), ownership.Value<string>("sha256")))
                        return LiveCommandResult.Failed("The deletion target lacks exact native campaign-test checkpoint evidence.");
                }
                bool deleted = MBSaveLoad.DeleteSaveGame(saveName);
                return deleted
                    ? LiveCommandResult.Completed("Deleted the exact run-owned campaign-test checkpoint.",
                        new JObject { ["saveName"] = saveName, ["expectedPrefix"] = prefix,
                            ["activeSaveName"] = active })
                    : LiveCommandResult.Failed("Bannerlord did not delete the requested campaign-test checkpoint.",
                        new JObject { ["saveName"] = saveName, ["expectedPrefix"] = prefix,
                            ["activeSaveName"] = active });
            }).ConfigureAwait(false);
        }
    }
}
