using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Family;
using Reign.Client.Campaign;
using Reign.Core.Contracts.Relationships;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using static Reign.Client.Platform.Integration.ReignServerClient;
using Reign.Client.Platform.Integration;
using Reign.Client.Relationships.Campaign;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Relationships.Integration
{
    internal static class ReignRelationshipDirectorClient
    {
        private static readonly object AmbientInputLock = new object();
        private const int AmbientInputUploadBatchSize = 8;
        private static readonly RelationshipUploadGate<ReignAmbientRelationshipRunResult> AmbientUploadGate = new RelationshipUploadGate<ReignAmbientRelationshipRunResult>();
        private static JObject _ambientUploadDiagnostics = new JObject(); // Published immutable values only.

        public static Task<ReignConceptionAttemptResult> PreviewPlayerConceptionAttemptAsync(Hero partner, string actionText, string attemptId)
        {
            return RequestPlayerConceptionDecisionAsync(partner, actionText, attemptId, "preview");
        }

        public static Task<ReignConceptionAttemptResult> ResolvePlayerConceptionAttemptAsync(Hero partner, string actionText, string attemptId, Func<bool> requestOwner = null)
        {
            return RequestPlayerConceptionDecisionAsync(partner, actionText, attemptId, "proceed", requestOwner);
        }

        public static Task<ReignConceptionAttemptResult> CancelPlayerConceptionAttemptAsync(Hero partner, string actionText, string attemptId, Func<bool> requestOwner = null)
        {
            return RequestPlayerConceptionDecisionAsync(partner, actionText, attemptId, "pull_out", requestOwner);
        }

        // requestOwner (optional, Bannerlord-thread predicate) is checked in the same
        // game-thread callback that captures the native payload and again at owned
        // dispatch. An unowned request keeps the original capture and transport.
        private static async Task<ReignConceptionAttemptResult> RequestPlayerConceptionDecisionAsync(Hero partner, string actionText, string attemptId, string decision, Func<bool> requestOwner = null)
        {
            ReignConceptionAttemptResult result = new ReignConceptionAttemptResult();
            try
            {
                Func<JObject> capture = () =>
                {
                    Hero player = Hero.MainHero;
                    if (player == null || partner == null || string.IsNullOrWhiteSpace(attemptId)) return null;
                    return new JObject
                    {
                        ["campaignId"] = GetCampaignId(),
                        ["attemptId"] = attemptId,
                        ["eventId"] = attemptId,
                        ["decision"] = decision ?? "preview",
                        ["playerId"] = player.StringId,
                        ["partnerId"] = partner.StringId,
                        ["player"] = BuildHeroProfile(player),
                        ["partner"] = BuildHeroProfile(partner),
                        ["actionText"] = actionText ?? string.Empty,
                        ["verifiedAct"] = true,
                        ["coLocated"] = true,
                        ["completed"] = true,
                        ["worldDay"] = CurrentDirectorDay()
                    };
                };
                JObject payload = requestOwner == null ? capture() : await ReignMainThread.InvokeAsync(() =>
                {
                    EnsureRequestOwner(requestOwner, "conception decision capture");
                    return capture();
                }).ConfigureAwait(false);
                if (payload == null) return result;
                JObject response = requestOwner == null
                    ? await PostJsonAsync("/family/verify_conception_attempt", payload).ConfigureAwait(false)
                    : await PostOwnedJsonAsync("/family/verify_conception_attempt", payload, requestOwner).ConfigureAwait(false);
                result.Ok = response.Value<bool?>("ok") == true;
                result.Verified = response.Value<bool?>("verified") == true;
                result.Eligible = response.Value<bool?>("eligible") == true;
                result.ShowWarning = response.Value<bool?>("showWarning") ?? result.Eligible;
                result.Success = response.Value<bool?>("success") == true;
                result.Cancelled = response.Value<bool?>("cancelled") == true;
                result.RollPerformed = response.Value<bool?>("rollPerformed") == true;
                result.Decision = response.Value<string>("decision") ?? decision ?? string.Empty;
                result.AttemptId = response.Value<string>("attemptId") ?? attemptId;
                result.Chance = response.Value<double?>("chance") ?? 0d;
                result.Roll = response.Value<double?>("roll") ?? -1d;
                result.ConceptionId = response.Value<string>("conceptionId") ?? string.Empty;
                result.MotherId = response.Value<string>("motherId") ?? string.Empty;
                result.BiologicalFatherId = response.Value<string>("biologicalFatherId") ?? string.Empty;
                result.LegalFatherId = response.Value<string>("legalFatherId") ?? string.Empty;
                result.DueDay = response.Value<float?>("dueDay") ?? 0f;
            }
            catch (ReignRequestOwnerAbandonedException ex)
            {
                // Expected when the owner closed or changed load before dispatch.
                result.Error = ex.Message;
                ReignLog.Info("Player conception decision abandoned: " + ex.Message);
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                ReignLog.Warn("Player conception decision failed: " + ex.Message);
            }
            return result;
        }

        // A stale requestOwner skips only local native conception; the server's
        // accepted decision stays durable.
        public static async Task ApplyResolvedPlayerConceptionAsync(ReignConceptionAttemptResult result, Func<bool> requestOwner = null)
        {
            if (result == null || !result.Success) return;
            await ReignMainThread.InvokeAsync(() =>
            {
                if (!RequestOwnerCurrent(requestOwner))
                {
                    ReignLog.Info("Verified player conception was not started locally: its request owner closed.");
                    return;
                }
                Hero mother = FindLivingHero(result.MotherId);
                Hero bio = FindLivingHero(result.BiologicalFatherId);
                Hero legal = FindLivingHero(result.LegalFatherId) ?? bio;
                string error = string.Empty;
                if (ReignServices.Family != null
                    && ReignServices.Family.TryStartManagedConception(result.ConceptionId, mother, bio, legal, (float)CurrentDirectorDay(), result.DueDay, legal != bio ? 0.75f : 0f, true, out error, result.LegalFatherId))
                {
                    ReignLog.Info("Verified player conception succeeded at chance=" + result.Chance.ToString("P2") + ".");
                }
                else if (!string.IsNullOrWhiteSpace(error))
                {
                    ReignLog.Warn("Verified conception could not start in game: " + error);
                }
            }).ConfigureAwait(false);
        }

        internal static JObject CaptureConceptionReport(ReignConceptionRecord record, string status, string childId)
            => new JObject
            {
                ["campaignId"] = GetCampaignId(),["conceptionId"] = record.ConceptionId,["status"] = status ?? record.Status,
                ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
                ["conceptionDay"] = record.ConceptionDay, ["dueDay"] = record.DueDay, ["secrecy"] = record.Secrecy,
                ["motherExposed"] = record.MotherExposed, ["fatherExposed"] = record.FatherExposed,
                ["spouseAtConceptionId"] = record.SpouseAtConceptionId, ["marriageAtConceptionKnown"] = record.MarriageAtConceptionKnown,
                ["contextSource"] = record.ContextSource,
                ["childId"] = childId ?? string.Empty,["motherId"] = record.MotherId,["biologicalFatherId"] = record.BiologicalFatherId,
                ["legalFatherId"] = record.LegalFatherId,["worldDay"] = CurrentDirectorDay(),["isIllegitimate"] = record.IsIllegitimate
                };

        public static async Task ReportConceptionAsync(ReignConceptionRecord record, string status, string childId)
        {
            if (record == null) return;
            try
            {
                await PostJsonAsync("/family/conception/report", CaptureConceptionReport(record, status, childId))
                    .ConfigureAwait(false);
            }
            catch (Exception ex) { ReignLog.Warn("Conception report failed: " + ex.Message); }
        }

        internal static async Task<bool> AcknowledgeManagedBirthAsync(string origin, JObject payload, Func<bool> ownsReport)
        {
            JObject response = await SendPinnedJsonAsync(origin, "/family/conception/report", payload, ownsReport).ConfigureAwait(false);
            return response?["ok"]?.Type == JTokenType.Boolean && (bool)response["ok"]
                && response["status"]?.Type == JTokenType.String && (string)response["status"] == "born"
                && response["conceptionId"]?.Type == JTokenType.String && (string)response["conceptionId"] == (string)payload["conceptionId"]
                && response["childId"]?.Type == JTokenType.String && (string)response["childId"] == (string)payload["childId"]
                && response["campaignId"]?.Type == JTokenType.String && (string)response["campaignId"] == (string)payload["campaignId"]
                && response["timelineId"]?.Type == JTokenType.String && (string)response["timelineId"] == (string)payload["timelineId"]
                && response["sharedActivityGeneration"]?.Type == JTokenType.String
                && (string)response["sharedActivityGeneration"] == (string)payload["sharedActivityGeneration"];
        }

        internal static JObject CaptureMarriageDirectorSnapshot() => BuildRelationshipDirectorSnapshot();
        internal static Task<JObject> UploadMarriageDirectorSnapshotAsync(JObject snapshot)
            => PostJsonAsync("/relationships/director/snapshot",snapshot);

        public static async Task<ReignDirectorRunResult> SubmitNobleRelationshipSnapshotAsync(bool force = false)
        {
            ReignDirectorRunResult result = new ReignDirectorRunResult();
            try
            {
                JObject payload = await ReignMainThread.InvokeAsync(BuildRelationshipDirectorSnapshot).ConfigureAwait(false);
                JObject response = await PostJsonAsync(force ? "/relationships/director/run" : "/relationships/director/snapshot", payload).ConfigureAwait(false);
                result.Ok = response.Value<bool?>("ok") == true;
                result.Skipped = response.Value<bool?>("skipped") == true;
                result.Reason = response.Value<string>("reason") ?? string.Empty;
                result.RunId = response.Value<string>("runId") ?? string.Empty;
                result.EventCount = (response["events"] as JArray)?.Count ?? 0;
                result.CandidateCount = response.Value<int?>("candidateCount") ?? 0;
            }
            catch (Exception ex) { result.Error = ex.Message; ReignLog.Warn("Relationship director snapshot failed: " + ex.Message); }
            return result;
        }

        public static async Task<ReignAmbientRelationshipRunResult> SubmitAmbientRelationshipSnapshotAsync()
        {
            try
            {
                var scope = await ReignMainThread.InvokeAsync(() => {
                    string campaign = GetCampaignId();
                    string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
                    return new[] { campaign, timeline, AmbientInputDirectory(campaign, timeline) };
                }).ConfigureAwait(false);
                return await AmbientUploadGate.Run(scope[0] + "\0" + scope[1],
                    () => SubmitAmbientRelationshipSnapshotCoreAsync(scope[0], scope[1], scope[2])).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Ambient relationship snapshot failed: " + ex.Message);
                return new ReignAmbientRelationshipRunResult { Error = ex.Message };
            }
        }

        private static async Task<ReignAmbientRelationshipRunResult> SubmitAmbientRelationshipSnapshotCoreAsync(string campaignId, string timelineId, string directory)
        {
            ReignAmbientRelationshipRunResult result = new ReignAmbientRelationshipRunResult();
            try
            {
                JArray dailyInputs;
                bool onMainThread = ReignMainThread.IsMainThread;
                var stageTimer = Stopwatch.StartNew();
                var batch = RelationshipInputOutbox.Capture(directory, AmbientInputLock, AmbientInputUploadBatchSize);
                double readMs = stageTimer.Elapsed.TotalMilliseconds;
                stageTimer.Restart();
                dailyInputs = new JArray(batch.Parse(JObject.Parse));
                // Parsing is detached worker work and retains the original
                // whole-batch failure behavior for malformed durable inputs.
                System.Threading.Volatile.Write(ref _ambientUploadDiagnostics, new JObject {
                    ["onMainThread"] = onMainThread, ["inputCount"] = batch.Texts.Count,
                    ["inputChars"] = batch.Texts.Sum(x => (long)x.Length),
                    ["readDurationMs"] = readMs, ["parseDurationMs"] = stageTimer.Elapsed.TotalMilliseconds });
                if (dailyInputs.Count == 0)
                {
                    result.Ok = true;
                    result.Idempotent = true;
                    return result;
                }
                JObject envelope = new JObject
                {
                    ["campaignId"] = campaignId,
                    ["timelineId"] = timelineId,
                    ["dailyInputs"] = dailyInputs
                };
                JObject response = await PostJsonAsync("/relationships/ambient/snapshot", envelope).ConfigureAwait(false);
                result.Ok = response.Value<bool?>("ok") == true;
                result.Idempotent = response.Value<bool?>("idempotent") == true;
                result.RunId = response.Value<string>("runId") ?? string.Empty;
                result.ProcessedPairs = response.Value<int?>("processedPairs") ?? 0;
                result.ChangedDirections = response.Value<int?>("changedDirections") ?? 0;
                result.NativeChangesQueued = response.Value<int?>("nativeChangesQueued") ?? 0;
                result.DurationMs = response.Value<long?>("durationMs") ?? 0L;
                JObject plan = response["nativeSyncPlan"] as JObject;
                if (plan != null)
                {
                    result.NativeSyncPlan = new ReignNativeRelationSyncPlan
                    {
                        PlanId = plan.Value<string>("planId") ?? string.Empty,
                        TimelineId = plan.Value<string>("timelineId") ?? string.Empty,
                        WorldDay = plan.Value<double?>("worldDay") ?? 0d,
                        TargetCount = plan.Value<int?>("targetCount") ?? 0
                    };
                    foreach (JObject target in (plan["targets"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        result.NativeSyncPlan.Targets.Add(new ReignNativeRelationSyncTarget
                        {
                            PairKey = target.Value<string>("pairKey") ?? string.Empty,
                            HeroAId = target.Value<string>("heroAId") ?? string.Empty,
                            HeroBId = target.Value<string>("heroBId") ?? string.Empty,
                            TargetRelation = target.Value<int?>("targetRelation") ?? 0,
                            Revision = target.Value<int?>("revision") ?? 1
                        });
                    }
                }
                if (result.Ok)
                {
                    batch.RetireAccepted(ex => ReignLog.Warn("Could not retire uploaded relationship input: " + ex.Message));
                }
            }
            catch (Exception ex) { result.Error = ex.Message; ReignLog.Warn("Ambient relationship snapshot failed: " + ex.Message); }
            return result;
        }

        public static async Task<ReignAmbientRelationshipRunResult> SubmitCampaignOpeningRelationshipSeedAsync(
            string generationId)
        {
            ReignAmbientRelationshipRunResult result = new ReignAmbientRelationshipRunResult();
            try
            {
                JObject payload = await ReignMainThread.InvokeAsync(() =>
                {
                    List<Hero> allHeroes = Hero.AllAliveHeroes
                        .Where(x => x != null && !string.IsNullOrWhiteSpace(x.StringId))
                        .GroupBy(x => x.StringId, StringComparer.OrdinalIgnoreCase)
                        .Select(x => x.First())
                        .OrderBy(x => x.StringId, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    List<Hero> eligible = allHeroes
                        .Where(IsAmbientRelationshipParticipant).ToList();
                    return new JObject
                    {
                        ["campaignId"] = GetCampaignId(),
                        ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
                        ["generationId"] = generationId ?? string.Empty,
                        ["worldDay"] = CurrentDirectorDay(),
                        ["playerId"] = Hero.MainHero?.StringId ?? string.Empty,
                        ["presenceGroups"] = new JArray(
                            BuildRelationshipPresenceGroups(eligible, false)),
                        ["heroes"] = new JArray(allHeroes.Select(BuildOpeningRelationshipHero))
                    };
                }).ConfigureAwait(false);
                JObject response = await PostJsonAsync(
                    "/relationships/initialization/seed", payload).ConfigureAwait(false);
                PopulateAmbientRelationshipRunResult(result, response);
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                ReignLog.Warn("Campaign-opening relationship seed failed: " + ex.Message);
            }
            return result;
        }

        private static void PopulateAmbientRelationshipRunResult(
            ReignAmbientRelationshipRunResult result, JObject response)
        {
            result.Ok = response?.Value<bool?>("ok") == true;
            result.Idempotent = response?.Value<bool?>("idempotent") == true;
            result.RunId = response?.Value<string>("runId") ?? string.Empty;
            result.ProcessedPairs = response?.Value<int?>("processedPairs") ?? 0;
            result.ChangedDirections = response?.Value<int?>("changedDirections") ?? 0;
            result.NativeChangesQueued = response?.Value<int?>("nativeChangesQueued") ?? 0;
            result.DurationMs = response?.Value<long?>("durationMs") ?? 0L;
            result.Error = response?.Value<string>("error") ?? string.Empty;
            JObject plan = response?["nativeSyncPlan"] as JObject;
            if (plan == null) return;
            result.NativeSyncPlan = new ReignNativeRelationSyncPlan
            {
                PlanId = plan.Value<string>("planId") ?? string.Empty,
                TimelineId = plan.Value<string>("timelineId") ?? string.Empty,
                WorldDay = plan.Value<double?>("worldDay") ?? 0d,
                TargetCount = plan.Value<int?>("targetCount") ?? 0
            };
            foreach (JObject target in (plan["targets"] as JArray ?? new JArray())
                .OfType<JObject>())
            {
                result.NativeSyncPlan.Targets.Add(new ReignNativeRelationSyncTarget
                {
                    PairKey = target.Value<string>("pairKey") ?? string.Empty,
                    HeroAId = target.Value<string>("heroAId") ?? string.Empty,
                    HeroBId = target.Value<string>("heroBId") ?? string.Empty,
                    TargetRelation = target.Value<int?>("targetRelation") ?? 0,
                    Revision = target.Value<int?>("revision") ?? 1
                });
            }
        }

        public static void CaptureAmbientRelationshipDailyInput()
        {
            using var timing = ReignLog.MeasureWork("relationships.capture", 0f);
            Stopwatch timer = Stopwatch.StartNew();
            JObject payload = BuildAmbientRelationshipPresenceSnapshot();
            string campaignId = payload.Value<string>("campaignId") ?? GetCampaignId();
            string timelineId = payload.Value<string>("timelineId") ?? "main";
            int day = (int)Math.Floor(payload.Value<double?>("worldDay") ?? CurrentDirectorDay());
            lock (AmbientInputLock)
            {
                payload["dayKey"] = day;
                string directory = AmbientInputDirectory(campaignId, timelineId);
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, day.ToString("D8", CultureInfo.InvariantCulture) + ".json");
                string temporary = path + ".tmp";
                File.WriteAllText(temporary, payload.ToString(Newtonsoft.Json.Formatting.None), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            timer.Stop();
            ReignLog.Info("Ambient relationship daily input captured day=" + day
                + " groups=" + ((payload["presenceGroups"] as JArray)?.Count ?? 0)
                + " lifecycleHeroes=" + ((payload["heroes"] as JArray)?.Count ?? 0)
                + " buildMs=" + timer.ElapsedMilliseconds + ".");
        }

        private static IEnumerable<string> PendingAmbientInputPaths(string directory = null)
        {
            if (directory == null)
            {
                string campaignId = GetCampaignId();
                string timelineId = ReignServices.WorldHistory?.TimelineId ?? "main";
                directory = AmbientInputDirectory(campaignId, timelineId);
            }
            return Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                : Enumerable.Empty<string>();
        }

        internal static int PendingAmbientInputCount()
        {
            lock (AmbientInputLock) return PendingAmbientInputPaths().Count();
        }

        internal static JObject BuildRelationshipOutboxDiagnostics()
        {
            List<string> paths;
            // A heartbeat cannot wait behind a bulk upload's file reads. Unknown
            // state is a conservative pending sentinel, never a zero/drain pass.
            bool known = System.Threading.Monitor.TryEnter(AmbientInputLock);
            try { paths = known ? PendingAmbientInputPaths().ToList() : new List<string>(); }
            finally { if (known) System.Threading.Monitor.Exit(AmbientInputLock); }
            List<int> days = paths.Select(path =>
            {
                int.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int value);
                return value;
            }).Where(value => value > 0).ToList();
            return new JObject
            {
                ["marriages"] = ReignServices.Relationship?.ArrangedMarriageDiagnostics(),
                ["clientOutboxDays"] = known ? paths.Count : 1,
                ["clientOutboxDaysKnown"] = known,
                ["oldestClientOutboxDay"] = days.Count == 0 ? -1 : days.Min(),
                ["latestClientOutboxDay"] = days.Count == 0 ? -1 : days.Max(),
                ["uploadInFlight"] = ReignRelationshipRealtimeClient.RelationshipOutboxUploadInFlight || !known,
                ["uploadStages"] = System.Threading.Volatile.Read(ref _ambientUploadDiagnostics).DeepClone()
            };
        }

        private static string AmbientInputDirectory(string campaignId, string timelineId)
        {
            return Path.Combine(BasePath.Name, "Modules", "Reign", "RelationshipOutbox",
                SafeRelationshipSegment(campaignId, "default"), SafeRelationshipSegment(timelineId, "main"));
        }

        private static string SafeRelationshipSegment(string value, string fallback)
        {
            string safe = new string((value ?? string.Empty)
                .Where(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-').ToArray());
            return string.IsNullOrWhiteSpace(safe) ? fallback : safe;
        }

        public static async Task<bool> ReportNativeRelationSyncProgressAsync(
            ReignNativeRelationSyncProgress progress)
        {
            if (progress == null || string.IsNullOrWhiteSpace(progress.PlanId)) return true;
            try
            {
                JObject response = await PostJsonAsync("/relationships/ambient/native_sync/report", new JObject
                {
                    ["campaignId"] = GetCampaignId(),
                    ["timelineId"] = progress.TimelineId ?? "main",
                    ["planId"] = progress.PlanId,
                    ["worldDay"] = CurrentDirectorDay(),
                    ["appliedCount"] = progress.AppliedCount,
                    ["alreadyAlignedCount"] = progress.AlreadyAlignedCount,
                    ["obsoleteCount"] = progress.ObsoleteCount,
                    ["failedCount"] = progress.FailedCount,
                    ["remainingCount"] = progress.RemainingCount,
                    ["durationMs"] = progress.DurationMs,
                    ["lastError"] = progress.LastError ?? string.Empty,
                    ["obsoletePairKeys"] = new JArray(progress.ObsoletePairKeys),
                    ["failedPairs"] = new JArray(progress.FailedPairs.Select(x => new JObject
                    {
                        ["pairKey"] = x.PairKey ?? string.Empty,
                        ["error"] = x.Error ?? string.Empty
                    }))
                }).ConfigureAwait(false);
                return response.Value<bool?>("ok") == true;
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Native relationship bulk-sync report failed: " + ex.Message);
                return false;
            }
        }

        internal sealed class DirectorActionOwner
        {
            private readonly RequestFence _fence = RequestFence.Capture();
            private readonly string _campaign = GetCampaignId();
            internal readonly string Timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            private readonly string _configuredServer = ReignServerEndpoint.ConfiguredBaseUrl();
            private readonly double _observedDay = CurrentDirectorDay();

            internal bool IsCurrent() => _fence.IsCurrentActionPoll()
                && string.Equals(_configuredServer, ReignServerEndpoint.ConfiguredBaseUrl(), StringComparison.Ordinal);

            internal JObject Envelope() => new JObject
            {
                ["campaignId"] = _campaign, ["timelineId"] = Timeline,
                ["sharedActivityGeneration"] = _fence.SharedActivityGeneration
            };

            internal JObject Request() => new JObject
            {
                ["campaignId"] = _campaign, ["worldDay"] = _observedDay, ["ownership"] = Envelope()
            };

            internal bool Matches(JObject response) => JToken.DeepEquals(Envelope(), response?["ownership"]);
        }

        internal static async Task<(List<ReignDirectorAction> Actions, string Origin)> PollOwnedDirectorActionsAsync(
            DirectorActionOwner owner, Func<bool> ownsRequest)
        {
            JObject response = await PostOwnedJsonAsync("/relationships/director/poll_actions",
                owner.Request(), ownsRequest).ConfigureAwait(false);
            string origin = ResponseOrigin(response);
            if (response?["ok"]?.Type != JTokenType.Boolean || response.Value<bool>("ok") != true
                || !owner.Matches(response) || !ReignHttpTransport.IsAllowedPinnedOrigin(origin)
                || !(response["actions"] is JArray rows))
                throw new InvalidOperationException("Relationship director poll did not confirm the captured save and endpoint.");
            var actions = new List<ReignDirectorAction>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (JObject row in rows.OfType<JObject>())
            {
                string id = row["director_action_id"]?.Type == JTokenType.String ? (string)row["director_action_id"] : null;
                if (string.IsNullOrWhiteSpace(id) || id.StartsWith("native_target:", StringComparison.OrdinalIgnoreCase)
                    || !ids.Add(id) || !(row["payload"] is JObject payload))
                    throw new InvalidOperationException("Relationship director poll supplied an invalid action identity.");
                if (payload.TryGetValue("timelineId", out JToken timeline)
                    && (timeline.Type != JTokenType.String || (string)timeline != owner.Timeline))
                    throw new InvalidOperationException("Relationship director poll supplied an action from another timeline.");
                actions.Add(new ReignDirectorAction
                {
                    DirectorActionId = id, ActionType = row.Value<string>("action_type") ?? string.Empty,
                    ActorId = row.Value<string>("actor_id") ?? string.Empty, TargetId = row.Value<string>("target_id") ?? string.Empty,
                    Payload = payload
                });
            }
            if (actions.Count != rows.Count)
                throw new InvalidOperationException("Relationship director poll supplied an invalid action entry.");
            return (actions, origin);
        }

        internal static async Task ReportOwnedDirectorActionsAsync(DirectorActionOwner owner, string origin,
            JArray receipts, Func<bool> ownsRequest)
        {
            JObject request = owner.Request();
            request["receipts"] = receipts.DeepClone();
            JObject response = await SendPinnedJsonAsync(origin, "/relationships/director/report_actions",
                request, ownsRequest).ConfigureAwait(false);
            if (!owner.Matches(response) || response["ok"]?.Type != JTokenType.Boolean
                || !(response["results"] is JArray results) || results.Count != receipts.Count)
                throw new InvalidOperationException("Relationship director report did not confirm the captured save and receipt batch.");

            for (int i = 0; i < receipts.Count; i++)
            {
                JToken result = results[i];
                if (!(result is JObject) || result["directorActionId"]?.Type != JTokenType.String
                    || (string)result["directorActionId"] != (string)receipts[i]["directorActionId"]
                    || result["ok"]?.Type != JTokenType.Boolean)
                    throw new InvalidOperationException("Relationship director report did not identify each native receipt.");
            }
            bool accepted = results.All(result => (bool)result["ok"]);
            if (accepted != (bool)response["ok"])
                throw new InvalidOperationException("Relationship director report returned inconsistent receipt results.");
            if (!accepted)
                ReignLog.Warn("The relationship director rejected one or more native receipts for the captured save.");
        }

        public static async Task<List<ReignDirectorAction>> PollRelationshipDirectorActionsAsync()
        {
            List<ReignDirectorAction> actions = new List<ReignDirectorAction>();
            try
            {
                JObject response = await PostJsonAsync("/relationships/director/poll_actions", new JObject { ["campaignId"] = GetCampaignId(), ["worldDay"] = CurrentDirectorDay() }).ConfigureAwait(false);
                foreach (JObject row in (response["actions"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    JObject payload = row["payload"] as JObject ?? JObject.Parse(row.Value<string>("payload_json") ?? "{}");
                    actions.Add(new ReignDirectorAction
                    {
                        DirectorActionId = row.Value<string>("director_action_id") ?? string.Empty,
                        ActionType = row.Value<string>("action_type") ?? string.Empty,
                        ActorId = row.Value<string>("actor_id") ?? string.Empty,
                        TargetId = row.Value<string>("target_id") ?? string.Empty,
                        Payload = payload
                    });
                }
            }
            catch (Exception ex) { ReignLog.Warn("Relationship director action poll failed: " + ex.Message); }
            return actions;
        }

        public static async Task ReportRelationshipDirectorActionAsync(string id, string status, string error = "")
        {
            try
            {
                await PostJsonAsync("/relationships/director/report_action", new JObject { ["campaignId"] = GetCampaignId(), ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main", ["directorActionId"] = id ?? string.Empty, ["status"] = status ?? "completed", ["error"] = error ?? string.Empty, ["worldDay"] = CurrentDirectorDay() }).ConfigureAwait(false);
            }
            catch (Exception ex) { ReignLog.Warn("Relationship director action report failed: " + ex.Message); }
        }

        public static async Task<bool> ReportRelationshipDirectorActionsAsync(JArray receipts)
        {
            if (receipts == null || receipts.Count == 0) return true;
            try
            {
                JObject response = await PostJsonAsync("/relationships/director/report_actions", new JObject
                {
                    ["campaignId"] = GetCampaignId(),
                    ["receipts"] = receipts
                }).ConfigureAwait(false);
                if (response.Value<bool?>("ok") != true
                    || (response.Value<int?>("reportedCount") ?? 0) != receipts.Count)
                    throw new InvalidOperationException("The server did not accept every relationship action receipt.");
                return true;
            }
            catch (Exception ex) { ReignLog.Warn("Relationship director action batch report failed: " + ex.Message); return false; }
        }

        private static JObject BuildAmbientRelationshipPresenceSnapshot()
        {
            List<Hero> eligible = Hero.AllAliveHeroes.Where(IsAmbientRelationshipParticipant).ToList();
            List<JObject> groups = BuildRelationshipPresenceGroups(eligible, false);
            HashSet<string> presentIds = new HashSet<string>(groups
                .SelectMany(x => (x["heroIds"] as JArray ?? new JArray()).Values<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            List<Hero> participants = eligible.Where(x => presentIds.Contains(x.StringId)).ToList();
            var politics = Reign.Client.Government.Campaign.ReignGovernmentCampaignBehavior.CaptureRulerPoliticalRelations(ReignServices.Government, eligible);
            return new JObject
            {
                ["campaignId"] = GetCampaignId(),["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
                ["worldDay"] = CurrentDirectorDay(),["playerId"] = Hero.MainHero?.StringId ?? string.Empty,["playerClanId"] = Clan.PlayerClan?.StringId ?? string.Empty,
                ["presenceGroups"] = new JArray(groups),["heroes"] = new JArray(participants.Select(BuildAmbientLifecycleHero)),
                ["rulerWeek"] = new JObject { ["complete"] = true, ["daysPerWeek"] = CampaignTime.DaysInWeek, ["pairs"] = politics }
            };
        }

        private static JObject BuildAmbientLifecycleHero(Hero hero)
        {
            Clan clan = hero?.Clan;
            Kingdom kingdom = clan?.Kingdom;
            ReadNativeMarriageEligibility(hero, out bool nativeCanMarry,
                out bool nativeMarriageClanSuitable);
            JObject row = new JObject
            {
                ["i"] = hero?.StringId ?? string.Empty,
                ["a"] = hero?.Age ?? 0f,
                ["s"] = hero?.Spouse?.StringId ?? string.Empty,
                ["fa"] = hero?.Father?.StringId ?? string.Empty,
                ["mo"] = hero?.Mother?.StringId ?? string.Empty,
                ["c"] = clan?.StringId ?? string.Empty,
                ["k"] = kingdom?.StringId ?? string.Empty,
                ["ch"] = hero?.Children?.Count ?? 0,
                ["an"] = BuildMarriageAncestorIds(hero),
                ["m"] = nativeCanMarry ? 1 : 0,
                ["u"] = nativeMarriageClanSuitable ? 1 : 0
            };
            if (hero?.IsFemale == true) row["f"] = 1;
            if (hero?.IsPregnant == true) row["p"] = 1;
            if (hero?.IsLord == true) row["n"] = 1;
            if (hero?.IsNotable == true) row["o"] = 1;
            if (kingdom?.Leader == hero) row["r"] = 1;
            if (clan?.Leader == hero) row["l"] = 1;
            return row;
        }

        private static JObject BuildOpeningRelationshipHero(Hero hero)
        {
            Clan clan = hero?.Clan;
            Kingdom kingdom = clan?.Kingdom;
            return new JObject
            {
                ["heroStringId"] = hero?.StringId ?? string.Empty,
                ["name"] = hero?.Name?.ToString() ?? string.Empty,
                ["age"] = hero?.Age ?? 0f,
                ["isAdult"] = hero != null && !hero.IsChild && hero.Age >= 18f,
                ["isAlive"] = hero?.IsAlive ?? false,
                ["isPlayer"] = hero == Hero.MainHero,
                ["isPrisoner"] = hero?.IsPrisoner ?? false,
                ["isFemale"] = hero?.IsFemale ?? false,
                ["isLord"] = hero?.IsLord ?? false,
                ["isNotable"] = hero?.IsNotable ?? false,
                ["isWanderer"] = hero?.IsWanderer ?? false,
                ["isClanLeader"] = clan?.Leader == hero,
                ["isRuler"] = kingdom?.Leader == hero,
                ["spouseId"] = hero?.Spouse?.StringId ?? string.Empty,
                ["fatherId"] = hero?.Father?.StringId ?? string.Empty,
                ["motherId"] = hero?.Mother?.StringId ?? string.Empty,
                ["clanId"] = clan?.StringId ?? string.Empty,
                ["kingdomId"] = kingdom?.StringId ?? string.Empty
            };
        }

        private static JObject BuildRelationshipDirectorSnapshot()
        {
            int ambientHeroCount = Hero.AllAliveHeroes.Count(IsAmbientRelationshipParticipant);
            // This endpoint evaluates political marriages only. Ambient presence,
            // pair relations and non-noble profiles have their own daily input path;
            // constructing them here created a multi-megabyte unused social graph.
            bool playerLetters = Reign.Client.Relationships.Campaign.ReignRelationshipCampaignBehavior.WeddingFeatureReady;
            var nobles = Hero.AllAliveHeroes.Where(x => x != null && x.IsAlive && x.IsLord && !x.IsChild && x.Age >= 18f);
            if (playerLetters && Hero.MainHero?.IsAlive == true && !Hero.MainHero.IsChild)
                nobles = nobles.Concat(new[] { Hero.MainHero }).Distinct();
            JArray nobleRows = new JArray(nobles.Select(BuildDirectorHero));
            JArray clans = new JArray(Clan.All.Where(c => c != null && !c.IsEliminated && !c.IsBanditFaction && !c.IsRebelClan).Select(c => new JObject
            {
                ["clanId"] = c.StringId,
                ["name"] = c.Name?.ToString() ?? c.StringId,
                ["leaderId"] = c.Leader?.StringId ?? string.Empty,
                ["kingdomId"] = c.Kingdom?.StringId ?? string.Empty,
                ["cultureId"] = c.Culture?.StringId ?? string.Empty,
                ["tier"] = c.Tier,
                ["fiefCount"] = c.Fiefs.Count,
                ["leaderGold"] = c.Leader?.Gold ?? 0,
                ["renown"] = c.Renown,
                ["gold"] = c.Gold,
                ["influence"] = c.Influence,
                ["isPlayerClan"] = c == Clan.PlayerClan,
                ["isRulingClan"] = c.Kingdom != null && c.Kingdom.RulingClan == c,
                ["memberIds"] = new JArray(c.AliveLords.Where(h => h != null).Select(h => h.StringId))
            }));
            JArray kingdoms = new JArray(Kingdom.All
                .Where(k => k != null && !k.IsEliminated)
                .Select(k => new JObject
                {
                    ["kingdomId"] = k.StringId,
                    ["name"] = k.Name?.ToString() ?? k.StringId,
                    ["cultureId"] = k.Culture?.StringId ?? string.Empty,
                    ["leaderId"] = k.Leader?.StringId ?? string.Empty,
                    ["cityIds"] = new JArray(Settlement.All
                        .Where(s => s != null && s.IsTown && s.MapFaction == k)
                        .OrderBy(s => s.StringId, StringComparer.OrdinalIgnoreCase)
                        .Select(s => s.StringId)),
                    ["cities"] = new JArray(Settlement.All
                        .Where(s => s != null && s.IsTown && s.MapFaction == k)
                        .OrderBy(s => s.StringId, StringComparer.OrdinalIgnoreCase)
                        .Select(s => new JObject
                        {
                            ["settlementId"] = s.StringId,
                            ["name"] = s.Name?.ToString() ?? s.StringId
                        }))
                }));
            return new JObject
            {
                ["campaignId"] = GetCampaignId(),["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
                ["worldDay"] = CurrentDirectorDay(),["playerId"] = Hero.MainHero?.StringId ?? string.Empty,["playerClanId"] = Clan.PlayerClan?.StringId ?? string.Empty,
                ["nativeYear"] = CampaignTime.Now.GetYear,
                ["periodIndex"] = Reign.Relationships.ArrangedMarriagePolicy.Period(CurrentDirectorDay()),
                ["snapshotKind"] = "political_marriage_only_v1", ["ambientHeroCount"] = ambientHeroCount,
                ["playerMarriageLetters"] = playerLetters,
                ["presenceGroups"] = new JArray(),["heroes"] = new JArray(),["nobles"] = nobleRows,["clans"] = clans,
                ["kingdoms"] = kingdoms
            };
        }

        private static List<JObject> BuildRelationshipPresenceGroups(List<Hero> participants, bool includeNativeRelations)
        {
            // Every NPC belongs to exactly one daily social pool. This keeps
            // passive relationship work linear and prevents a hero in a party
            // at a settlement from receiving two compatibility encounters.
            var assignments = participants
                .Where(x => x != null && x != Hero.MainHero)
                .Select(hero =>
                {
                    MobileParty party = hero.PartyBelongedTo;
                    Settlement settlement = hero.CurrentSettlement
                        ?? party?.CurrentSettlement;
                    if (party == MobileParty.MainParty)
                        return new { Hero = hero, Kind = "player_party", Id = party.StringId };
                    if (party?.Army != null && party.Army.LeaderParty != null)
                        return new { Hero = hero, Kind = "army", Id = party.Army.LeaderParty.StringId };
                    if (settlement != null && !string.IsNullOrWhiteSpace(settlement.StringId))
                        return new { Hero = hero, Kind = "settlement", Id = settlement.StringId };
                    if (party != null && !string.IsNullOrWhiteSpace(party.StringId))
                        return new { Hero = hero, Kind = "party", Id = party.StringId };
                    return new { Hero = hero, Kind = string.Empty, Id = string.Empty };
                })
                .Where(x => !string.IsNullOrWhiteSpace(x.Kind)
                    && !string.IsNullOrWhiteSpace(x.Id));
            return assignments
                .GroupBy(x => x.Kind + "|" + x.Id,
                    StringComparer.OrdinalIgnoreCase)
                // Preserve singleton locations for the daily low-judgment fling
                // poll. Ordinary relationship matching safely produces no pair,
                // while a passing singleton remains auditable as unmatched.
                .Where(group => group.Count() >= 1)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    var first = group.First();
                    return BuildPresenceGroup(first.Kind, first.Id,
                        group.Select(x => x.Hero).ToList(),
                        includeNativeRelations);
                }).ToList();
        }

        private static JObject BuildPresenceGroup(string kind, string id, List<Hero> members, bool includeNativeRelations)
        {
            JArray relations = new JArray();
            if (includeNativeRelations)
            {
                for (int i = 0; i < members.Count; i++)
                    for (int j = i + 1; j < members.Count; j++)
                        relations.Add(new JObject { ["heroAId"] = members[i].StringId, ["heroBId"] = members[j].StringId, ["value"] = members[i].GetRelation(members[j]) });
            }
            JObject group = new JObject
            {
                ["kind"] = kind,
                ["id"] = id,
                ["heroIds"] = new JArray(members.Select(x => x.StringId))
            };
            if (includeNativeRelations) group["nativeRelations"] = relations;
            return group;
        }

        private static bool IsAmbientRelationshipParticipant(Hero hero)
        {
            if (hero == null || hero == Hero.MainHero || !hero.IsAlive || hero.IsChild || hero.Age < 18f || hero.IsPrisoner) return false;
            return true;
        }

        private static JObject BuildDirectorHero(Hero hero)
        {
            Clan clan = hero?.Clan;
            Kingdom kingdom = clan?.Kingdom;
            Settlement currentSettlement = hero?.CurrentSettlement ?? hero?.PartyBelongedTo?.CurrentSettlement;
            ReadNativeMarriageEligibility(hero, out bool nativeCanMarry,
                out bool nativeMarriageClanSuitable);
            return new JObject
            {
                ["heroStringId"] = hero?.StringId ?? string.Empty,["name"] = hero?.Name?.ToString() ?? string.Empty,["age"] = hero?.Age ?? 0f,
                ["isFemale"] = hero?.IsFemale ?? false,["isAlive"] = hero?.IsAlive ?? false,["isPregnant"] = hero?.IsPregnant ?? false,
                ["childrenCount"] = hero?.Children?.Count ?? 0,["spouseId"] = hero?.Spouse?.StringId ?? string.Empty,["clanId"] = clan?.StringId ?? string.Empty,
                ["kingdomId"] = kingdom?.StringId ?? string.Empty,["cultureId"] = hero?.Culture?.StringId ?? string.Empty,
                ["fatherId"] = hero?.Father?.StringId ?? string.Empty,["motherId"] = hero?.Mother?.StringId ?? string.Empty,
                ["isClanLeader"] = clan?.Leader == hero,["isRulingClanMember"] = kingdom != null && kingdom.RulingClan == clan,
                ["isLord"] = hero?.IsLord ?? false,["isNotable"] = hero?.IsNotable ?? false,["isWanderer"] = hero?.IsWanderer ?? false,["isPrisoner"] = hero?.IsPrisoner ?? false,
                ["nativeCanMarry"] = nativeCanMarry,["nativeMarriageClanSuitable"] = nativeMarriageClanSuitable,
                ["marriageAncestorIds"] = BuildMarriageAncestorIds(hero),["activeCourtships"] = BuildActiveCourtships(hero),
                ["nativeRelationToLeader"] = clan?.Leader != null && clan.Leader != hero ? hero.GetRelation(clan.Leader) : 0,
                ["currentSettlementId"] = currentSettlement?.StringId ?? string.Empty,
                ["currentSettlementKingdomId"] = currentSettlement?.OwnerClan?.Kingdom?.StringId ?? string.Empty,
                ["clanTier"] = clan?.Tier ?? 0,["clanRenown"] = clan?.Renown ?? 0f,["clanGold"] = clan?.Gold ?? 0,
                ["clanFiefCount"] = clan?.Fiefs?.Count ?? 0,["influence"] = clan?.Influence ?? 0f,
                ["isRuler"] = kingdom?.Leader == hero,["leadership"] = hero?.GetSkillValue(DefaultSkills.Leadership) ?? 0,
                ["traits"] = BuildTraitProfile(hero),["skills"] = BuildSkillProfile(hero)
            };
        }

        private static void ReadNativeMarriageEligibility(Hero hero,
            out bool nativeCanMarry, out bool nativeMarriageClanSuitable)
        {
            nativeCanMarry = false;
            nativeMarriageClanSuitable = false;
            try
            {
                if (hero == null
                    || TaleWorlds.CampaignSystem.Campaign.Current?.Models?.MarriageModel == null)
                    return;
                nativeCanMarry = hero.CanMarry();
                nativeMarriageClanSuitable = TaleWorlds.CampaignSystem.Campaign.Current.Models.MarriageModel
                    .IsClanSuitableForMarriage(hero.Clan);
            }
            catch
            {
                nativeCanMarry = false;
                nativeMarriageClanSuitable = false;
            }
        }

        private static JArray BuildMarriageAncestorIds(Hero hero)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectMarriageAncestors(hero, 3, ids);
            return new JArray(ids.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        }

        private static void CollectMarriageAncestors(Hero hero, int remainingDepth, HashSet<string> ids)
        {
            if (hero == null || remainingDepth <= 0) return;
            foreach (Hero parent in new[] { hero.Father, hero.Mother })
            {
                if (parent == null || string.IsNullOrWhiteSpace(parent.StringId) || !ids.Add(parent.StringId)) continue;
                CollectMarriageAncestors(parent, remainingDepth - 1, ids);
            }
        }

        private static JArray BuildActiveCourtships(Hero hero)
        {
            JArray rows = new JArray();
            if (hero == null || Romance.RomanticStateList == null) return rows;
            foreach (Romance.RomanticState state in Romance.RomanticStateList
                .Where(x => x != null && x.Level >= Romance.RomanceLevelEnum.MatchMadeByFamily
                    && (x.Person1 == hero || x.Person2 == hero)))
            {
                Hero partner = state.Partner(hero);
                if (partner == null || string.IsNullOrWhiteSpace(partner.StringId)) continue;
				// Direct NPC divorce used to leave Bannerlord's Marriage romance
				// record behind. Never advertise that stale native record as an
				// active courtship after reciprocal spouse state has ended.
				if (state.Level == Romance.RomanceLevelEnum.Marriage
					&& (hero.Spouse != partner || partner.Spouse != hero)) continue;
                rows.Add(new JObject
                {
                    ["heroId"] = partner.StringId,
                    ["clanId"] = partner.Clan?.StringId ?? string.Empty,
                    ["level"] = state.Level.ToString()
                });
            }
            return rows;
        }

        private static Hero FindLivingHero(string id) => Hero.AllAliveHeroes.FirstOrDefault(x => x != null && string.Equals(x.StringId, id, StringComparison.OrdinalIgnoreCase));
        internal static double CurrentDirectorDay() => TaleWorlds.CampaignSystem.Campaign.Current == null ? 0d : CampaignTime.Now.ToDays;
    }

    public sealed class ReignConceptionAttemptResult
    {
        public bool ShowWarning { get; set; }
        public bool Ok { get; set; } public bool Verified { get; set; } public bool Eligible { get; set; } public bool Success { get; set; }
        public bool Cancelled { get; set; } public bool RollPerformed { get; set; } public string Decision { get; set; } = string.Empty; public string AttemptId { get; set; } = string.Empty;
        public double Chance { get; set; } public double Roll { get; set; } = -1d; public string ConceptionId { get; set; } = string.Empty;
        public string MotherId { get; set; } = string.Empty; public string BiologicalFatherId { get; set; } = string.Empty; public string LegalFatherId { get; set; } = string.Empty;
        public float DueDay { get; set; } public string Error { get; set; } = string.Empty;
    }

    public sealed class ReignDirectorRunResult
    {
        public bool Ok { get; set; } public bool Skipped { get; set; } public string Reason { get; set; } = string.Empty; public string RunId { get; set; } = string.Empty;
        public int EventCount { get; set; } public int CandidateCount { get; set; } public string Error { get; set; } = string.Empty;
    }

    public sealed class ReignAmbientRelationshipRunResult
    {
        public bool Ok { get; set; }
        public bool Idempotent { get; set; }
        public string RunId { get; set; } = string.Empty;
        public int ProcessedPairs { get; set; }
        public int ChangedDirections { get; set; }
        public int NativeChangesQueued { get; set; }
        public long DurationMs { get; set; }
        public ReignNativeRelationSyncPlan NativeSyncPlan { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    public sealed class ReignNativeRelationSyncPlan
    {
        public string PlanId { get; set; } = string.Empty;
        public string TimelineId { get; set; } = string.Empty;
        public double WorldDay { get; set; }
        public int TargetCount { get; set; }
        public List<ReignNativeRelationSyncTarget> Targets { get; } = new List<ReignNativeRelationSyncTarget>();
    }

    public sealed class ReignNativeRelationSyncTarget
    {
        public string PairKey { get; set; } = string.Empty;
        public string HeroAId { get; set; } = string.Empty;
        public string HeroBId { get; set; } = string.Empty;
        public int TargetRelation { get; set; }
        public int Revision { get; set; } = 1;
    }

    public sealed class ReignNativeRelationSyncFailure
    {
        public string PairKey { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    public sealed class ReignNativeRelationSyncProgress
    {
        public string PlanId { get; set; } = string.Empty;
        public string TimelineId { get; set; } = string.Empty;
        public int AppliedCount { get; set; }
        public int AlreadyAlignedCount { get; set; }
        public int ObsoleteCount { get; set; }
        public int FailedCount { get; set; }
        public int RemainingCount { get; set; }
        public long DurationMs { get; set; }
        public string LastError { get; set; } = string.Empty;
        public List<string> ObsoletePairKeys { get; } = new List<string>();
        public List<ReignNativeRelationSyncFailure> FailedPairs { get; } = new List<ReignNativeRelationSyncFailure>();
    }

    public sealed class ReignDirectorAction
    {
        public string DirectorActionId { get; set; } = string.Empty; public string ActionType { get; set; } = string.Empty;
        public string ActorId { get; set; } = string.Empty; public string TargetId { get; set; } = string.Empty; public JObject Payload { get; set; } = new JObject();
    }
}
