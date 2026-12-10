using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Campaign;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using static Reign.Client.Platform.Integration.ReignServerClient;
using Reign.Client.Characters.Campaign;
using Reign.Client.Dialogue.Runtime;
using Reign.Client.Diplomacy.Campaign;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Campaign;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.WorldSimulation.Integration;
using Reign.Client.WorldSimulation.Rulers;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Platform.Integration
{
    // Harness-owned live-test transport and heartbeat. Shared request helpers, campaign identity and the native save name stay on ReignServerClient.
    internal static class ReignLiveTestServerClient
    {
        private static DateTime _nextLiveTargetCountRefreshUtc = DateTime.MinValue;
        private static int _cachedLivePartyTargetCount;
        private static int _cachedLiveEventCount;
        private static readonly string ReignModuleId = typeof(ReignLiveTestServerClient).Assembly.ManifestModule.ModuleVersionId.ToString("D");
        private static readonly string CampaignModuleId = typeof(TaleWorlds.CampaignSystem.Campaign).Assembly.ManifestModule.ModuleVersionId.ToString("D");
        private static readonly string CoreModuleId = typeof(Game).Assembly.ManifestModule.ModuleVersionId.ToString("D");

        public static async Task<JObject> SubmitLiveTestHeartbeatAsync(string gameInstanceId, string activeRunId, string activeMode, bool busy)
        {
            long performanceGeneration = ReignLog.CapturePerformanceGeneration(TaleWorlds.CampaignSystem.Campaign.Current);
            JObject heartbeat;
            using (ReignLog.MeasureWork("diagnostics.heartbeat", 0f))
                heartbeat = BuildLiveTestHeartbeat(gameInstanceId, activeRunId, activeMode, busy);
            heartbeat["executionIdentity"] = BuildExecutionIdentity();
            heartbeat["performance"] = await ReignLog.PerformanceSnapshotAsync(performanceGeneration).ConfigureAwait(false);
            return await PostJsonAsync("/tests/live/game/heartbeat", heartbeat).ConfigureAwait(false);
        }

        public static Task<JObject> PollLiveTestCommandAsync(string gameInstanceId, string campaignId = null)
        {
            return PostJsonAsync("/tests/live/game/poll", new JObject
            {
                ["campaignId"] = campaignId ?? GetCampaignId(), ["gameInstanceId"] = gameInstanceId ?? string.Empty
            });
        }

        public static Task<JObject> GetLiveTestRunStatusAsync(string runId)
        {
            return GetJsonAsync("/tests/live/run/status?campaignId="
                + Uri.EscapeDataString(GetCampaignId()) + "&runId="
                + Uri.EscapeDataString(runId ?? string.Empty));
        }

        public static Task<JObject> AcknowledgeLiveTestCommandAsync(string gameInstanceId, string runId,
            string commandId, string status, string message,
            ReignLiveInteractionTestHost.PartyAgencyExecutionStamp assignment = null)
        {
            JObject request = BuildCommandScope(gameInstanceId, runId, commandId, assignment, assignment);
            request["status"] = status ?? "accepted";
            request["message"] = message ?? string.Empty;
            return PostJsonAsync("/tests/live/game/ack", request);
        }

        public static Task<JObject> ReportLiveTestCommandAsync(
            string gameInstanceId,
            string runId,
            string commandId,
            string status,
            string message,
            string error,
            JObject result,
            IEnumerable<string> correlationIds,
            ReignLiveInteractionTestHost.PartyAgencyExecutionStamp assignment = null,
            ReignLiveInteractionTestHost.PartyAgencyExecutionStamp execution = null)
        {
            JObject request = BuildCommandScope(gameInstanceId, runId, commandId, assignment, execution);
            request["status"] = status ?? "completed";
            request["message"] = message ?? string.Empty;
            request["error"] = error ?? string.Empty;
            request["result"] = result ?? new JObject();
            request["correlationIds"] = new JArray((correlationIds ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            return PostJsonAsync("/tests/live/game/result", request);
        }

        internal static Task<JObject> SendPaidCourtCommandStatusAsync(string origin, JObject issued,
            string campaignId, string gameInstanceId, string processId, string status, Func<bool> owner,
            string message = "", string error = "", JObject result = null, IEnumerable<string> correlationIds = null,
            JObject nativeTerms = null)
        {
            bool terminal = status == "completed" || status == "failed";
            var request = new JObject
            {
                ["campaignId"] = campaignId, ["gameInstanceId"] = gameInstanceId,
                ["runId"] = issued["runId"], ["commandId"] = issued["commandId"], ["leaseId"] = issued["leaseId"],
                ["phase"] = issued["phase"], ["clientProcessInstanceId"] = processId,
                ["status"] = status, ["message"] = message
            };
            if (status == "running" && nativeTerms != null) request["nativeTerms"] = nativeTerms;
            if (terminal)
            {
                request["error"] = error ?? string.Empty;
                request["result"] = result ?? new JObject();
                request["correlationIds"] = new JArray(correlationIds ?? Enumerable.Empty<string>());
            }
            return SendPinnedJsonAsync(origin, terminal ? "/tests/live/game/result" : "/tests/live/game/ack", request, owner);
        }

        private static JObject BuildCommandScope(string gameInstanceId, string runId, string commandId,
            ReignLiveInteractionTestHost.PartyAgencyExecutionStamp assignment,
            ReignLiveInteractionTestHost.PartyAgencyExecutionStamp execution)
        {
            var request = new JObject
            {
                ["campaignId"] = assignment?.CampaignId ?? GetCampaignId(),
                ["gameInstanceId"] = assignment?.GameInstanceId ?? gameInstanceId ?? string.Empty,
                ["runId"] = assignment?.RunId ?? runId ?? string.Empty,
                ["commandId"] = assignment?.CommandId ?? commandId ?? string.Empty
            };
            if (assignment == null)
                return request;
            if (execution == null || !execution.CanReplayFor(assignment))
                throw new InvalidOperationException("Party Agency execution identity does not match the assignment.");

            request["leaseId"] = assignment.ExecutionLeaseId;
            request["executionObservation"] = new JObject
            {
                ["schemaVersion"] = 1,
                ["campaignId"] = execution.CampaignId,
                ["gameInstanceId"] = execution.GameInstanceId,
                ["runId"] = execution.RunId,
                ["commandId"] = execution.CommandId,
                ["clientProcessInstanceId"] = execution.ClientProcessInstanceId,
                ["executionLeaseId"] = execution.ExecutionLeaseId
            };
            return request;
        }

        private static JObject BuildExecutionIdentity()
        {
            return new JObject
            {
                ["schemaVersion"] = 1,
                ["clientProcessInstanceId"] = ReignLiveInteractionTestHost.PartyAgencyClientProcessInstanceId,
                ["moduleIds"] = new JObject
                {
                    ["Reign"] = ReignModuleId,
                    ["TaleWorlds.CampaignSystem"] = CampaignModuleId,
                    ["TaleWorlds.Core"] = CoreModuleId
                }
            };
        }

        private static T HeartbeatSection<T>(JObject sections, string name, Func<T> build)
        {
            var timer = Stopwatch.StartNew();
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            try { return build(); }
            finally
            {
                sections[name] = new JObject { ["durationMs"] = timer.Elapsed.TotalMilliseconds,
                    ["gen0Collections"] = GC.CollectionCount(0) - g0, ["gen1Collections"] = GC.CollectionCount(1) - g1,
                    ["gen2Collections"] = GC.CollectionCount(2) - g2, ["mainThread"] = ReignMainThread.IsMainThread };
            }
        }

        private static JObject BuildLiveTestHeartbeat(string gameInstanceId, string activeRunId, string activeMode, bool busy)
        {
            var sections = new JObject();
            Settlement settlement = Settlement.CurrentSettlement ?? MobileParty.MainParty?.CurrentSettlement;
            ReignSocialEventsCampaignBehavior events = ReignServices.SocialEvents;
            DateTime now = DateTime.UtcNow;
            if (now >= _nextLiveTargetCountRefreshUtc)
            {
                HeartbeatSection(sections, "capabilityHints", () => {
                    _cachedLivePartyTargetCount = ReignPartyChatSession.GetAvailableConversationHeroes().Count;
                    _cachedLiveEventCount = events?.GetLiveTestEventRecords().Count ?? 0;
                    return 0;
                });
                _nextLiveTargetCountRefreshUtc = now.AddSeconds(30);
            }
            Process process = Process.GetCurrentProcess();
            long privateBytes = process.PrivateMemorySize64;
            long workingSetBytes = process.WorkingSet64;
            process.Dispose();
            return new JObject
            {
                ["campaignId"] = GetCampaignId(),
                ["gameInstanceId"] = gameInstanceId ?? string.Empty,
                ["capturedUtc"] = DateTime.UtcNow.ToString("o"),
                ["worldDay"] = CampaignTime.Now.ToDays,
                ["activeSaveName"] = ActiveNativeSaveName(),
                ["playerHeroId"] = Hero.MainHero?.StringId ?? string.Empty,
                ["playerName"] = Hero.MainHero?.Name?.ToString() ?? string.Empty,
                ["playerClanId"] =
                    Hero.MainHero?.Clan?.StringId
                    ?? string.Empty,
                ["playerClanTier"] =
                    Hero.MainHero?.Clan?.Tier
                    ?? 0,
                ["playerKingdomId"] =
                    Hero.MainHero?.Clan?.Kingdom?.StringId
                    ?? string.Empty,
                ["playerIsRuler"] =
                    Hero.MainHero != null
                    && Hero.MainHero.Clan?.Kingdom?.Leader
                        == Hero.MainHero,
                ["playerIsLord"] =
                    Hero.MainHero?.IsLord == true,
                ["playerIsFemale"] =
                    Hero.MainHero?.IsFemale == true,
                ["playerIsNotable"] =
                    Hero.MainHero?.IsNotable == true,
                ["playerIsWanderer"] =
                    Hero.MainHero?.IsWanderer == true,
                ["playerOccupation"] =
                    Hero.MainHero?.Occupation.ToString()
                    ?? string.Empty,
                ["playerGovernorOfSettlementId"] =
                    Hero.MainHero?.GovernorOf?.Settlement?.StringId
                    ?? string.Empty,
                ["location"] = new JObject
                {
                    ["settlementId"] = settlement?.StringId ?? string.Empty,
                    ["settlementName"] = settlement?.Name?.ToString() ?? string.Empty,
                    ["inTown"] = settlement?.Town != null && settlement.IsTown,
                    ["onOpenMap"] = settlement == null && MobileParty.MainParty?.MapEvent == null && MobileParty.MainParty?.SiegeEvent == null
                },
                ["saveSync"] = new JObject
                {
                    ["alignmentPending"] = ReignSaveSyncCoordinator.IsAlignmentPending,
                    ["ready"] = ReignSaveSyncCoordinator.IsReadyForCampaign(GetCampaignId()),
                    ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
                    ["saveFinalization"] = HeartbeatSection(sections, "saveFinalization", () => ReignSaveSyncCoordinator.SaveFinalizationSnapshot())
                },
                ["diplomacy"] = BuildDiplomacyDiagnostics(),
                ["government"] = HeartbeatSection(sections, "government", () => ReignServices.Government?.PoliticalRuntimeStatus() ?? new JObject()),
                ["rulers"] = HeartbeatSection(sections, "rulers", () => ReignServices.Ruler?.RuntimeStatus() ?? new JObject()),
                ["clanAccords"] = new JObject
                {
                    ["schema"] = "reign-clan-accords-runtime-v1",
                    ["available"] = ReignServices.ClanAccords != null,
                    ["pending"] = ReignServices.ClanAccords?.HasPendingWork == true,
                    ["snapshot"] = HeartbeatSection(sections, "clanAccords", () => ReignServices.ClanAccords?.Snapshot() ?? new JObject())
                },
                ["encounteredResidents"] = HeartbeatSection(sections, "residents", () => ReignServices.EncounteredResidents?.RuntimeSnapshot() ?? new JObject()),
                ["wandererPopulation"] = HeartbeatSection(sections, "wanderers", () => ReignServices.WandererPopulation?.RuntimeSnapshot() ?? new JObject()),
                ["tavernHousePopulation"] = ReignServices.TavernHouse?.RuntimeStatus() ?? new JObject(),
                ["courtLife"] = new JObject
                {
                    ["schema"] = "reign-court-life-runtime-v1",
                    ["deliveryPending"] = ReignServices.Court?.HasPendingCourtLifeDeliveryWork == true,
                    ["internationalPending"] = ReignServices.Court?.HasPendingInternationalCourtLifeWork == true,
                    ["familyAttentionPending"] = ReignServices.Court?.HasPendingFamilyVisitWork == true,
                    ["familyVisitOutbox"] = ReignServices.Court?.RulerDocketState.FamilyVisitOutbox?.Count ?? 0
                },
                ["courtUi"] = HeartbeatSection(sections, "courtUi", () => JObject.FromObject(Reign.Client.Court.UI.ReignCourtScreenManager.AutomationLayoutSnapshot)),
                ["relationshipClient"] = HeartbeatSection(sections, "relationships", () => BuildRelationshipOutboxDiagnostics()),
                ["personalGossip"] = HeartbeatSection(sections, "gossip", () => PersonalGossipRuntimeStatus()),
                ["npcLives"] = HeartbeatSection(sections, "npcLives", () => ReignServices.NpcLives?.PassiveCheckpointSnapshot() ?? new JObject()),
                ["worldHistory"] = new JObject
                {
                    ["pendingCount"] = ReignWorldHistoryTransport.PendingCount(),
                    ["uploadInFlight"] = ReignWorldHistoryTransport.UploadInFlight,
                    ["sequence"] =
                        ReignServices.WorldHistory?.Sequence ?? 0L,
                    ["upload"] = HeartbeatSection(sections, "worldHistory", () => ReignWorldHistoryTransport.UploadDiagnostics())
                },
                ["nativeSave"] = HeartbeatSection(sections, "nativeSave", () => BuildNativeSaveDiagnostics()),
                ["mainThreadDispatch"] = new JObject
                {
                    ["pendingCount"] = ReignMainThread.PendingCount,
                    ["executedCount"] = ReignMainThread.ExecutedCount,
                    ["lastDrainUtc"] = UtcText(ReignMainThread.LastDrainUtc),
                    ["lastExecutedUtc"] = UtcText(ReignMainThread.LastExecutedUtc),
                    ["slowItemCount"] = ReignMainThread.SlowItemCount,
                    ["lastSlowItemDurationMs"] = ReignMainThread.LastSlowItemDurationMs,
                    ["lastSlowItemSource"] = ReignMainThread.LastSlowItemSource
                },
                ["processMemory"] = new JObject
                {
                    ["privateBytes"] = privateBytes,
                    ["workingSetBytes"] = workingSetBytes,
                    ["managedBytes"] = GC.GetTotalMemory(false),
                    ["gen0Collections"] = GC.CollectionCount(0),
                    ["gen1Collections"] = GC.CollectionCount(1),
                    ["gen2Collections"] = GC.CollectionCount(2),
                    ["completedCommandCacheCount"] = ReignLiveInteractionTestHost.CompletedCommandCacheCount
                },
                ["httpTransport"] = HttpTransportDiagnostics(),
                ["terminalReports"] = HeartbeatSection(sections, "terminalReports", () => ReignServices.AI?.TerminalReportHoldDiagnostics()
                    ?? new JObject { ["schema"] = "reign-terminal-report-holds-v1", ["available"] = false, ["reason"] = "behavior_unavailable" }),
                ["characterInitialization"] = new JObject
                {
                    ["startingChildren"] = HeartbeatSection(sections, "startingChildren", () => ReignServices.StartingChildren?.Snapshot() ?? new JObject()),
                    ["notableBackgroundReady"] =
                        ReignServices.CharacterEditor?.NotableBackgroundInitializationComplete == true,
                    ["notableBackgroundInFlight"] =
                        ReignServices.CharacterEditor?.NotableBackgroundInitializationInFlight == true,
                    ["policy"] = "campaign_day_1_before_reign_systems",
                    ["gate"] = ReignCampaignInitializationGate.Snapshot(),
                    ["preparation"] =
                        ReignServices.CampaignPreparation?.Snapshot()
                        ?? new JObject()
                },
                ["activeRunId"] = activeRunId ?? string.Empty,
                ["activeMode"] = activeMode ?? string.Empty,
                ["busy"] = busy,
                // These are capability hints, not command-resolution evidence.
                // Search/open commands always resolve fresh native state.
                ["partyTargetCount"] = _cachedLivePartyTargetCount,
                ["eventCount"] = _cachedLiveEventCount,
                ["capabilities"] = new JArray(
                    ReignLiveInteractionTestHost.GetSupportedModes()),
                ["diagnosticSections"] = sections,
                ["headlessSupported"] = true,
                ["visibleSupported"] = true
            };
        }

        private static JObject BuildNativeSaveDiagnostics()
        {
            JObject observation = ReignSaveSyncCampaignBehavior.NativeSaveObservation();
            observation["isSaving"] = TaleWorlds.CampaignSystem.Campaign.Current?.SaveHandler?.IsSaving == true;
            return observation;
        }

        private static JObject BuildDiplomacyDiagnostics()
        {
            ReignWorldDiplomacyCampaignBehavior behavior =
                ReignServices.WorldDiplomacy;
            return new JObject
            {
                ["evaluationInFlight"] = behavior?.EvaluationInFlight == true,
                ["announcementPollInFlight"] = behavior?.AnnouncementPollInFlight == true,
                ["pressurePollInFlight"] = behavior?.PressurePollInFlight == true,
                ["inFlight"] = behavior?.HasInFlightRequest == true
            };
        }

        private static string UtcText(DateTime value)
        {
            return value == DateTime.MinValue ? string.Empty : value.ToUniversalTime().ToString("o");
        }
    }
}
