using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Reign.Client.UI;
using Reign.Client.World;
using Reign.Shared;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;
using Reign.Client.Dialogue.UI;
using Reign.Client.Platform.Integration;
using Reign.Client.Relationships.Integration;
using Reign.Client.Relationships.UI;
using Reign.Client.WorldSimulation.CampaignCommands;
using Reign.Client.WorldSimulation.World;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Relationships.Campaign
{
    public sealed class ReignPlayerApproachCampaignBehavior : CampaignBehaviorBase
    {
        public static ReignPlayerApproachCampaignBehavior Instance => ReignServices.PlayerApproach;
        private List<JObject> _requests = new List<JObject>();
        private string _journal = "", _keepVisit = "";
        private JObject _pursuit;
        private List<JObject> _patrolRestores = new List<JObject>();
        private bool _evaluating, _deciding;
        private float _retryDelay;
        private CampaignTimeControlMode _priorTime;
        private int _epoch;
        private List<string> _passedContacts = new List<string>();
        private JObject _shownRequest;
        private ReignPlayerApproachPopup _popup;
        private static bool Enabled(JObject request) => ReignPlayerApproachClient.ApproachKindEnabled(request?.Value<string>("kind"));
        internal void ApplyApproachOptions()
        {
            if (!ReignPlayerApproachClient.ApproachKindEnabled("patrol"))
            { CancelPursuit("disabled"); _passedContacts.Clear(); }
            foreach (JObject request in _requests.Where(r => !Enabled(r)).ToList())
                if (string.IsNullOrWhiteSpace(request.Value<string>("pendingChoice"))) QueueCancel(request);
            if (_shownRequest != null && !Enabled(_shownRequest))
            {
                _popup?.CancelIfTop();
                if (!ReignPlayerApproachPopup.IsOpen) { ReleaseTime(_shownRequest); _shownRequest = null; _popup = null; }
            }
            // Drain cancellation even when native time is paused or another screen is up.
            JObject cancelled = _requests.FirstOrDefault(r => r.Value<string>("pendingChoice") == "cancel");
            if (!_deciding && cancelled != null && Ready()) _ = ResolveDecisionAsync(cancelled, "cancel");
        }
        private bool CurrentOwner(NativeCampaign owner, int epoch) => ReferenceEquals(owner, NativeCampaign.Current) && Instance == this && epoch == _epoch;
        private readonly Dictionary<string, PatrolAnchor> _scanAnchors = new Dictionary<string, PatrolAnchor>();
        private sealed class PatrolAnchor
        {
            internal CampaignVec2 Center, Destination;
            internal string SettlementId = "", OrderId = "", Label = "";
            internal int Revision;
            internal bool Waypoint;

            internal bool Matches(PatrolAnchor other) => OrderId == other.OrderId && Revision == other.Revision
                && SettlementId == other.SettlementId && Waypoint == other.Waypoint
                && Center.Distance(other.Center) <= 0.1f && Destination.Distance(other.Destination) <= 0.1f;
        }
        public override void RegisterEvents()
        {
            ReignServices.PlayerApproach = this;
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, OnHourly);
            CampaignEvents.TickEvent.AddNonSerializedListener(this, OnTick);
        }
        public override void SyncData(IDataStore store)
        {
            if (store.IsSaving) _journal = JsonConvert.SerializeObject(new JObject
                { ["requests"] = new JArray(_requests), ["pursuit"] = _pursuit, ["patrolRestores"] = new JArray(_patrolRestores),
                    ["priorTime"] = (int)_priorTime, ["passedContacts"] = new JArray(_passedContacts) });
            store.SyncData("ReignPlayerApproachesV1", ref _journal);
            if (store.IsLoading)
            {
                _epoch++;
                try
                {
                    var saved = string.IsNullOrWhiteSpace(_journal) ? new JObject() : JObject.Parse(_journal);
                    _requests = (saved["requests"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    _pursuit = saved["pursuit"] as JObject;
                    _patrolRestores = (saved["patrolRestores"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    if (_pursuit != null)
                        _pursuit = _requests.FirstOrDefault(r => RequestId(r) == RequestId(_pursuit)) ?? _pursuit;
                    _priorTime = (CampaignTimeControlMode)(saved.Value<int?>("priorTime") ?? 0);
                    _passedContacts = (saved["passedContacts"] as JArray ?? new JArray()).Values<string>().ToList();
                }
                catch { _requests.Clear(); _patrolRestores.Clear(); _pursuit = null; }
                _evaluating = _deciding = false; _keepVisit = "";
            }
        }
        private void OnHourly()
        {
            if (_evaluating || !Ready() || (!ReignPlayerApproachClient.ApproachKindEnabled("shared") && !ReignPlayerApproachClient.ApproachKindEnabled("patrol"))) return;
            _ = EvaluateSharedAndPatrolAsync();
        }
        private static bool Ready() => !ReignCampaignInitializationGate.IsPending
            && NativeCampaign.Current != null && MobileParty.MainParty != null
            && Platform.Settings.ReignSettings.Instance?.UseLocalServer != false
            && Hero.MainHero?.IsAlive == true && !Hero.MainHero.IsPrisoner && MobileParty.MainParty?.MapEvent == null;

        private async Task EvaluateSharedAndPatrolAsync()
        {
            NativeCampaign owner = NativeCampaign.Current; int epoch = _epoch;
            _evaluating = true;
            try
            {
                var presence = new HashSet<string>(ReignPlayerApproachClient.BuildPlayerAttentionPresence().OfType<JObject>().Select(x => x.Value<string>("heroId")));
                var shared = new JArray(Hero.AllAliveHeroes.Where(h => h != Hero.MainHero && presence.Contains(h.StringId))
                    .Select(h => ReignPlayerApproachClient.BuildApproachCandidate(h)));
                var patrols = CapturePatrolCandidates();
                int healthy = patrols.Count == 0 ? 0 : MobileParty.MainParty.MemberRoster.GetTroopRoster()
                    .Sum(t => Math.Max(0, t.Number - t.WoundedNumber));
                JObject response = ReignPlayerApproachClient.ApproachKindEnabled("shared")
                    ? await ReignPlayerApproachClient.EvaluateApproachesAsync("shared", shared).ConfigureAwait(false) : new JObject();
                await ReignMainThread.InvokeAsync(() => { if (CurrentOwner(owner, epoch)) Enqueue(response); }).ConfigureAwait(false);
                if (patrols.Count > 0)
                {
                    JObject patrol = await ReignMainThread.InvokeAsync(() => CurrentOwner(owner, epoch)
                        ? ReignPlayerApproachClient.EvaluateApproachesAsync("patrol", patrols, healthy) : Task.FromResult(new JObject())).Unwrap().ConfigureAwait(false);
                    await ReignMainThread.InvokeAsync(() =>
                    {
                        if (!CurrentOwner(owner, epoch)) return;
                        LogPatrolEvaluation(patrol);
                        BeginPatrol(patrol);
                    }).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { ReignLog.Warn("Approach evaluation failed: " + ex.Message); }
            finally { if (CurrentOwner(owner, epoch)) _evaluating = false; }
        }
        private JArray CapturePatrolCandidates()
        {
            _scanAnchors.Clear();
            var rows = new JArray();
            if (!ReignPlayerApproachClient.ApproachKindEnabled("patrol") || _pursuit != null
                || MobileParty.MainParty.CurrentSettlement != null) return rows;
            var rejected = new Dictionary<string, int>();
            void Reject(string reason) => rejected[reason] = rejected.TryGetValue(reason, out int count) ? count + 1 : 1;
            foreach (MobileParty party in MobileParty.All.Where(p => p != MobileParty.MainParty && p.LeaderHero?.IsLord == true))
            {
                string issue = PartyIssue(party);
                if (issue != null) { Reject(issue); continue; }
                float distance = party.Position.Distance(MobileParty.MainParty.Position);
                if (!PlayerApproachPolicy.PatrolWithinDistance(distance, PlayerApproachPolicy.PatrolAreaRadius)) { Reject("party_out_of_range"); continue; }
                if (!TryCapturePatrolAnchor(party, out PatrolAnchor anchor, out issue)) { Reject(issue); continue; }
                float anchorDistance = anchor.Center.Distance(MobileParty.MainParty.Position);
                if (!PlayerApproachPolicy.PatrolWithinDistance(anchorDistance, PlayerApproachPolicy.PatrolAreaRadius)) { Reject("anchor_out_of_range"); continue; }
                var row = ReignPlayerApproachClient.BuildApproachCandidate(party.LeaderHero, includeProfile: false);
                row["partyId"] = party.StringId;
                row["patrolling"] = true;
                row["hostile"] = false;
                row["protected"] = false;
                row["distance"] = distance;
                row["anchorDistance"] = anchorDistance;
                row["anchor"] = anchor.Label;
                rows.Add(row);
                _scanAnchors[party.StringId] = anchor;
            }
            ReignLog.Info("Patrol interception scan eligible=" + rows.Count + " " + string.Join(" ", rejected.Select(pair => pair.Key + "=" + pair.Value)));
            return rows;
        }

        private static string PartyIssue(MobileParty party)
        {
            if (party == null || !party.IsActive || !party.IsLordParty || party.LeaderHero?.IsLord != true
                || !party.LeaderHero.IsActive || !party.LeaderHero.IsAlive || party.LeaderHero.IsChild
                || party.LeaderHero.Age < 18 || party.LeaderHero.IsPrisoner) return "ineligible_party";
            if (party.Army != null || party.MapEvent != null || party.SiegeEvent != null || party.CurrentSettlement != null)
                return "party_unavailable";
            if (party.MapFaction == null || MobileParty.MainParty?.MapFaction == null
                || FactionManager.IsAtWarAgainstFaction(party.MapFaction, MobileParty.MainParty.MapFaction)) return "hostile_or_unknown";
            return ReignServices.TemporaryPartyGuest?.IsProtectedCamp(party) == true ? "protected" : null;
        }

        private static bool CompetingNativeMovement(MobileParty party) => party.IsFleeing() || (party.ShortTermBehavior switch
        {
            AiBehavior.None or AiBehavior.Hold or AiBehavior.GoAroundParty or AiBehavior.GoToPoint or AiBehavior.PatrolAroundPoint => false,
            AiBehavior.EscortParty => party.DefaultBehavior != AiBehavior.EscortParty || party.TargetParty != MobileParty.MainParty,
            _ => true
        });

        private static bool TryCapturePatrolAnchor(MobileParty party, out PatrolAnchor anchor, out string issue)
        {
            anchor = null;
            issue = "short_term_ai";
            if (CompetingNativeMovement(party)) return false;
            var order = ReignServices.CampaignCommand?.ActiveOrderFor(party.LeaderHero.StringId);
            issue = "not_patrolling";
            CampaignVec2 center;
            bool waypoint = false;
            if (order != null)
            {
                if (!ReignCampaignCommandBehavior.TryGetActivePatrolAnchor(order, party, out center, out waypoint)) return false;
            }
            else
            {
                if (party.DefaultBehavior != AiBehavior.PatrolAroundPoint) return false;
                center = party.TargetSettlement?.Position ?? party.TargetPosition;
            }
            var settlement = waypoint ? null : party.TargetSettlement;
            anchor = new PatrolAnchor { Center = center, Destination = settlement?.Position ?? party.TargetPosition, SettlementId = settlement?.StringId ?? "",
                Label = settlement?.Name?.ToString() ?? "", OrderId = order?.OrderId ?? "", Revision = order?.Revision ?? 0, Waypoint = waypoint };
            return true;
        }

        private static void LogPatrolEvaluation(JObject response)
        {
            string status = response?.Value<string>("status") ?? (response?.Value<bool?>("ok") == true ? "evaluated" : "unavailable");
            var checks = (response?["checks"] as JArray ?? new JArray()).OfType<JObject>().Take(24);
            ReignLog.Info("Patrol interception " + status + " " + string.Join(" ", checks.Select(row =>
                row.Value<string>("partyId") + ":" + row.Value<string>("status")
                + (row["distance"] == null ? "" : "(range=" + row["distance"] + " anchor=" + row["anchorDistance"] + ")")
                + (row["roll"] == null ? "" : "(roll=" + row["roll"] + " chance=" + row["chance"] + "%)"))));
        }

        private static string RequestId(JObject request) => request?.Value<string>("requestId");
        private static string PatrolPartyId(JObject request) => request?["heroes"]?[0]?.Value<string>("partyId") ?? "";
        private static string PatrolHeroId(JObject request) => request?["heroes"]?[0]?.Value<string>("heroId") ?? "";
        private static MobileParty PatrolParty(JObject request) => ReignObjectResolver.FindParty(PatrolPartyId(request));
        private static void LogPatrol(string phase, JObject request, string reason = "") =>
            ReignLog.Info("Patrol interception " + phase + " request=" + RequestId(request) + " party=" + PatrolPartyId(request) + " " + reason);

        private void BeginPatrol(JObject response)
        {
            JObject request = (response?["requests"] as JArray)?.OfType<JObject>().FirstOrDefault();
            if (request == null) return;
            string partyId = PatrolPartyId(request);
            MobileParty party = PatrolParty(request);
            string issue = !Enabled(request) ? "disabled" : !Ready() || MobileParty.MainParty.CurrentSettlement != null
                ? "player_unavailable" : _pursuit != null ? "pursuit_in_progress" : PartyIssue(party);
            if (issue == null && (party.LeaderHero.StringId != PatrolHeroId(request) || !_scanAnchors.ContainsKey(partyId))) issue = "party_changed";
            if (issue == null && !PlayerApproachPolicy.PatrolWithinPursuitWindow(CampaignTime.Now.ToDays - request.Value<double>("worldDay"))) issue = "expired";
            if (issue == null && TryCapturePatrolAnchor(party, out PatrolAnchor current, out issue))
            {
                PatrolAnchor anchor = _scanAnchors[partyId];
                if (!anchor.Matches(current)) issue = "patrol_changed";
                else if (!PlayerApproachPolicy.PatrolWithinDistance(current.Center.Distance(MobileParty.MainParty.Position), PlayerApproachPolicy.PatrolAreaRadius)
                    || !PlayerApproachPolicy.PatrolWithinDistance(party.Position.Distance(MobileParty.MainParty.Position), PlayerApproachPolicy.PatrolAreaRadius))
                    issue = "out_of_range";
                else
                {
                    request["anchorX"] = anchor.Center.ToVec2().X;
                    request["anchorY"] = anchor.Center.ToVec2().Y;
                    request["anchorSettlementId"] = anchor.SettlementId;
                    request["anchorOnLand"] = anchor.Center.IsOnLand;
                    request["waypoint"] = anchor.Waypoint;
                    request["destinationX"] = anchor.Destination.ToVec2().X;
                    request["destinationY"] = anchor.Destination.ToVec2().Y;
                    request["destinationOnLand"] = anchor.Destination.IsOnLand;
                    request["orderId"] = anchor.OrderId;
                    request["orderRevision"] = anchor.Revision;
                    request["contact"] = false;
                    _pursuit = request;
                    try
                    {
                        SetPartyAiAction.GetActionForEscortingParty(party, MobileParty.MainParty,
                            party.NavigationCapability, party.IsCurrentlyAtSea, MobileParty.MainParty.IsCurrentlyAtSea);
                        if (!OwnsEscort(party)) { CancelPursuit("escort_unavailable"); return; }
                        LogPatrol("started", request);
                    }
                    catch (Exception ex)
                    {
                        ReignLog.Warn("Patrol interception movement failed: " + ex.Message);
                        CancelPursuit("escort_failed");
                    }
                    return;
                }
            }
            LogPatrol("cancelled", request, issue);
            QueueCancel(request);
        }

        private static bool OwnsEscort(MobileParty party) => MobileParty.MainParty != null
            && party?.DefaultBehavior == AiBehavior.EscortParty && party.TargetParty == MobileParty.MainParty;

        private static bool OwnsPatrolOrder(MobileParty party, JObject request)
        {
            if (party?.LeaderHero?.StringId != PatrolHeroId(request)) return false;
            var order = ReignServices.CampaignCommand?.ActiveOrderFor(party.LeaderHero.StringId);
            return (order?.OrderId ?? "") == (request.Value<string>("orderId") ?? "")
                && (order?.Revision ?? 0) == request.Value<int>("orderRevision")
                && (order == null || ReignCampaignCommandBehavior.IsActivePatrolOrder(order));
        }

        private static CampaignVec2 SavedPoint(JObject request, string prefix, bool onLand) => new CampaignVec2(
            new TaleWorlds.Library.Vec2(request.Value<float>(prefix + "X"), request.Value<float>(prefix + "Y")),
            request.Value<bool?>(prefix + "OnLand") ?? onLand);

        private string PursuitIssue(MobileParty party, JObject request, bool contactRequired)
        {
            if (!Ready() || MobileParty.MainParty.CurrentSettlement != null) return "player_unavailable";
            string issue = PartyIssue(party);
            if (issue != null) return issue;
            if (!OwnsEscort(party) || !OwnsPatrolOrder(party, request)) return "patrol_changed";
            if (CompetingNativeMovement(party)) return "short_term_ai";
            if (!PlayerApproachPolicy.PatrolWithinDistance(SavedPoint(request, "anchor", party.Position.IsOnLand)
                .Distance(MobileParty.MainParty.Position), PlayerApproachPolicy.PatrolAreaRadius)) return "anchor_out_of_range";
            if (contactRequired)
                return PlayerApproachPolicy.PatrolWithinDistance(party.Position.Distance(MobileParty.MainParty.Position), PlayerApproachPolicy.PatrolContactRadius)
                    ? null : "contact_out_of_range";
            return PlayerApproachPolicy.PatrolWithinPursuitWindow(CampaignTime.Now.ToDays - request.Value<double>("worldDay")) ? null : "expired";
        }

        internal bool YieldPatrolOrder(MobileParty party, string orderId, int revision, string objective)
        {
            if (_pursuit == null || party?.StringId != PatrolPartyId(_pursuit)) return false;
            if (_pursuit.Value<string>("orderId") == orderId && _pursuit.Value<int>("orderRevision") == revision && objective == "patrol"
                && PursuitIssue(party, _pursuit, _pursuit.Value<bool>("contact")) == null) return true;
            CancelPursuit("order_review", restore: false);
            return false;
        }

        private void CancelPursuit(string reason, bool restore = true)
        {
            if (_pursuit == null) return;
            JObject request = _pursuit;
            LogPatrol("cancelled", request, reason);
            ReleasePursuit(restore);
            QueueCancel(request);
            if (_shownRequest == request) _popup?.CancelIfTop();
        }

        private void QueueCancel(JObject request)
        {
            var queued = _requests.FirstOrDefault(r => RequestId(r) == RequestId(request));
            var target = queued ?? request;
            if (target.Value<string>("kind") == "patrol" || string.IsNullOrWhiteSpace(target.Value<string>("pendingChoice")))
                target["pendingChoice"] = "cancel";
            if (queued == null) _requests.Add(request);
        }

        private void ReleasePursuit(bool restore)
        {
            JObject request = _pursuit;
            _pursuit = null;
            if (!restore) return;
            request["restoreUntil"] = CampaignTime.Now.ToDays + 1d;
            if (!TryRestorePatrol(request)) _patrolRestores.Add(request);
        }

        private static bool TryRestorePatrol(JObject request)
        {
            MobileParty party = PatrolParty(request);
            if (PartyIssue(party) != null || !OwnsEscort(party) || !OwnsPatrolOrder(party, request))
            {
                LogPatrol("restore_released", request, "ownership_or_eligibility_changed");
                return true;
            }
            // Let temporary native movement finish before touching the default order.
            if (CompetingNativeMovement(party))
            {
                if (CampaignTime.Now.ToDays < request.Value<double>("restoreUntil")) return false;
                LogPatrol("restore_released", request, "native_action_still_active");
                return true;
            }
            try
            {
                if (request.Value<bool>("waypoint"))
                    party.SetMoveGoToPoint(SavedPoint(request, "destination", party.Position.IsOnLand), party.NavigationCapability);
                else if (request["waypoint"] == null && ReignCampaignCommandBehavior.TryGetLastPatrolWaypoint(
                    ReignServices.CampaignCommand?.ActiveOrderFor(PatrolHeroId(request)), party, out CampaignVec2 legacyWaypoint))
                    party.SetMoveGoToPoint(legacyWaypoint, party.NavigationCapability);
                else
                {
                    Settlement settlement = Settlement.Find(request.Value<string>("anchorSettlementId") ?? "");
                    if (settlement != null) SetPartyAiAction.GetActionForPatrollingAroundSettlement(party, settlement,
                        party.NavigationCapability, party.IsCurrentlyAtSea, party.IsCurrentlyAtSea && settlement.HasPort);
                    else party.SetMovePatrolAroundPoint(SavedPoint(request, "anchor", party.Position.IsOnLand), party.NavigationCapability);
                }
                LogPatrol("restored", request);
            }
            catch (Exception ex) { ReignLog.Warn("Patrol interception restore failed: " + ex.Message); }
            return true;
        }

        internal bool ConsumeFriendlyEncounter(PartyBase a, PartyBase b)
        {
            if (a == null || b == null) return false;
            if (!ReignPlayerApproachClient.ApproachKindEnabled("patrol")) { CancelPursuit("disabled"); return false; }
            // Grace applies only to a noble initiating another collision before
            // departing. A deliberate player encounter keeps its normal route.
            if (b == PartyBase.MainParty && a.MobileParty != null && _passedContacts.Contains(a.MobileParty.StringId)
                && PartyIssue(a.MobileParty) == null && !CompetingNativeMovement(a.MobileParty)
                && a.MobileParty.Position.Distance(MobileParty.MainParty.Position) <= PlayerApproachPolicy.PatrolContactRadius) return true;
            if (_pursuit == null) return false;
            MobileParty party = PatrolParty(_pursuit);
            if (party == null || !((a == party.Party && b == PartyBase.MainParty) || (b == party.Party && a == PartyBase.MainParty))) return false;
            if (PursuitIssue(party, _pursuit, _pursuit.Value<bool>("contact")) != null
                || !PlayerApproachPolicy.PatrolWithinDistance(party.Position.Distance(MobileParty.MainParty.Position), PlayerApproachPolicy.PatrolContactRadius)) return false;
            return ReachPatrolContact(party);
        }

        private bool ReachPatrolContact(MobileParty party)
        {
            if (_pursuit["patrolContact"] is JObject) return true;
            double day = CampaignTime.Now.ToDays;
            double distance = party.Position.Distance(MobileParty.MainParty.Position);
            // An unanswered legacy prompt can recover contact only while its saved escort
            // is still valid and actually within the original pursuit window.
            if (!PlayerApproachPolicy.PatrolWithinPursuitWindow(day - _pursuit.Value<double>("worldDay"))) return false;
            _pursuit["contact"] = true;
            _pursuit["patrolContact"] = new JObject { ["day"] = day, ["distance"] = distance,
                ["heroId"] = PatrolHeroId(_pursuit), ["partyId"] = PatrolPartyId(_pursuit) };
            if (!_requests.Any(r => RequestId(r) == RequestId(_pursuit))) _requests.Add(_pursuit);
            LogPatrol("contact", _pursuit, "distance=" + distance.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            return true;
        }

        private void Enqueue(JObject response)
        {
            if (response?.Value<bool?>("ok") != true) return;
            foreach (JObject request in (response["requests"] as JArray ?? new JArray()).OfType<JObject>())
                if (!Enabled(request)) QueueCancel(request);
                else if (!_requests.Any(r => r.Value<string>("requestId") == request.Value<string>("requestId"))) _requests.Add(request);
        }
        private void OnTick(float dt)
        {
            if (ReignCampaignInitializationGate.IsPending || NativeCampaign.Current == null || MobileParty.MainParty == null) return;
            _patrolRestores.RemoveAll(TryRestorePatrol);
            if (!Ready()) { CancelPursuit("player_unavailable"); return; }
            _passedContacts.RemoveAll(id => { var party = ReignObjectResolver.FindParty(id);
                return PartyIssue(party) != null || party.Position.Distance(MobileParty.MainParty.Position) > PlayerApproachPolicy.PatrolContactRadius * 2; });
            if (_pursuit != null)
            {
                MobileParty party = PatrolParty(_pursuit);
                string issue = PursuitIssue(party, _pursuit, _pursuit.Value<bool>("contact"));
                if (issue != null) CancelPursuit(issue);
                else if (PlayerApproachPolicy.PatrolWithinDistance(party.Position.Distance(MobileParty.MainParty.Position), PlayerApproachPolicy.PatrolContactRadius)
                    && !ReachPatrolContact(party)) CancelPursuit("expired");
            }
            _retryDelay = Math.Max(0, _retryDelay - dt);
            if (!_deciding && _retryDelay <= 0 && _pursuit?["patrolContact"] is JObject && _pursuit.Value<bool?>("contactAcknowledged") != true
                && string.IsNullOrWhiteSpace(_pursuit.Value<string>("pendingChoice")))
            {
                _ = ReportPatrolContactAsync(_pursuit);
                return;
            }
            if (!ReignPlayerApproachPopup.CanPresentOnMap()) return;
            if (_deciding || ReignPlayerApproachPopup.IsOpen || ReignIndividualChatScreenManager.IsOpen || ReignPartyChatScreenManager.IsOpenOrPending
                || Mission.Current != null || _retryDelay > 0) return;
            string menu = TaleWorlds.CampaignSystem.Campaign.Current?.CurrentMenuContext?.GameMenu?.StringId ?? "";
            // Native castles use the castle menu as their keep landing page.
            string keep = (menu == "town_keep" || menu == "castle_keep"
                || (menu == "castle" && Settlement.CurrentSettlement?.IsCastle == true)) ? (Settlement.CurrentSettlement?.StringId ?? "") : "";
            if (ReignPlayerApproachClient.ApproachKindEnabled("keep") && keep.Length > 0 && keep != _keepVisit && !_evaluating)
            {
                _keepVisit = keep;
                var nobles = Dialogue.Runtime.ReignPartyChatSession.GetAvailableConversationHeroes().Where(EligibleKeepHero).ToList();
                _ = EvaluateKeepAsync(new JArray(nobles.Select(h => ReignPlayerApproachClient.BuildApproachCandidate(h))));
            }
            else if (keep.Length == 0 && menu != "") _keepVisit = "";
            if (_requests.Count == 0) return;
            JObject first = _requests[0];
            string choice = first.Value<string>("pendingChoice");
            if (!string.IsNullOrWhiteSpace(choice)) { _ = ResolveDecisionAsync(first, choice); return; }
            if (!Enabled(first) || !StillPresent(first)) { QueueCancel(first); return; }
            ShowRequest(first);
        }
        private async Task ReportPatrolContactAsync(JObject request)
        {
            NativeCampaign owner = NativeCampaign.Current;
            int epoch = _epoch;
            _deciding = true;
            try
            {
                JObject response = await ReignPlayerApproachClient.DecideApproachAsync(RequestId(request), "contact", request["patrolContact"] as JObject).ConfigureAwait(false);
                if (response.Value<bool?>("ok") != true) throw new InvalidOperationException(response.Value<string>("error") ?? "Patrol contact unavailable.");
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (!CurrentOwner(owner, epoch)) return;
                    request["contactAcknowledged"] = true;
                    if (_pursuit == request && response["request"]?.Value<string>("status") == "cancelled") CancelPursuit("server_cancelled");
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (CurrentOwner(owner, epoch)) { _retryDelay = 10; ReignLog.Warn("Patrol contact retained for retry: " + ex.Message); }
            }
            finally { if (CurrentOwner(owner, epoch)) _deciding = false; }
        }

        private async Task EvaluateKeepAsync(JArray nobles)
        {
            NativeCampaign owner = NativeCampaign.Current; int epoch = _epoch;
            _evaluating = true;
            try { var response = await ReignPlayerApproachClient.EvaluateApproachesAsync("keep", nobles).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() => { if (CurrentOwner(owner, epoch)) Enqueue(response); }).ConfigureAwait(false); }
            catch (Exception ex) { if (CurrentOwner(owner, epoch)) { _keepVisit = ""; _retryDelay = 10; ReignLog.Warn("Keep approach failed: " + ex.Message); } }
            finally { if (CurrentOwner(owner, epoch)) _evaluating = false; }
        }
        private static bool EligibleKeepHero(Hero hero)
        {
            if (hero == null || hero == Hero.MainHero || !hero.IsAlive || !hero.IsActive || hero.IsPrisoner
                || hero.IsChild || hero.Age < 18 || Settlement.CurrentSettlement == null || MobileParty.MainParty == null) return false;
            // Temporary noble guests can still be lords. Check both native party
            // ownership and the actual roster rather than treating lord status as external presence.
            return PlayerApproachPolicy.EligibleKeepNoble(hero.IsLord, hero.CurrentSettlement == Settlement.CurrentSettlement,
                hero.PartyBelongedTo == MobileParty.MainParty, MobileParty.MainParty.MemberRoster.Contains(hero.CharacterObject));
        }
        private bool StillPresent(JObject request)
        {
            if (request.Value<string>("kind") == "patrol")
                return _pursuit == request && request["patrolContact"] is JObject && PursuitIssue(PatrolParty(request), request, true) == null;
            var presence = new HashSet<string>(ReignPlayerApproachClient.BuildPlayerAttentionPresence().OfType<JObject>().Select(p => p.Value<string>("heroId")));
            return (request["heroes"] as JArray ?? new JArray()).OfType<JObject>().All(r =>
            {
                Hero hero = Hero.AllAliveHeroes.FirstOrDefault(h => h.StringId == r.Value<string>("heroId"));
                if (hero == null || !hero.IsAlive || hero.IsPrisoner) return false;
                if (request.Value<string>("kind") == "keep") return EligibleKeepHero(hero);
                return presence.Contains(hero.StringId);
            });
        }
        private void ShowRequest(JObject request)
        {
            // Recheck immediately before pausing time or replacing native focus.
            // An unready map leaves the invitation queued without a decision.
            ReignPlayerApproachPopup.TryPresentOnMap(() => ShowReadyRequest(request));
        }
        private static bool LacksSharedApproachContact(JObject request)
        {
            if (request.Value<string>("kind") != "shared") return false;
            var heroes = request["heroes"] as JArray;
            return heroes?.Count != 1 || heroes[0] is not JObject hero || hero["lastContact"] is not JObject contact
                || contact["exchange"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(contact.Value<string>("exchange"));
        }
        private void ShowReadyRequest(JObject request)
        {
            // A save can retain an unanswered invitation issued before the contact requirement.
            if (!Enabled(request) || !StillPresent(request) || LacksSharedApproachContact(request)) { QueueCancel(request); return; }
            string kind = request.Value<string>("kind"), names = string.Join(", ", (request["heroes"] as JArray).OfType<JObject>().Select(h => h.Value<string>("name")));
            string detail = kind == "shared" ? names + " is asking to speak with you." : kind == "patrol" ? names + "'s party is approaching you." : names + " wish to speak with you.";
            NativeCampaign owner = NativeCampaign.Current; int epoch = _epoch;
            if (request.Value<bool?>("timeHeld") != true) { _priorTime = owner.TimeControlMode; request["timeHeld"] = true; }
            TaleWorlds.CampaignSystem.Campaign.Current.TimeControlMode = CampaignTimeControlMode.Stop;
            var popup = new ReignPlayerApproachPopup(kind == "patrol" ? "A NOBLE'S PARTY" : "A REQUEST TO SPEAK", detail,
                kind == "shared" ? "Talk to them" : kind == "keep" ? "See what they want" : "Stop and see what they want",
                kind == "shared" ? "Tell them another time" : kind == "keep" ? "Avoid them" : "Nod and pass", accept =>
                { if (!CurrentOwner(owner, epoch)) return; string choice = Enabled(request) && (kind != "patrol" || StillPresent(request))
                        ? (accept ? "accept" : "refuse") : "cancel";
                    request["pendingChoice"] = choice; _ = ResolveDecisionAsync(request, choice); },
                () => { if (CurrentOwner(owner, epoch)) { QueueCancel(request); ReleaseTime(request); } });
            _shownRequest = request; _popup = popup;
            ScreenManager.PushScreen(popup);
            if (!popup.Initialized) { ScreenManager.PopScreen(); _retryDelay = 10; ReleaseTime(request); }
        }
        private void ReleaseTime(JObject request)
        {
            if (request.Value<bool?>("timeHeld") != true) return;
            if (NativeCampaign.Current != null && !NativeCampaign.Current.TimeControlModeLock) NativeCampaign.Current.TimeControlMode = _priorTime;
            request["timeHeld"] = false;
        }
        private async Task ResolveDecisionAsync(JObject request, string choice)
        {
            if (_deciding) return; _deciding = true;
            string kind = request.Value<string>("kind");
            if ((kind == "keep" || kind == "patrol") && !StillPresent(request)) choice = "cancel";
            NativeCampaign owner = NativeCampaign.Current; int epoch = _epoch;
            try
            {
                JObject response = await ReignPlayerApproachClient.DecideApproachAsync(RequestId(request), choice, request["patrolContact"] as JObject).ConfigureAwait(false);
                if (response.Value<bool?>("ok") != true) throw new InvalidOperationException(response.Value<string>("error") ?? "Approach decision unavailable.");
                JArray observations = await ReignMainThread.InvokeAsync(() => CurrentOwner(owner, epoch)
                    ? ReignPlayerApproachClient.ApplyApproachReceipts(response) : throw new InvalidOperationException("The approach campaign changed.")).ConfigureAwait(false);
                if (observations.Count > 0)
                {
                    JObject acknowledged = await ReignMainThread.InvokeAsync(() => CurrentOwner(owner, epoch)
                        ? ReignPlayerApproachClient.AcknowledgeApproachAsync(request.Value<string>("requestId"), observations)
                        : Task.FromResult(new JObject())).Unwrap().ConfigureAwait(false);
                    if (acknowledged.Value<bool?>("ok") != true) throw new InvalidOperationException("Native approach observation is awaiting acknowledgment.");
                }
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (!CurrentOwner(owner, epoch)) return;
                    bool stillPresent = StillPresent(request);
                    if (kind == "patrol" && stillPresent && response["request"]?.Value<string>("status") != "cancelled")
                    {
                        string partyId = PatrolPartyId(request);
                        if (partyId.Length > 0 && !_passedContacts.Contains(partyId)) _passedContacts.Add(partyId);
                    }
                    ReleaseTime(request);
                    var accepted = response["request"] as JObject;
                    string requestId = request.Value<string>("requestId");
                    if (accepted?.Value<string>("status") == "accepted" && !string.IsNullOrWhiteSpace(requestId)
                        && accepted.Value<string>("requestId") == requestId && Enabled(request) && stillPresent
                        && (kind == "patrol" ? choice == "accept" : choice != "cancel" || !LacksSharedApproachContact(request)))
                    {
                        var heroes = (accepted["heroes"] as JArray ?? new JArray()).OfType<JObject>()
                            .Select(r => Hero.AllAliveHeroes.FirstOrDefault(h => h.StringId == r.Value<string>("heroId")))
                            .Where(h => h != null).ToList();
                        if (request.Value<string>("kind") == "keep") ReignPartyChatScreenManager.OpenApproach(heroes, accepted);
                        else if (heroes.Count > 0)
                        {
                            Hero speaker = heroes[0];
                            bool opening = !(accepted["heard"] as JArray ?? new JArray()).Values<string>().Contains(speaker.StringId);
                            ReignIndividualChatScreenManager.OpenForHero(speaker,
                                new JObject { ["approachRequestId"] = requestId, ["approachOpening"] = opening }, null);
                        }
                        if (!ReignPartyChatScreenManager.IsOpenOrPending && !ReignIndividualChatScreenManager.IsOpen)
                            throw new InvalidOperationException("The accepted conversation could not open; its invitation is retained.");
                    }
                    if (_pursuit == request) ReleasePursuit(true);
                    _requests.Remove(request);
                    if (_shownRequest == request) { _shownRequest = null; _popup = null; }
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { if (CurrentOwner(owner, epoch)) { _retryDelay = 10; ReignLog.Warn("Approach decision retained for retry: " + ex.Message); } }
            finally { if (CurrentOwner(owner, epoch)) _deciding = false; }
        }
    }
}
