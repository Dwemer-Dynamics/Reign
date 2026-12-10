using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ReignShared.Spymaster;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Reign.Client.Characters.Integration;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.Spymaster.Campaign;
using Reign.Client.Spymaster.Integration;

namespace Reign.Client.Court.Campaign
{
    public sealed partial class ReignCourtCampaignBehavior
    {
        private const int OrganicLedgerMaxBatches = 48;
        internal const int OrganicLedgerMaxObservations = 16;
        internal const int OrganicLedgerMaxStoredJsonChars = 2048;
        private bool _spymasterAgentTickInFlight;
        private readonly HashSet<ReignForeignAgentRecord> _foreignAgentExposuresInFlight = new HashSet<ReignForeignAgentRecord>();
        private readonly HashSet<ReignSpymasterMission> _mitigationRequestsInFlight = new HashSet<ReignSpymasterMission>();
        private readonly HashSet<ReignSpymasterMission> _witnessRequests = new HashSet<ReignSpymasterMission>();

        public CourtOfficeAssignment ActiveSpymasterAssignment =>
            _offices.FirstOrDefault(x => x != null && x.IsActive && x.Office == ReignCourtOffice.Spymaster);

        public Hero ActiveSpymaster => FindHero(ActiveSpymasterAssignment?.HeroStringId);

        // The court owns the prepaid native mission. Save Sync can carry its exact identity,
        // but only the loaded court can change or settle it after the server confirms conversion.
        internal JObject CaptureWitnessOfficeBoundary()
        {
            var orders = new JArray();
            int uncertain = _mitigationRequestsInFlight.Count + _witnessRequests.Count;
            foreach (var mission in _spymasterState?.Missions ?? Enumerable.Empty<ReignSpymasterMission>())
            {
                if (mission == null || !IsWitnessOfficeOrder(mission)) continue;
                if (mission.State == ReignSpymasterMissionState.Succeeded &&
                    (mission.AgreementEffectState == "pending" || mission.AgreementEffectState == "uncertain"
                     || mission.AgreementEffectState == "recovery_required"))
                    uncertain++;
                if (mission.State != ReignSpymasterMissionState.Active) continue;
                if (orders.Count >= SpymasterMissionCapacity || string.IsNullOrEmpty(mission.MissionId)
                    || string.IsNullOrEmpty(mission.TargetStringId) || string.IsNullOrEmpty(mission.SpymasterHeroStringId))
                {
                    uncertain++;
                    continue;
                }
                orders.Add(WitnessOfficeTerms(mission));
            }
            return new JObject { ["version"] = 1, ["uncertain"] = uncertain,
                ["orders"] = new JArray(orders.OrderBy(order => (string)order["mission"], StringComparer.Ordinal)) };
        }

        private static bool IsWitnessOfficeOrder(ReignSpymasterMission mission) => mission.MissionType == "person_rumors"
            || ReignSpymasterCore.UsesKnownRumor(mission.MissionType) || IsSpymasterMitigation(mission)
            || mission.MissionType == "fabricate_positive" || mission.MissionType == "fabricate_moderate" || mission.MissionType == "fabricate_severe";

        private static bool UsesNumberedOffice(ReignSpymasterMission mission) =>
            mission.MissionType=="person_rumors" || ReignSpymasterCore.IsFabrication(mission.MissionType)
            || ReignSpymasterCore.UsesOfficeReport(mission.MissionType,mission.SocialItemId);

        private static JObject WitnessOfficeTerms(ReignSpymasterMission m) => new JObject
        {
            ["mission"] = m.MissionId, ["operation"] = m.MissionType, ["target"] = m.TargetStringId,
            ["agent"] = m.SpymasterHeroStringId, ["item"] = m.SocialItemId ?? "", ["gold"] = m.GoldCost,
            ["started"] = m.StartedDay.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            ["due"] = m.DueDay.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
        };

        internal void ReconcileWitnessOfficeBoundary(JArray orders)
        {
            if (orders == null || orders.Count == 0 || _spymasterState?.Missions == null) return;
            foreach (var terms in orders.OfType<JObject>())
            {
                var mission = _spymasterState.Missions.FirstOrDefault(m => m != null && m.MissionId == (string)terms["mission"]);
                if (mission == null || mission.State != ReignSpymasterMissionState.Active || !JToken.DeepEquals(WitnessOfficeTerms(mission),terms)) continue;
                if (UsesNumberedOffice(mission) && mission.WitnessAssignmentState != "confirmed")
                {
                    mission.WitnessAssignmentState = "pending";
                    _ = RegisterWitnessAssignmentAsync(mission);
                }
                else if (IsSpymasterMitigation(mission) && !ReignSpymasterCore.UsesOfficeReport(mission.MissionType,mission.SocialItemId))
                {
                    CancelUnavailableSpymasterMission(mission, CurrentDayFloat(), "The original social record has been archived and cannot be altered.");
                }
            }
        }

        private void CancelUnavailableSpymasterMission(ReignSpymasterMission mission, float day, string reason)
        {
            if (mission.State != ReignSpymasterMissionState.Active) return;
            ReignTestHarness.Current.Spymaster.DiscardMissionOutcome(mission.MissionId);
            mission.State = ReignSpymasterMissionState.Cancelled;
            mission.ResolvedDay = day;
            mission.ResultSummary = reason + " The prepaid funds were not recovered.";
            AppendMissionHistory(mission, mission.ResultSummary, day);
            _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved");
        }

        public ReignSpymasterState EnsureSpymasterState()
        {
            _spymasterState = _spymasterState ?? new ReignSpymasterState();
            _spymasterState.Missions = (_spymasterState.Missions ?? new List<ReignSpymasterMission>())
                .Where(x => x != null).OrderBy(x => x.StartedDay).ToList();
            _spymasterState.Effects = (_spymasterState.Effects ?? new List<ReignSpymasterSettlementEffect>())
                .Where(x => x != null).ToList();
            _spymasterState.ForeignAgents = (_spymasterState.ForeignAgents ?? new List<ReignForeignAgentRecord>())
                .Where(x => x != null).ToList();
            _spymasterState.ForeignAgentActions = (_spymasterState.ForeignAgentActions ?? new List<ReignForeignAgentActionRecord>())
                .Where(x => x != null).OrderBy(x => x.WorldDay).ToList();
            _spymasterState.AppliedForeignAgentActionIds = (_spymasterState.AppliedForeignAgentActionIds ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _spymasterState.OrganicTestLedgers = (_spymasterState.OrganicTestLedgers ?? new List<ReignSpymasterOrganicTestLedger>())
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.RunId)).GroupBy(x => x.RunId, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Last()).ToList();
            if (_spymasterState.OrganicTestLedgers.Count > 4)
                _spymasterState.OrganicTestLedgers = _spymasterState.OrganicTestLedgers
                    .Skip(_spymasterState.OrganicTestLedgers.Count - 4).ToList();
            foreach (ReignSpymasterOrganicTestLedger ledger in _spymasterState.OrganicTestLedgers)
            {
                ledger.InitialMissionIds = ledger.InitialMissionIds ?? new List<string>();
                ledger.InitialAgentHeroIds = ledger.InitialAgentHeroIds ?? new List<string>();
                ledger.InitialActionIds = ledger.InitialActionIds ?? new List<string>();
                ledger.InitialEffectIds = ledger.InitialEffectIds ?? new List<string>();
                ledger.MissionIds = (ledger.MissionIds ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                ledger.Batches = (ledger.Batches ?? new List<ReignSpymasterOrganicBatchRecord>()).Where(x => x != null).ToList();
                if (ledger.Batches.Count > OrganicLedgerMaxBatches)
                    ledger.Batches = ledger.Batches.Skip(ledger.Batches.Count - OrganicLedgerMaxBatches).ToList();
                foreach (ReignSpymasterOrganicBatchRecord batch in ledger.Batches)
                    batch.PreSnapshotJson = CompactOrganicStoredJson(batch.PreSnapshotJson, "batch_snapshot");
                ledger.ObservationJson = (ledger.ObservationJson ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => CompactOrganicStoredJson(x, "observation")).ToList();
                if (ledger.ObservationJson.Count > OrganicLedgerMaxObservations)
                    ledger.ObservationJson = ledger.ObservationJson.Skip(ledger.ObservationJson.Count - OrganicLedgerMaxObservations).ToList();
            }
            if (_spymasterState.Missions.Count > 250)
                _spymasterState.Missions = _spymasterState.Missions.Skip(_spymasterState.Missions.Count - 250).ToList();
            if (_spymasterState.ForeignAgentActions.Count > 250)
                _spymasterState.ForeignAgentActions = _spymasterState.ForeignAgentActions.Skip(_spymasterState.ForeignAgentActions.Count - 250).ToList();
            if (_spymasterState.AppliedForeignAgentActionIds.Count > 500)
                _spymasterState.AppliedForeignAgentActionIds = _spymasterState.AppliedForeignAgentActionIds.Skip(_spymasterState.AppliedForeignAgentActionIds.Count - 500).ToList();
            _spymasterState.Version = Math.Max(4, _spymasterState.Version);
            return _spymasterState;
        }

        private static string CompactOrganicStoredJson(string value, string kind)
        {
            string json = string.IsNullOrWhiteSpace(value) ? "{}" : value;
            if (json.Length <= OrganicLedgerMaxStoredJsonChars) return json;
            return new JObject
            {
                ["compacted"] = true,
                ["kind"] = kind ?? "snapshot",
                ["originalLength"] = json.Length
            }.ToString(Formatting.None);
        }

        public int ActiveSpymasterMissionCount => EnsureSpymasterState().Missions.Count(x => x.State == ReignSpymasterMissionState.Active);
        public int SpymasterMissionCapacity => ReignSpymasterBalance.MissionCapacity;

        public bool HasActiveSpymasterMissions(string heroStringId = null)
        {
            return EnsureSpymasterState().Missions.Any(x => x.State == ReignSpymasterMissionState.Active
                && (string.IsNullOrWhiteSpace(heroStringId) || string.Equals(x.SpymasterHeroStringId, heroStringId, StringComparison.OrdinalIgnoreCase)));
        }

        internal bool CanChangeSpymasterOffice(out string error)
        {
            error = string.Empty;
            CourtOfficeAssignment incumbent = ActiveSpymasterAssignment;
            if (incumbent != null && HasActiveSpymasterMissions(incumbent.HeroStringId))
            {
                error = "The current Spymaster cannot be dismissed or replaced while an operation is active.";
                return false;
            }
            return true;
        }

        public ReignSpymasterMissionQuote GetSpymasterQuote(string missionType, Hero targetHero,
            bool expandAudience = false, int discount = 0)
        {
            Hero spymaster = ActiveSpymaster;
            int roguery = spymaster?.GetSkillValue(DefaultSkills.Roguery) ?? 0;
            int tier = Math.Max(0, targetHero?.Clan?.Tier ?? 0);
            bool ruler = targetHero != null && targetHero.Clan?.Kingdom?.Leader == targetHero;
            return ReignSpymasterBalance.Quote(missionType, roguery, tier, ruler, expandAudience, discount);
        }

        public ReignSpymasterMissionQuote GetSpymasterQuote(string missionType,
            string targetType, string targetId, bool expandAudience = false, int discount = 0)
        {
            Hero targetHero = string.Equals(targetType, "person", StringComparison.OrdinalIgnoreCase)
                ? FindHero(targetId) : null;
            if (string.Equals(missionType, "assassinate_governor", StringComparison.OrdinalIgnoreCase))
                targetHero = FindSettlement(targetId)?.Town?.Governor;
            return GetSpymasterQuote(missionType, targetHero, expandAudience, discount);
        }

        public string StartSpymasterMission(string missionType, string targetType, string targetId,
            string targetName, string socialItemId = null, string fabricatedText = null, string agreementOperationId = null)
            => BeginSpymasterMission(missionType,targetType,targetId,targetName,socialItemId,fabricatedText,agreementOperationId,null);

        internal ReignSpymasterMission PrepareKnownRumor(string type,string target,string name,
            string item,string office,int reach,bool wider,int discount)
        {
            var spy=ActiveSpymaster;
            var person=FindHero(target);
            if (!ReignSpymasterCore.UsesOfficeReport(type,item) || person==null || spy==null) return null;
            var quote=GetSpymasterQuote(type,person,wider,discount);
            var draft=new ReignSpymasterMission {MissionType=type,TargetType="person",TargetStringId=target,
                TargetName=name,SpymasterHeroStringId=spy.StringId,SocialItemId=item,WitnessOfficeId=office,WitnessReach=reach,
                ExpandRumorAudience=wider,RumorEvidenceDiscount=discount,Roguery=spy.GetSkillValue(DefaultSkills.Roguery),
                ClanTier=Math.Max(0,person.Clan?.Tier??0),TargetIsRuler=person.Clan?.Kingdom?.Leader==person,GoldCost=quote.GoldCost,
                SuccessChance=quote.SuccessChance,DetectionChance=quote.DetectionChance,StartedDay=CurrentDayFloat()};
            draft.DueDay=draft.StartedDay+quote.DurationDays;
            return draft;
        }

        internal async System.Threading.Tasks.Task<string> StartKnownRumorAsync(ReignSpymasterMission draft,Func<bool> selectionCurrent)
        {
            if (draft==null) return "The agent or target is unavailable.";
            var fence=ReignServerClient.RequestFence.Capture();
            bool Current()=>fence.IsCurrent() && ReferenceEquals(Instance,this) && selectionCurrent();
            JObject admission=await ReignSpymasterServerClient.WitnessOperationAsync("issue",draft,fence,Current).ConfigureAwait(false);
            return await ReignMainThread.InvokeAsync(()=>
            {
                if (!Current()) return "The intelligence selection changed.";
                if (!WitnessReceiptMatches(admission,draft) || admission.Value<int?>("gold")!=draft.GoldCost ||
                    (string)admission["officeId"]!=draft.WitnessOfficeId || (string)admission["item"]!=draft.SocialItemId)
                    return (string)admission?["error"] ?? "The office could not confirm these exact terms.";
                return BeginSpymasterMission(draft.MissionType,"person",draft.TargetStringId,draft.TargetName,
                    draft.SocialItemId,"",draft.MissionId,draft);
            }).ConfigureAwait(false);
        }

        private static bool WitnessReceiptMatches(JObject response,ReignSpymasterMission mission) =>
            response?.Value<bool?>("ok")==true && (string)response["schema"]=="reign-witness-intelligence-v1" &&
            (string)response["campaignId"]==ReignCampaignIdentity.CurrentCampaignId() &&
            (string)response["timelineId"]==(ReignServices.WorldHistory?.TimelineId??"main") &&
            (string)response["missionId"]==mission.MissionId && (string)response["targetId"]==mission.TargetStringId &&
            (string)response["operation"]==mission.MissionType;

        private string BeginSpymasterMission(string missionType,string targetType,string targetId,string targetName,
            string socialItemId,string fabricatedText,string agreementOperationId,ReignSpymasterMission authorized)
        {
            if (ReignSpymasterCore.UsesOfficeReport(missionType,socialItemId) && authorized==null)
                return "Choose an exact report and audience in the Spymaster office.";
            if (ReignSpymasterCore.IsFabrication(missionType) && (string.IsNullOrWhiteSpace(fabricatedText) || fabricatedText.Trim().Length>2400))
                return "Describe the invented account in 1 to 2,400 characters.";
            if (!string.IsNullOrEmpty(agreementOperationId))
            {
                var previous = EnsureSpymasterState().Missions.FirstOrDefault(m => m.MissionId == agreementOperationId);
                if (previous != null) return previous.MissionType == missionType && previous.TargetType == targetType && previous.TargetStringId == targetId
                    && previous.SocialItemId == (socialItemId ?? "") && previous.FabricatedText == (fabricatedText ?? "")
                    && (authorized==null || (previous.GoldCost==authorized.GoldCost && previous.WitnessReach==authorized.WitnessReach
                        && previous.SpymasterHeroStringId==authorized.SpymasterHeroStringId && previous.WitnessOfficeId==authorized.WitnessOfficeId
                        && previous.ExpandRumorAudience==authorized.ExpandRumorAudience && previous.RumorEvidenceDiscount==authorized.RumorEvidenceDiscount))
                    ? "" : "This intelligence operation ID already belongs to different terms.";
            }
            if (!IsRuleModeActive) return "Only a reigning ruler may direct the intelligence service.";
            Hero spymaster = ActiveSpymaster;
            if (spymaster == null) return "Appoint a Spymaster first.";
            if (!spymaster.IsAlive || !spymaster.IsActive || spymaster.IsPrisoner)
                return "The Spymaster must be alive, active, and free.";
            if (ActiveSpymasterMissionCount >= SpymasterMissionCapacity)
                return "The intelligence service is at capacity (" + SpymasterMissionCapacity + " active operations).";

            Hero targetHero = string.Equals(targetType, "person", StringComparison.OrdinalIgnoreCase)
                ? FindHero(targetId) : null;
            Settlement targetSettlement = string.Equals(targetType, "settlement", StringComparison.OrdinalIgnoreCase)
                ? FindSettlement(targetId) : null;
            if (string.Equals(missionType, "assassinate_governor", StringComparison.OrdinalIgnoreCase))
                targetHero = targetSettlement?.Town?.Governor;
            if (targetHero == Hero.MainHero && missionType.StartsWith("assassinate", StringComparison.OrdinalIgnoreCase))
                return "The ruler cannot order their own assassination.";
            if (missionType.StartsWith("assassinate", StringComparison.OrdinalIgnoreCase)
                && targetHero?.IsNotable == true && targetHero.Issue != null)
                return "A notable attached to an active issue cannot be targeted.";
            if (targetType == "person" && targetHero == null) return "That person is no longer available.";
            if (targetType == "settlement" && targetSettlement == null) return "That settlement is no longer available.";
            if (string.Equals(missionType, "assassinate_governor", StringComparison.OrdinalIgnoreCase)
                && (targetHero == null || !targetHero.IsAlive))
                return "That settlement has no living governor to target.";

            ReignSpymasterMissionQuote quote =
                GetSpymasterQuote(missionType, targetType, targetId,authorized?.ExpandRumorAudience??false,authorized?.RumorEvidenceDiscount??0);
            if (authorized!=null && (targetHero?.IsAlive!=true || !targetHero.IsActive || spymaster.StringId!=authorized.SpymasterHeroStringId ||
                quote.GoldCost!=authorized.GoldCost || quote.SuccessChance!=authorized.SuccessChance || quote.DetectionChance!=authorized.DetectionChance ||
                CurrentDayFloat()-authorized.StartedDay>.25f))
                return "The agent, target or price changed before the order could be dispatched.";
            if ((Hero.MainHero?.Gold ?? 0) < quote.GoldCost)
                return "The treasury needs " + quote.GoldCost.ToString("N0") + " denars for this operation.";

            GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, null, quote.GoldCost, true);
            float day = authorized?.StartedDay ?? CurrentDayFloat();
            ReignSpymasterMission mission = new ReignSpymasterMission
            {
                MissionId = agreementOperationId ?? (ReignTestHarness.Current.Spymaster.Active
                    ? "spytest_" + ReignTestHarness.Current.Spymaster.RunId + "_" + Guid.NewGuid().ToString("N")
                    : "spy_" + Guid.NewGuid().ToString("N")),
                SpymasterHeroStringId = spymaster.StringId,
                MissionType = missionType ?? string.Empty,
                TargetType = targetType ?? string.Empty,
                TargetStringId = targetId ?? string.Empty,
                TargetName = targetName ?? targetId ?? "Unknown target",
                GoldCost = quote.GoldCost,
                Roguery = spymaster.GetSkillValue(DefaultSkills.Roguery),
                ClanTier = Math.Max(0, targetHero?.Clan?.Tier ?? 0),
                TargetIsRuler = targetHero != null && targetHero.Clan?.Kingdom?.Leader == targetHero,
                StartedDay = day,
                DueDay = day + quote.DurationDays,
                SuccessChance = quote.SuccessChance,
                DetectionChance = quote.DetectionChance,
                Harmful = quote.Harmful,
                State = ReignSpymasterMissionState.Active,
                SocialItemId = socialItemId ?? string.Empty,
                WitnessOfficeId=authorized?.WitnessOfficeId??"",WitnessReach=authorized?.WitnessReach??0,
                ExpandRumorAudience=authorized?.ExpandRumorAudience??false,RumorEvidenceDiscount=authorized?.RumorEvidenceDiscount??0,
                WitnessAssignmentState=authorized!=null || missionType=="person_rumors" || ReignSpymasterCore.IsFabrication(missionType) ? "pending" : "",
                FabricatedText = fabricatedText ?? string.Empty,
                RequestSummary = BuildRequestSummary(missionType, targetName, quote)
            };
            mission.History.Add("Assigned on day " + day.ToString("0.00") + ": " + mission.RequestSummary);
            mission.SponsorKingdomStringId = targetHero?.Clan?.Kingdom?.StringId
                ?? targetSettlement?.OwnerClan?.Kingdom?.StringId ?? string.Empty;
            EnsureSpymasterState().Missions.Add(mission);
            StateChanged?.Invoke();
            _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "assigned");
            if (mission.WitnessAssignmentState=="pending")
                _=RegisterWitnessAssignmentAsync(mission);
            return string.Empty;
        }

        private static string BuildRequestSummary(string type, string targetName, ReignSpymasterMissionQuote quote)
        {
            return (type ?? "operation").Replace('_', ' ') + " concerning " + (targetName ?? "the target")
                + "; cost " + quote.GoldCost.ToString("N0") + " denars; assessed success "
                + quote.SuccessChance.ToString("0") + "%; detection " + quote.DetectionChance.ToString("0") + "%.";
        }

        internal void ProcessSpymasterDailyTick()
        {
            ReignSpymasterState state = EnsureSpymasterState();
            float day = CurrentDayFloat();
            state.Effects.RemoveAll(x => x.EndDay <= day);
            foreach (var mission in state.Missions.Where(m=>UsesNumberedOffice(m) &&
                m.State==ReignSpymasterMissionState.Active && m.WitnessAssignmentState=="pending").ToList())
                _=RegisterWitnessAssignmentAsync(mission);
            foreach (var mission in state.Missions.Where(m=>m.State==ReignSpymasterMissionState.Succeeded &&
                UsesNumberedOffice(m) && m.WitnessAssignmentState!="legacy" &&
                (m.AgreementEffectState=="pending" || m.AgreementEffectState=="uncertain")).ToList())
                _=ConfirmWitnessMissionAsync(mission);
            foreach (ReignSpymasterMission mission in state.Missions.Where(mission =>
                mission.State == ReignSpymasterMissionState.Succeeded && IsSpymasterMitigation(mission) && !UsesNumberedOffice(mission)
                && (mission.AgreementEffectState == "pending" || mission.AgreementEffectState == "uncertain")
                && !_mitigationRequestsInFlight.Contains(mission)).ToList())
            {
                _ = ConfirmSpymasterMitigationAsync(mission, readReceipt: true);
            }

            foreach (ReignSpymasterMission mission in state.Missions
                .Where(x => x.State == ReignSpymasterMissionState.Active).ToList())
            {
                Hero assigned = FindHero(mission.SpymasterHeroStringId);
                if (assigned == null || !assigned.IsAlive || !assigned.IsActive || assigned.IsPrisoner)
                {
                    mission.State = ReignSpymasterMissionState.Failed;
                    mission.ResolvedDay = day;
                    mission.ResultSummary = "The operation failed immediately because its assigned Spymaster became unavailable. No funds were recovered.";
                    AppendMissionHistory(mission, mission.ResultSummary, day);
                    _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved");
                }
                else if (UsesNumberedOffice(mission) && mission.WitnessAssignmentState!="legacy" && assigned!=ActiveSpymaster)
                {
                    CancelUnavailableSpymasterMission(mission, day, "The assigned agent no longer holds this office.");
                }
                else if (mission.DueDay <= day)
                {
                    string invalidation = ValidateSpymasterMissionTarget(mission);
                    if (!string.IsNullOrWhiteSpace(invalidation))
                    {
                        CancelUnavailableSpymasterMission(mission, day, invalidation);
                    }
                    else if (mission.WitnessAssignmentState!="pending")
                        ResolveSpymasterMission(mission, assigned, day);
                }
            }

            if (day - state.LastAgentRecruitmentDay >= 5f && !_spymasterAgentTickInFlight)
            {
                state.LastAgentRecruitmentDay = day;
                _ = TickForeignAgentsAsync(day);
            }
            StateChanged?.Invoke();
        }

        internal void ResolveSpymasterMission(ReignSpymasterMission mission, Hero spymaster, float day)
        {
            if (mission.State != ReignSpymasterMissionState.Active) return;

            float outcomeRoll;
            if (!ReignTestHarness.Current.Spymaster.TryTakeMissionOutcome(mission.MissionId, out outcomeRoll))
                outcomeRoll = NextSpymasterRoll("mission_outcome");
            mission.OutcomeRoll = outcomeRoll * 100f;
            bool succeeded = mission.OutcomeRoll < mission.SuccessChance;
            mission.ResolvedDay = day;
            if (succeeded)
            {
                mission.State = ReignSpymasterMissionState.Succeeded;
                mission.AgreementEffectState = "applying";
                try
                {
                    ResolveSuccessfulSpymasterMission(mission, spymaster, day);
                }
                catch (Exception ex)
                {
                    if (mission.AgreementEffectState == "applying")
                    {
                        mission.AgreementEffectState = "recovery_required";
                        mission.ResultSummary = "The field operation succeeded, but its effect could not be confirmed.";
                    }
                    ReignLog.Exception("Resolving Spymaster operation " + mission.MissionId, ex);
                }
                ReignTestHarness.Current.Spymaster.DiscardMissionConsequence(mission.MissionId);
            }
            else
            {
                bool assassination = mission.MissionType.StartsWith("assassinate", StringComparison.OrdinalIgnoreCase);
                bool alwaysNoticed = mission.MissionType.StartsWith("person_", StringComparison.OrdinalIgnoreCase) || assassination;
                float detectionRoll = NextSpymasterRoll("mission_detection");
                mission.DetectionRoll = detectionRoll * 100f;
                mission.TargetNoticed = alwaysNoticed || mission.DetectionRoll < mission.DetectionChance;
                float attributionRoll = NextSpymasterRoll("mission_attribution");
                mission.AttributionRoll = attributionRoll * 100f;
                mission.PlayerIdentified = !assassination && mission.TargetNoticed
                    && mission.AttributionRoll < Math.Max(5f, Math.Min(95f, mission.DetectionChance * 0.7f));
                mission.State = mission.PlayerIdentified ? ReignSpymasterMissionState.Exposed : ReignSpymasterMissionState.Failed;
                mission.ResultSummary = mission.TargetNoticed
                    ? "The operation failed and the target discovered the inquiry" + (mission.PlayerIdentified ? ", tracing it to the ruler." : ". The sponsor remained concealed.")
                    : "The operation failed without alerting the target.";
                ApplyFailedMissionConsequences(mission, spymaster);
            }
            AppendMissionHistory(mission, mission.ResultSummary, day);
            if (!succeeded || (!IsSpymasterMitigation(mission) && !UsesNumberedOffice(mission)))
                _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved");
        }

        internal void ResolveSuccessfulSpymasterMission(ReignSpymasterMission mission, Hero spymaster, float day)
        {
            switch (mission.MissionType)
            {
                case "land_intelligence":
                    ReignSettlementSupplySnapshot snapshot = ReignCourtSupplyService.CreateSnapshot(FindSettlement(mission.TargetStringId)?.Town);
                    mission.ReportJson = snapshot == null ? "{}" : JsonConvert.SerializeObject(snapshot);
                    mission.ResultSummary = snapshot == null
                        ? "The agents returned, but the settlement no longer exists."
                        : BuildSettlementReport(snapshot);
                    mission.AgreementEffectState = snapshot == null ? "no_effect" : "completed";
                    break;
                case "person_skills":
                case "person_relationships":
                case "person_rumors":
                    Hero person = FindHero(mission.TargetStringId);
                    if (person?.IsAlive != true || !person.IsActive)
                    {
                        mission.ResultSummary = "The subject could not be located.";
                        mission.AgreementEffectState = "no_effect";
                        break;
                    }
                    mission.ResultSummary = BuildPersonReport(person, mission.MissionType);
                    mission.ReportJson = JsonConvert.SerializeObject(new { heroId = person.StringId, report = mission.ResultSummary });
                    if (mission.MissionType == "person_rumors")
                    {
                        mission.AgreementEffectState = "pending";
                        _ = ConfirmWitnessMissionAsync(mission);
                    }
                    else
                        mission.AgreementEffectState = "completed";
                    break;
                case "spread_known_rumor":
                case "embellish_known_rumor":
                    mission.ResultSummary="The agent has returned and is filing the result.";
                    mission.AgreementEffectState="pending";
                    _=ConfirmWitnessMissionAsync(mission);
                    break;
                case "counterintelligence":
                    int exposed = ExposeForeignAgentNetwork(day);
                    mission.ResultSummary = exposed == 0
                        ? "The network completed its sweep. No foreign network was exposed."
                        : exposed + " foreign agent" + (exposed == 1 ? " was" : "s were") + " exposed and neutralized.";
                    mission.AgreementEffectState = "completed";
                    break;
                case "disrupt_food":
                case "disrupt_construction":
                case "disrupt_security":
                case "disrupt_loyalty":
                    if (FindSettlement(mission.TargetStringId)?.Town == null)
                    {
                        mission.ResultSummary = "The network could no longer reach the target settlement.";
                        mission.AgreementEffectState = "no_effect";
                        break;
                    }
                    ReignSpymasterEffectSpec effect = ReignSpymasterCore.Effect(mission.MissionType);
                    AddSettlementEffect(mission, day, effect.EffectType, (float)effect.Magnitude, (float)effect.DurationDays);
                    mission.AgreementEffectState = "completed";
                    break;
                case "assassinate_governor":
                    ResolveAssassination(mission, FindSettlement(mission.TargetStringId)?.Town?.Governor);
                    break;
                case "assassinate_person":
                    ResolveAssassination(mission, FindHero(mission.TargetStringId));
                    break;
                case "mitigate_own_rumor":
                case "mitigate_own_reputation":
                case "mitigate_target_rumor":
                case "mitigate_target_reputation":
                    mission.ResultSummary = "The field operation succeeded. The social record is awaiting confirmation.";
                    mission.AgreementEffectState = "pending";
                    if (UsesNumberedOffice(mission)) _=ConfirmWitnessMissionAsync(mission);
                    else _ = ConfirmSpymasterMitigationAsync(mission, readReceipt: false);
                    break;
                case "fabricate_positive":
                case "fabricate_moderate":
                case "fabricate_severe":
                    mission.ResultSummary = "The field operation succeeded. The social record is awaiting confirmation.";
                    mission.AgreementEffectState = "pending";
                    if (mission.WitnessAssignmentState=="legacy" || string.IsNullOrEmpty(mission.WitnessAssignmentState))
                    {
                        _ = ApplySocialOperationAndRecordAsync(mission);
                        ApplyPositiveSocialRelation(mission);
                    }
                    else _=ConfirmWitnessMissionAsync(mission);
                    break;
                default:
                    mission.ResultSummary = "The network could not carry out this operation.";
                    mission.AgreementEffectState = "no_effect";
                    break;
            }
        }

        private void AddSettlementEffect(ReignSpymasterMission mission, float day, string type, float magnitude, float duration)
        {
            EnsureSpymasterState().Effects.Add(new ReignSpymasterSettlementEffect
            {
                SettlementStringId = mission.TargetStringId,
                EffectType = type,
                SourceKingdomStringId = Clan.PlayerClan?.Kingdom?.StringId ?? string.Empty,
                AgentHeroStringId = mission.SpymasterHeroStringId,
                StartDay = day,
                EndDay = day + duration,
                Magnitude = magnitude
            });
            mission.ResultSummary = "The network successfully disrupted " + type + " in " + mission.TargetName
                + " for approximately " + duration.ToString("0") + " days.";
        }

        internal void ResolveAssassination(ReignSpymasterMission mission, Hero victim)
        {
            if (victim == null || !victim.IsAlive || victim == Hero.MainHero)
            {
                mission.ResultSummary = "The target was already unavailable before the assassins arrived.";
                mission.AgreementEffectState = "no_effect";
                return;
            }
            if (victim.IsNotable && victim.Issue != null)
            {
                mission.ResultSummary = "The attempt was abandoned because the target became essential to an active issue.";
                mission.AgreementEffectState = "no_effect";
                return;
            }
            if (!victim.CanDie(KillCharacterAction.KillCharacterActionDetail.Murdered))
            {
                mission.ResultSummary = "The attempt reached the target, but campaign protections prevented the death.";
                mission.AgreementEffectState = "no_effect";
                return;
            }
            if (ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences)
            {
                ReignTestHarness.Current.Spymaster.RecordNativeIntent("assassination", new JObject { ["victimHeroId"] = victim.StringId, ["missionId"] = mission.MissionId });
                mission.ResultSummary = "The fixture recorded the attempt without applying its native effect.";
                mission.AgreementEffectState = "no_effect";
                return;
            }
            KillCharacterAction.ApplyByMurder(victim, null, true);
            if (victim.IsAlive)
            {
                mission.ResultSummary = "The attempt reached the target, but the campaign did not confirm the death.";
                mission.AgreementEffectState = "recovery_required";
                return;
            }
            mission.ResultSummary = victim.Name + " was assassinated. Native clan and kingdom succession has begun.";
            mission.AgreementEffectState = "completed";
        }

        internal void ApplyFailedMissionConsequences(ReignSpymasterMission mission, Hero spymaster)
        {
            Hero target = ResolveSpymasterConsequenceTarget(mission);
            bool assassination = mission.MissionType.StartsWith("assassinate", StringComparison.OrdinalIgnoreCase);
            if (!assassination && mission.PlayerIdentified && target != null && target != Hero.MainHero
                && !string.Equals(mission.MissionType, "fabricate_positive", StringComparison.OrdinalIgnoreCase))
            {
                int loss = ReignSpymasterCore.RelationLoss(mission.ClanTier, mission.Harmful, mission.TargetIsRuler);
                if (ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences)
                    ReignTestHarness.Current.Spymaster.RecordNativeIntent("relation_and_pressure", new JObject { ["targetHeroId"] = target.StringId, ["loss"] = loss, ["missionId"] = mission.MissionId });
                else
                {
                    ChangeRelationAction.ApplyRelationChangeBetweenHeroes(target, Hero.MainHero, -loss, true);
                    _ = ReignSpymasterServerClient.ApplyExposurePressureAsync(mission, loss);
                }
            }

            if (!assassination) return;
            float consequenceRoll;
            if (!ReignTestHarness.Current.Spymaster.TryTakeMissionConsequence(mission.MissionId, out consequenceRoll))
                consequenceRoll = NextSpymasterRoll("assassination_consequence");
            mission.ConsequenceRoll = consequenceRoll * 100f;
            if (consequenceRoll < 0.20f)
            {
                if (spymaster?.IsAlive == true && spymaster.CanDie(KillCharacterAction.KillCharacterActionDetail.Murdered))
                {
                    if (ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences)
                        ReignTestHarness.Current.Spymaster.RecordNativeIntent("spymaster_killed", new JObject { ["spymasterHeroId"] = spymaster.StringId, ["missionId"] = mission.MissionId });
                    else KillCharacterAction.ApplyByMurder(spymaster, target, true);
                }
                mission.ResultSummary += " The Spymaster was killed by the target's household.";
                ExposeSpymasterMission(mission, target, true);
            }
            else if (spymaster?.CanBecomePrisoner() == true)
            {
                PartyBase holder = ResolveSpymasterCaptivityHolder(mission, target);
                bool suppress = ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences;
                if (ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences)
                    ReignTestHarness.Current.Spymaster.RecordNativeIntent("spymaster_captured", new JObject { ["spymasterHeroId"] = spymaster.StringId, ["holderAvailable"] = holder != null, ["missionId"] = mission.MissionId });
                else if (holder != null) TakePrisonerAction.Apply(holder, spymaster);
                bool captured = holder != null && (suppress || spymaster.IsPrisoner);
                mission.AttributionPending = captured;
                mission.PlayerIdentified = false;
                mission.State = ReignSpymasterMissionState.Failed;
                mission.ResultSummary += captured
                    ? " The Spymaster was captured before revealing the sponsor. A successful personal breakout can recover them without exposing the ruler; ransom or a failed rescue will expose everything."
                    : " The Spymaster evaded capture without revealing the sponsor.";
            }
        }

        private static PartyBase ResolveSpymasterCaptivityHolder(ReignSpymasterMission mission, Hero target)
        {
            PartyBase holder = target?.PartyBelongedTo?.Party ?? target?.CurrentSettlement?.Party;
            if (holder != null) return holder;

            if (string.Equals(mission?.TargetType, "settlement", StringComparison.OrdinalIgnoreCase))
            {
                holder = FindSettlement(mission.TargetStringId)?.Party;
                if (holder != null) return holder;
            }

            Settlement home = target?.HomeSettlement;
            if (home?.IsVillage == true) home = home.Village?.Bound;
            holder = home?.Party;
            if (holder != null) return holder;

            holder = target?.Clan?.Fiefs.FirstOrDefault(x => x?.Settlement?.Party != null)?.Settlement?.Party;
            if (holder != null) return holder;

            Hero ruler = target?.Clan?.Kingdom?.Leader;
            return ruler?.PartyBelongedTo?.Party ?? ruler?.CurrentSettlement?.Party;
        }

        private void ExposeSpymasterMission(ReignSpymasterMission mission, Hero target, bool almostCertainWar)
        {
            if (mission == null) return;
            mission.AttributionPending = false;
            mission.TargetNoticed = true;
            mission.PlayerIdentified = true;
            mission.State = ReignSpymasterMissionState.Exposed;
            int loss = ReignSpymasterCore.RelationLoss(mission.ClanTier, mission.Harmful, mission.TargetIsRuler);
            bool suppress = ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences;
            if (suppress)
                ReignTestHarness.Current.Spymaster.RecordNativeIntent("exposure", new JObject { ["targetHeroId"] = target?.StringId ?? string.Empty, ["relationLoss"] = loss, ["missionId"] = mission.MissionId });
            else
            {
                if (target != null && target != Hero.MainHero)
                    ChangeRelationAction.ApplyRelationChangeBetweenHeroes(target, Hero.MainHero, -loss, true);
                _ = ReignSpymasterServerClient.ApplyExposurePressureAsync(mission, loss);
            }
            Kingdom foreign = target?.Clan?.Kingdom;
            Kingdom player = Clan.PlayerClan?.Kingdom;
            if (almostCertainWar && foreign != null && player != null && foreign != player
                && !FactionManager.IsAtWarAgainstFaction(foreign, player))
            {
                float warRoll = NextSpymasterRoll("exposure_war");
                if (warRoll < 0.90f)
                {
                    if (suppress)
                        ReignTestHarness.Current.Spymaster.RecordNativeIntent("declare_war", new JObject { ["foreignKingdomId"] = foreign.StringId, ["playerKingdomId"] = player.StringId, ["missionId"] = mission.MissionId });
                    else DeclareWarAction.ApplyByKingdomDecision(foreign, player);
                    mission.ResultSummary += " The exposure caused war.";
                }
            }
        }

        public ReignSpymasterMission PendingCapturedSpymasterMission => EnsureSpymasterState().Missions
            .Where(x => x.AttributionPending && x.SpymasterHeroStringId == ActiveSpymasterAssignment?.HeroStringId)
            .OrderByDescending(x => x.ResolvedDay).FirstOrDefault();

        public bool CanAttemptSpymasterBreakout => ActiveSpymaster?.IsPrisoner == true
            && ActiveSpymaster.PartyBelongedToAsPrisoner != null && PendingCapturedSpymasterMission != null
            && Hero.MainHero?.IsPrisoner != true;

        public float GetSpymasterBreakoutChance()
        {
            Hero spymaster = ActiveSpymaster;
            ReignSpymasterMission mission = PendingCapturedSpymasterMission;
            if (spymaster?.PartyBelongedToAsPrisoner == null || mission == null) return 0f;
            float security = spymaster.PartyBelongedToAsPrisoner.Settlement?.Town?.Security ?? 50f;
            int roguery = Hero.MainHero?.GetSkillValue(DefaultSkills.Roguery) ?? 0;
            return (float)ReignSpymasterCore.BreakoutChance(roguery, security, mission.ClanTier);
        }

        public string AttemptSpymasterBreakout()
        {
            if (!CanAttemptSpymasterBreakout) return "No captured Spymaster is currently eligible for a personal breakout.";
            Hero spymaster = ActiveSpymaster;
            ReignSpymasterMission mission = PendingCapturedSpymasterMission;
            PartyBase holder = spymaster.PartyBelongedToAsPrisoner;
            Hero target = string.Equals(mission.MissionType, "assassinate_governor", StringComparison.OrdinalIgnoreCase)
                ? FindSettlement(mission.TargetStringId)?.Town?.Governor : FindHero(mission.TargetStringId);
            mission.BreakoutChance = GetSpymasterBreakoutChance();
            float breakoutRoll;
            if (!ReignTestHarness.Current.Spymaster.TryTakeBreakoutOutcome(mission.MissionId, out breakoutRoll))
                breakoutRoll = NextSpymasterRoll("breakout");
            mission.BreakoutRoll = breakoutRoll * 100f;
            if (mission.BreakoutRoll < mission.BreakoutChance)
            {
                if (ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences)
                    ReignTestHarness.Current.Spymaster.RecordNativeIntent("breakout_success", new JObject { ["spymasterHeroId"] = spymaster.StringId, ["missionId"] = mission.MissionId });
                else EndCaptivityAction.ApplyByEscape(spymaster, Hero.MainHero, true);
                mission.AttributionPending = false;
                mission.ResultSummary += " The ruler personally broke the Spymaster out; both escaped and the sponsor remained concealed.";
                AppendMissionHistory(mission, "Breakout succeeded without exposure.", CurrentDayFloat());
                _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved");
                StateChanged?.Invoke();
                return string.Empty;
            }

            mission.ResultSummary += " The personal breakout failed. Both the ruler and Spymaster were captured, and the sponsor was conclusively exposed.";
            ExposeSpymasterMission(mission, target, true);
            AppendMissionHistory(mission, "Breakout failed; both the ruler and Spymaster were captured and the operation was exposed.", CurrentDayFloat());
            _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved");
            if (ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences)
                ReignTestHarness.Current.Spymaster.RecordNativeIntent("player_captured", new JObject { ["holderAvailable"] = holder != null, ["missionId"] = mission.MissionId });
            else if (holder != null) TakePrisonerAction.Apply(holder, Hero.MainHero);
            StateChanged?.Invoke();
            return "The breakout failed. Both the ruler and Spymaster are imprisoned, and the operation has been exposed.";
        }

        private void ApplyPositiveSocialRelation(ReignSpymasterMission mission)
        {
            if (!string.Equals(mission.MissionType, "fabricate_positive", StringComparison.OrdinalIgnoreCase)) return;
            Hero target = FindHero(mission.TargetStringId);
            if (target != null && target != Hero.MainHero)
            {
                if (ReignTestHarness.Current.Spymaster.Active && ReignTestHarness.Current.Spymaster.SuppressIrreversibleNativeConsequences)
                    ReignTestHarness.Current.Spymaster.RecordNativeIntent("positive_relation", new JObject { ["targetHeroId"] = target.StringId, ["gain"] = 2, ["missionId"] = mission.MissionId });
                else ChangeRelationAction.ApplyRelationChangeBetweenHeroes(target, Hero.MainHero, 2, true);
            }
        }

        private async System.Threading.Tasks.Task RegisterWitnessAssignmentAsync(ReignSpymasterMission mission)
        {
            if (!_witnessRequests.Add(mission)) return;
            var fence=ReignServerClient.RequestFence.Capture();
            bool Current()=>fence.IsCurrent() && ReferenceEquals(Instance,this);
            try
            {
                string action=ReignSpymasterCore.UsesOfficeReport(mission.MissionType,mission.SocialItemId) ? "dispatch" : "assign";
                JObject result=await ReignSpymasterServerClient.WitnessOperationAsync(action,mission,fence,Current).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(()=>
                {
                    if (!Current() || !EnsureSpymasterState().Missions.Contains(mission)) return;
                    if (result?.Value<bool?>("legacy")==true) mission.WitnessAssignmentState="legacy";
                    else if (WitnessReceiptMatches(result,mission))
                    {
                        mission.WitnessOfficeId=(string)result["officeId"];
                        mission.WitnessAssignmentState="confirmed";
                    }
                }).ConfigureAwait(false);
            }
            catch(Exception ex) { ReignLog.Warn("Spymaster assignment acknowledgement delayed. "+ex.Message); }
            finally { await ReignMainThread.InvokeAsync(()=>_witnessRequests.Remove(mission)).ConfigureAwait(false); }
        }

        private async System.Threading.Tasks.Task ConfirmWitnessMissionAsync(ReignSpymasterMission mission)
        {
            if (!_witnessRequests.Add(mission)) return;
            var fence=ReignServerClient.RequestFence.Capture();
            bool Current()=>fence.IsCurrent() && ReferenceEquals(Instance,this);
            _courtAgreementSpyEffects.Add(mission.MissionId);
            try
            {
                JObject result=await ReignSpymasterServerClient.WitnessOperationAsync("resolve",mission,fence,Current).ConfigureAwait(false);
                var followup=await ReignMainThread.InvokeAsync(()=>
                {
                    if (!Current() || !EnsureSpymasterState().Missions.Contains(mission) ||
                        mission.State!=ReignSpymasterMissionState.Succeeded) return (System.Threading.Tasks.Task)null;
                    if (result?.Value<bool?>("legacy")==true && mission.MissionType=="person_rumors")
                        return EnrichSocialReportAsync(mission,FindHero(mission.TargetStringId));
                    if (!WitnessReceiptMatches(result,mission) || string.IsNullOrEmpty((string)result["summary"]) ||
                        (mission.WitnessOfficeId.Length>0 && mission.WitnessOfficeId!=(string)result["officeId"]))
                        throw new InvalidOperationException((string)result?["error"] ?? "The investigation receipt did not match this order.");
                    mission.WitnessOfficeId=(string)result["officeId"];
                    mission.ReportJson=result.ToString(Formatting.None);
                    mission.ResultSummary=(string)result["summary"];
                    mission.AgreementEffectState="completed";
                    _courtAgreementSpyEffects.Remove(mission.MissionId);
                    ReignServices.Agreement?.RecheckPendingAgreements();
                    StateChanged?.Invoke();
                    return ReignSpymasterServerClient.RecordMissionMemoryAsync(mission,"resolved",Current);
                }).ConfigureAwait(false);
                if (followup!=null) await followup.ConfigureAwait(false);
            }
            catch(Exception ex)
            {
                ReignLog.Warn("Spymaster intelligence result pending. "+ex.Message);
                await ReignMainThread.InvokeAsync(()=>
                {
                    if (!Current() || !EnsureSpymasterState().Missions.Contains(mission) || mission.AgreementEffectState=="completed") return;
                    mission.AgreementEffectState="uncertain";
                    mission.ResultSummary="The office has not confirmed this report. It will check the same order again.";
                    _courtAgreementSpyEffects.Remove(mission.MissionId);
                    ReignServices.Agreement?.RecheckPendingAgreements();StateChanged?.Invoke();
                }).ConfigureAwait(false);
            }
            finally { await ReignMainThread.InvokeAsync(()=>_witnessRequests.Remove(mission)).ConfigureAwait(false); }
        }

        private async System.Threading.Tasks.Task EnrichSocialReportAsync(ReignSpymasterMission mission, Hero person)
        {
            Action fence = CourtActionContextFence();
            mission.AgreementEffectState = "pending"; _courtAgreementSpyEffects.Add(mission.MissionId);
            try
            {
                var request=ReignServerClient.RequestFence.Capture();
                JObject status = await ReignSpymasterServerClient.GetSocialStatusAsync(mission.TargetStringId,request.IsCurrent).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() =>
                {
                    fence();
                    if (!EnsureSpymasterState().Missions.Contains(mission)) return;
                    if (mission.State != ReignSpymasterMissionState.Succeeded) return;
                    if (status == null || status["error"] != null) throw new InvalidOperationException("The intelligence report was not returned.");
                    JArray rumors = status?["rumors"] as JArray ?? new JArray();
                    JArray reputations = status?["reputations"] as JArray ?? new JArray();
                    string details = "Rumors: " + (rumors.Count == 0 ? "none confirmed" : string.Join("; ", rumors.Select(x => (string)x["description"] ?? (string)x["tag_id"])))
                        + ". Reputations: " + (reputations.Count == 0 ? "none recorded" : string.Join("; ", reputations.Select(x => (string)x["description"] ?? (string)x["tag_id"]))) + ".";
                    mission.ResultSummary = details;
                    mission.ReportJson = status.ToString(Formatting.None);
                    mission.AgreementEffectState = "completed"; _courtAgreementSpyEffects.Remove(mission.MissionId);
                    ReignServices.Agreement?.RecheckPendingAgreements();
                    _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved");
                    StateChanged?.Invoke();
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Spymaster social report could not be enriched: " + ex.Message);
                await ReignMainThread.InvokeAsync(() =>
                {
                    try { fence(); } catch { return; }
                    mission.AgreementEffectState = "uncertain"; _courtAgreementSpyEffects.Remove(mission.MissionId);
                    ReignServices.Agreement?.RecheckPendingAgreements();
                }).ConfigureAwait(false);
            }
        }

        internal static string BuildSettlementReport(ReignSettlementSupplySnapshot x)
        {
            string goods = x.Items == null || x.Items.Count == 0 ? "No market stock recorded"
                : string.Join(", ", x.Items.OrderByDescending(i => i.Count).Select(i => i.Name + " " + i.Count + " @ " + i.LocalPrice));
            goods += ". Ownership: " + x.OwnerClanName + " (" + x.OwnerKingdomName + "); governor " + x.GovernorName
                + "; loyalty change " + x.LoyaltyChange.ToString("+0.0;-0.0;0") + "/day; security change "
                + x.SecurityChange.ToString("+0.0;-0.0;0") + "/day; estimated garrison wages " + x.GarrisonWages.ToString("N0")
                + "; net income after estimated garrison wages " + x.DailyNetIncome.ToString("N0");
            return x.Name + " — prosperity " + x.Prosperity.ToString("0") + ", food " + x.FoodStocks.ToString("0")
                + "/" + x.FoodCapacity + " (" + x.FoodChange.ToString("+0.0;-0.0;0") + "/day), loyalty " + x.Loyalty.ToString("0")
                + ", security " + x.Security.ToString("0") + ", militia " + x.Militia.ToString("0")
                + " (" + x.MilitiaChange.ToString("+0.0;-0.0;0") + "/day), garrison " + x.GarrisonCount
                + " (" + x.GarrisonWounded + " wounded), villages " + x.VillageCount + " (" + x.RaidedVillageCount + " raided), market gold "
                + x.MarketGold.ToString("N0") + ", daily tax " + x.DailyTaxIncome.ToString("N0") + ", construction: " + (x.CurrentConstruction ?? "none")
                + " at " + x.CurrentConstructionProgress.ToString("0.0") + " construction points" + (x.IsBesieged ? ", UNDER SIEGE" : string.Empty)
                + ". Market: " + goods + ".";
        }

        internal static string BuildPersonReport(Hero hero, string type)
        {
            if (hero == null) return "The subject could not be located.";
            if (type == "person_skills")
            {
                var rows = new[]
                {
                    Tuple.Create("One Handed", hero.GetSkillValue(DefaultSkills.OneHanded)),
                    Tuple.Create("Two Handed", hero.GetSkillValue(DefaultSkills.TwoHanded)),
                    Tuple.Create("Polearm", hero.GetSkillValue(DefaultSkills.Polearm)),
                    Tuple.Create("Bow", hero.GetSkillValue(DefaultSkills.Bow)),
                    Tuple.Create("Crossbow", hero.GetSkillValue(DefaultSkills.Crossbow)),
                    Tuple.Create("Throwing", hero.GetSkillValue(DefaultSkills.Throwing)),
                    Tuple.Create("Riding", hero.GetSkillValue(DefaultSkills.Riding)),
                    Tuple.Create("Athletics", hero.GetSkillValue(DefaultSkills.Athletics)),
                    Tuple.Create("Smithing", hero.GetSkillValue(DefaultSkills.Crafting)),
                    Tuple.Create("Roguery", hero.GetSkillValue(DefaultSkills.Roguery)),
                    Tuple.Create("Charm", hero.GetSkillValue(DefaultSkills.Charm)),
                    Tuple.Create("Leadership", hero.GetSkillValue(DefaultSkills.Leadership)),
                    Tuple.Create("Steward", hero.GetSkillValue(DefaultSkills.Steward)),
                    Tuple.Create("Tactics", hero.GetSkillValue(DefaultSkills.Tactics)),
                    Tuple.Create("Trade", hero.GetSkillValue(DefaultSkills.Trade)),
                    Tuple.Create("Scouting", hero.GetSkillValue(DefaultSkills.Scouting)),
                    Tuple.Create("Medicine", hero.GetSkillValue(DefaultSkills.Medicine)),
                    Tuple.Create("Engineering", hero.GetSkillValue(DefaultSkills.Engineering))
                };
                return hero.Name + " — " + string.Join(", ", rows.OrderByDescending(x => x.Item2).Select(x => x.Item1 + " " + x.Item2)) + ".";
            }
            if (type == "person_relationships")
            {
                float adultAge = TaleWorlds.CampaignSystem.Campaign.Current.Models.AgeModel.HeroComesOfAge;
                List<string> strongest = Hero.AllAliveHeroes.Where(x => x != hero && x.Age >= adultAge)
                    .Select(x => new { Hero = x, Value = hero.GetRelation(x) })
                    .Where(x => Math.Abs(x.Value) >= 10).OrderByDescending(x => Math.Abs(x.Value)).Take(8)
                    .Select(x => x.Hero.Name + " " + x.Value.ToString("+0;-0;0")).ToList();
                return hero.Name + " — relation with the ruler " + hero.GetRelation(Hero.MainHero).ToString("+0;-0;0")
                    + ". Strongest known ties: " + (strongest.Count == 0 ? "none" : string.Join(", ", strongest)) + ".";
            }
            return "The network is checking current rumors and established reputations concerning " + hero.Name + ".";
        }

        public float GetSpymasterFoodFactor(Town town) => GetSettlementEffect(town, "food");
        public float GetSpymasterConstructionFactor(Town town) => GetSettlementEffect(town, "construction");
        public float GetSpymasterSecurityDelta(Town town) => GetSettlementEffect(town, "security");
        public float GetSpymasterLoyaltyDelta(Town town) => GetSettlementEffect(town, "loyalty");

#if !REIGN_EXCLUDE_VERIFICATION
        internal bool CanArmForeignAgentDelivery(string agentId, string assignmentId, string settlementId, string timelineId)
        {
            if (_spymasterAgentTickInFlight || _spymasterState?.ForeignAgents == null) return false;
            var rows = _spymasterState.ForeignAgents.Where(row => row != null && row.AgentHeroStringId == agentId).ToArray();
            if (rows.Length != 1) return false;
            var agent = rows[0];
            return agent.Activated && !agent.Exposed && !agent.ExposurePending
                && agent.AssignmentId == assignmentId && agent.AssignmentTimelineId == timelineId
                && agent.SettlementStringId == settlementId;
        }

        internal JObject ObserveForeignAgentDisruption(Town town, string agentId, string assignmentId,
            string actionId, string effectType)
        {
            var state = _spymasterState;
            if (state?.ForeignAgents == null || state.ForeignAgentActions == null
                || state.AppliedForeignAgentActionIds == null || state.Effects == null)
                throw new InvalidOperationException("The native Spymaster state is unavailable for observation.");
            string settlementId = town.Settlement.StringId;
            float day = CurrentDayFloat();
            bool SameAction(string value) => string.Equals(value, actionId, StringComparison.OrdinalIgnoreCase);
            var actions = state.ForeignAgentActions.Where(row => row != null && SameAction(row.ActionId)).ToArray();
            var effects = state.Effects.Where(row => row != null && SameAction(row.ForeignAgentActionId)).ToArray();
            var agents = state.ForeignAgents.Where(row => row != null && row.AgentHeroStringId == agentId).ToArray();
            var agent = agents.Length == 1 ? agents[0] : null;
            return new JObject
            {
                ["schema"] = "reign-foreign-agent-disruption-observation-v1",
                ["worldDay"] = day, ["actionId"] = actionId, ["agentHeroId"] = agentId,
                ["expectedAssignmentId"] = assignmentId, ["settlementId"] = settlementId, ["effectType"] = effectType,
                ["agentCount"] = agents.Length, ["currentAssignmentId"] = agent?.AssignmentId ?? "",
                ["assignmentMatches"] = agent != null && agent.AssignmentId == assignmentId
                    && agent.SettlementStringId == settlementId,
                ["assignmentTimelineId"] = agent?.AssignmentTimelineId ?? "",
                ["agentExposed"] = agent?.Exposed, ["agentActivated"] = agent?.Activated, ["nextActionDay"] = agent?.NextActionDay,
                ["actionCount"] = actions.Length, ["matchingActionCount"] = actions.Count(row => row.ActionId == actionId
                    && row.AgentHeroStringId == agentId && row.SettlementStringId == settlementId && row.EffectType == effectType),
                ["action"] = actions.Length == 1 ? new JObject
                {
                    ["issuedDay"] = actions[0].WorldDay, ["durationDays"] = actions[0].DurationDays, ["magnitude"] = actions[0].Magnitude
                } : null,
                ["effectCount"] = effects.Length, ["matchingEffectCount"] = effects.Count(row => row.ForeignAgentActionId == actionId
                    && row.AgentHeroStringId == agentId && row.SettlementStringId == settlementId && row.EffectType == effectType),
                ["effect"] = effects.Length == 1 ? new JObject
                {
                    ["effectId"] = effects[0].EffectId, ["startDay"] = effects[0].StartDay,
                    ["endDay"] = effects[0].EndDay, ["magnitude"] = effects[0].Magnitude
                } : null,
                ["appliedMarkerCount"] = state.AppliedForeignAgentActionIds.Count(SameAction),
                ["exactAppliedMarkerCount"] = state.AppliedForeignAgentActionIds.Count(id => id == actionId),
                ["activeOtherEffectCount"] = state.Effects.Count(row => row != null && !SameAction(row.ForeignAgentActionId)
                    && row.EndDay > day && string.Equals(row.SettlementStringId, settlementId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(row.EffectType, effectType, StringComparison.OrdinalIgnoreCase)),
                ["currentNativeModifier"] = GetSettlementEffect(town, effectType),
                ["actualFoodStocks"] = town.FoodStocks, ["actualSecurity"] = town.Security, ["actualLoyalty"] = town.Loyalty
            };
        }
#endif

        private float GetSettlementEffect(Town town, string type)
        {
            var settlement = town?.Settlement;
            var effects = _spymasterState?.Effects;
            if (settlement == null || effects == null) return 0f;

            // State normalization only removes null effects, preserving their order and duplicates.
            float day = CurrentDayFloat();
            string settlementId = settlement.StringId;
            double accumulated = 0d;
            foreach (ReignSpymasterSettlementEffect effect in effects)
            {
                if (effect != null && effect.EndDay > day
                    && string.Equals(effect.SettlementStringId, settlementId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(effect.EffectType, type, StringComparison.OrdinalIgnoreCase))
                {
                    accumulated += effect.Magnitude;
                }
            }

            float total = (float)accumulated;
            return string.Equals(type, "food", StringComparison.OrdinalIgnoreCase)
                || string.Equals(type, "construction", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(-0.90f, Math.Min(0f, total))
                : Math.Max(-10f, Math.Min(10f, total));
        }

        private int ExposeForeignAgentNetwork(float day)
        {
            string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            List<ReignForeignAgentRecord> candidates = EnsureSpymasterState().ForeignAgents
                .Where(x => x.Activated && !x.Exposed
                    && (string.IsNullOrEmpty(x.AssignmentTimelineId) || x.AssignmentTimelineId == timeline))
                .OrderBy(x => x.RecruitedDay)
                .Take(1 + Math.Max(0, ActiveSpymaster?.GetSkillValue(DefaultSkills.Roguery) ?? 0) / 100).ToList();
            foreach (ReignForeignAgentRecord agent in candidates)
            {
                // Preserve the exposed network as durable campaign history while
                // taking it out of the active pool. This makes identification
                // observable across save/load instead of deleting its evidence.
                agent.Activated = false;
                agent.Exposed = true;
                agent.ExposedDay = day;
                agent.ExposurePending = true;
                foreach (ReignForeignAgentActionRecord action in EnsureSpymasterState().ForeignAgentActions
                    .Where(x => string.Equals(x.AgentHeroStringId, agent.AgentHeroStringId, StringComparison.OrdinalIgnoreCase)))
                {
                    action.Detected = true;
                    action.SponsorAttributed = true;
                    action.Summary = "Counterintelligence exposed the agent and attributed the network to " + agent.SponsorKingdomStringId + ".";
                }
                _ = ConfirmForeignAgentExposureAsync(agent);
            }
            return candidates.Count;
        }

        private void OnSpymasterPrisonerReleased(Hero hero, PartyBase party, IFaction capturerFaction,
            EndCaptivityDetail detail, bool showNotification)
        {
            if (detail == EndCaptivityDetail.Ransom) NotifyRansomedSpymaster(hero);
        }

        private void NotifyRansomedSpymaster(Hero hero)
        {
            if (hero == null) return;
            ReignSpymasterMission capturedMission = EnsureSpymasterState().Missions
                .Where(x => x.AttributionPending && string.Equals(x.SpymasterHeroStringId, hero.StringId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.ResolvedDay).FirstOrDefault();
            if (capturedMission != null)
            {
                Hero target = string.Equals(capturedMission.MissionType, "assassinate_governor", StringComparison.OrdinalIgnoreCase)
                    ? FindSettlement(capturedMission.TargetStringId)?.Town?.Governor : FindHero(capturedMission.TargetStringId);
                capturedMission.ResultSummary += " The ransom payment was traced to the ruler, exposing the entire operation.";
                AppendMissionHistory(capturedMission, "Ransom exposed the ruler and the complete operation.", CurrentDayFloat());
                ExposeSpymasterMission(capturedMission, target, true);
                _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(capturedMission, "resolved");
                StateChanged?.Invoke();
            }
        }

        internal const string ForeignAgentAssignmentSchema = "reign-spymaster-foreign-agent-v1";
        internal const string ForeignAgentDisruptionReplaySchema = "reign-spymaster-disruption-replay-v1";

        private bool StillOwnsForeignAgentRequest(ReignServerClient.RequestFence fence)
            => fence.IsCurrentActionPoll() && ReferenceEquals(Instance, this);

        private async System.Threading.Tasks.Task ConfirmForeignAgentExposureAsync(ReignForeignAgentRecord agent)
        {
            string campaign = ReignCampaignIdentity.CurrentCampaignId();
            string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            string assignment = agent.AssignmentId;
            if (!agent.Exposed || !agent.ExposurePending || string.IsNullOrEmpty(assignment)
                || agent.AssignmentTimelineId != timeline || !_foreignAgentExposuresInFlight.Add(agent))
                return;

            var fence = ReignServerClient.RequestFence.Capture();
            bool OwnsRequest() => StillOwnsForeignAgentRequest(fence) && agent.AssignmentId == assignment
                && agent.Exposed && agent.ExposurePending && _spymasterState.ForeignAgents.Contains(agent);
            try
            {
                JObject response = await ReignSpymasterServerClient.ExposeForeignAgentAsync(
                    agent.AgentHeroStringId, assignment, agent.ExposedDay, fence.SharedActivityGeneration, OwnsRequest).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (OwnsRequest() && IsBoundForeignAgentExposureReceipt(response, campaign, timeline,
                            fence.SharedActivityGeneration, agent.AgentHeroStringId, assignment))
                        agent.ExposurePending = false;
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReignLog.Warn("Foreign agent exposure confirmation unavailable: " + ex.Message); }
            finally
            {
                await ReignMainThread.InvokeAsync(() => { _foreignAgentExposuresInFlight.Remove(agent); }).ConfigureAwait(false);
            }
        }

        private static bool IsBoundForeignAgentResponse(JObject response, string campaign, string timeline, string generation)
            => response?.Value<bool?>("ok") == true && (string)response["schema"] == ForeignAgentAssignmentSchema
                && (string)response["campaignId"] == campaign && (string)response["timelineId"] == timeline
                && (string)response["restoreGeneration"] == generation;

        private static bool IsBoundForeignAgentExposureReceipt(JObject response, string campaign, string timeline,
            string generation, string agentId, string assignment)
            => IsBoundForeignAgentResponse(response, campaign, timeline, generation)
                && (string)response["agentHeroId"] == agentId && (string)response["assignmentId"] == assignment
                && (string)response["status"] == "exposed" && response["exposureRevision"]?.Type == JTokenType.Integer
                && (int)response["exposureRevision"] == 1;

        private async System.Threading.Tasks.Task TickForeignAgentsAsync(float day)
        {
            _spymasterAgentTickInFlight = true;
            var fence = ReignServerClient.RequestFence.Capture();
            string campaign = ReignCampaignIdentity.CurrentCampaignId();
            string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            bool OwnsRequest() => StillOwnsForeignAgentRequest(fence);
            try
            {
                JObject response = await ReignSpymasterServerClient.TickForeignAgentsAsync(
                    BuildForeignAgentSnapshot(day), fence.SharedActivityGeneration, OwnsRequest).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (!OwnsRequest()) return;
                    bool typed = IsBoundForeignAgentResponse(response, campaign, timeline, fence.SharedActivityGeneration);
                    if (typed || (response?.Value<bool?>("ok") == true && response["schema"] == null))
                    {
                        float observationDay = (string)response["disruptionReplay"] == ForeignAgentDisruptionReplaySchema
                            ? CurrentDayFloat() : day;
                        if (typed) ReignTestHarness.Current.Spymaster.ExerciseForeignAgentDelivery(response, day);
                        ApplyForeignAgentResponse(response, observationDay);
                        ReignTestHarness.Current.Spymaster.RecordForeignAgentActionReceipt(response["controlledAgentAction"] as JObject);
                    }
                    foreach (ReignForeignAgentRecord agent in _spymasterState.ForeignAgents)
                        if (agent.ExposurePending)
                            _ = ConfirmForeignAgentExposureAsync(agent);
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReignLog.Warn("Foreign agent tick failed: " + ex.Message); }
            finally
            {
                await ReignMainThread.InvokeAsync(() => { _spymasterAgentTickInFlight = false; }).ConfigureAwait(false);
            }
        }

        private static bool IsSpymasterMitigation(ReignSpymasterMission mission)
            => mission.MissionType?.StartsWith("mitigate_", StringComparison.Ordinal) == true;

        private const string MitigationReceiptSchema = "reign-spymaster-mitigation-v1";

        private static bool IsConfirmedMitigationRejection(JObject result)
            => (string)result?["schema"] == MitigationReceiptSchema
                && (string)result["error"] is string error
                && (error == "invalid_mitigation_terms" || error == "mitigation_terms_conflict"
                    || error == "mitigation_inactive_timeline" || error == "mitigation_generation_changed");

        private async System.Threading.Tasks.Task ConfirmSpymasterMitigationAsync(
            ReignSpymasterMission mission, bool readReceipt)
        {
            if (!_mitigationRequestsInFlight.Add(mission)) return;
            var fence = ReignServerClient.RequestFence.Capture();
            bool StillOwnsRequest() => fence.IsCurrent() && ReferenceEquals(Instance, this);
            string campaign = ReignCampaignIdentity.CurrentCampaignId();
            string timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            JObject result = null;
            try
            {
                try
                {
                    result = await (readReceipt ? ReignSpymasterServerClient.GetMitigationReceiptAsync(mission, StillOwnsRequest)
                        : ReignSpymasterServerClient.ApplyMitigationAsync(mission, fence.SharedActivityGeneration, StillOwnsRequest)).ConfigureAwait(false);
                }
                catch (Exception ex) { ReignLog.Warn("Spymaster mitigation confirmation unavailable. " + ex.Message); }

                if (!readReceipt && ReadMitigationDisposition(result, mission, campaign, timeline) == null
                    && !IsConfirmedMitigationRejection(result))
                {
                    try
                    {
                        var lookup = await ReignMainThread.InvokeAsync(() =>
                        {
                            return StillOwnsRequest()
                                ? ReignSpymasterServerClient.GetMitigationReceiptAsync(mission, StillOwnsRequest)
                                : System.Threading.Tasks.Task.FromResult<JObject>(null);
                        }).ConfigureAwait(false);
                        result = await lookup.ConfigureAwait(false);
                    }
                    catch (Exception ex) { ReignLog.Warn("Spymaster mitigation receipt lookup unavailable. " + ex.Message); }
                }

                var memoryWrite = await ReignMainThread.InvokeAsync(() =>
                {
                    if (!StillOwnsRequest() || !EnsureSpymasterState().Missions.Contains(mission)) return null;
                    if (RecordMitigationResult(mission, campaign, timeline, result, readReceipt))
                        return ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved", StillOwnsRequest);
                    return null;
                }).ConfigureAwait(false);
                if (memoryWrite != null) await memoryWrite.ConfigureAwait(false);
            }
            catch (Exception ex) { ReignLog.Warn("Spymaster mitigation result recording failed. " + ex.Message); }
            finally
            {
                await ReignMainThread.InvokeAsync(() => { _mitigationRequestsInFlight.Remove(mission); }).ConfigureAwait(false);
            }
        }

        private static string ReadMitigationDisposition(JObject result, ReignSpymasterMission mission,
            string campaign, string timeline)
        {
            string disposition = (string)result?["disposition"];
            bool bound = result?["ok"]?.Type == JTokenType.Boolean && (bool)result["ok"]
                && (string)result["schema"] == MitigationReceiptSchema
                && (string)result["campaignId"] == campaign && (string)result["timelineId"] == timeline
                && (string)result["missionId"] == mission.MissionId && (string)result["missionType"] == mission.MissionType
                && (string)result["subjectId"] == mission.TargetStringId && (string)result["tagId"] == mission.SocialItemId
                && (float?)result["resolvedDay"] == mission.ResolvedDay
                && !string.IsNullOrWhiteSpace((string)result["scopeHash"]);
            int matched = result?["matchedCount"]?.Type == JTokenType.Integer ? (int)result["matchedCount"] : -1;
            int changed = result?["changedCount"]?.Type == JTokenType.Integer ? (int)result["changedCount"] : -1;
            if (bound && disposition == "applied" && changed > 0 && changed <= matched
                && !string.IsNullOrWhiteSpace((string)result["outcome"]))
                return disposition;
            if (bound && changed == 0 && ((disposition == "no_match" && matched == 0)
                || (disposition == "no_change" && matched > 0)))
                return disposition;
            return null;
        }

        private bool RecordMitigationResult(ReignSpymasterMission mission, string campaign,
            string timeline, JObject result, bool readReceipt)
        {
            string disposition = ReadMitigationDisposition(result, mission, campaign, timeline);
            if (disposition == "applied")
            {
                mission.AgreementEffectState = "completed";
                mission.ResultSummary = "The social record confirms the operation. Result: " + ((string)result["outcome"]).Replace('_', ' ') + ".";
            }
            else if (disposition != null)
            {
                mission.AgreementEffectState = "no_effect";
                mission.ResultSummary = disposition == "no_match"
                    ? "The field operation succeeded. No eligible social record remained at resolution."
                    : "The field operation succeeded. The eligible social record already had no further effect to mitigate.";
            }
            else if (IsConfirmedMitigationRejection(result))
            {
                mission.AgreementEffectState = "recovery_required";
                mission.ResultSummary = "The field operation succeeded. The server rejected its social record or receipt terms.";
            }
            else
            {
                if (readReceipt && mission.AgreementEffectState == "uncertain") return false;
                mission.AgreementEffectState = "uncertain";
                mission.ResultSummary = "The field operation succeeded. Its effect on the social record is unknown.";
            }

            mission.ReportJson = result?.ToString(Formatting.None) ?? "{}";
            AppendMissionHistory(mission, mission.ResultSummary, mission.ResolvedDay);
            ReignServices.Agreement?.RecheckPendingAgreements();
            StateChanged?.Invoke();
            return true;
        }

        private async System.Threading.Tasks.Task ApplySocialOperationAndRecordAsync(ReignSpymasterMission mission)
        {
            Action fence = CourtActionContextFence();
            mission.AgreementEffectState = "pending"; _courtAgreementSpyEffects.Add(mission.MissionId);
            try
            {
                JObject result = await ReignSpymasterServerClient.ApplySocialOperationAsync(mission).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() =>
                {
                    fence();
                    if (!EnsureSpymasterState().Missions.Contains(mission)) return;
                    string outcome = (string)result?["outcome"];
                    if (string.IsNullOrWhiteSpace(outcome) || result?["error"] != null) throw new InvalidOperationException("The social operation has no confirmed outcome.");
                    if (!string.IsNullOrWhiteSpace(outcome))
                        mission.ResultSummary = "The social operation succeeded: " + outcome.Replace('_', ' ') + ".";
                    mission.ReportJson = result?.ToString(Formatting.None) ?? "{}";
                    mission.AgreementEffectState = "completed"; _courtAgreementSpyEffects.Remove(mission.MissionId);
                    ReignServices.Agreement?.RecheckPendingAgreements();
                    _ = ReignSpymasterServerClient.RecordMissionMemoryAsync(mission, "resolved");
                    StateChanged?.Invoke();
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await ReignMainThread.InvokeAsync(() =>
                {
                    try { fence(); } catch { return; }
                    mission.AgreementEffectState = "uncertain"; _courtAgreementSpyEffects.Remove(mission.MissionId);
                    mission.ResultSummary = "The field operation succeeded, but its social record could not be synchronized: " + ex.Message;
                    ReignServices.Agreement?.RecheckPendingAgreements();
                    StateChanged?.Invoke();
                }).ConfigureAwait(false);
            }
        }

        internal JObject BuildForeignAgentSnapshot(float day)
        {
            Kingdom player = Clan.PlayerClan?.Kingdom;
            Hero ruler = player?.Leader;
            JArray candidates = new JArray();
            float adultAge = TaleWorlds.CampaignSystem.Campaign.Current.Models.AgeModel.HeroComesOfAge;
            foreach (Hero hero in Hero.AllAliveHeroes.Where(x => IsEligibleForeignAgentCandidate(x, player, ruler, adultAge)))
            {
                Settlement home = hero.IsNotable ? ResolveNotableFortification(hero) : ResolveNobleFortification(hero, player);
                if (home == null || !home.IsFortification) continue;
                candidates.Add(new JObject
                {
                    ["heroId"] = hero.StringId,
                    ["name"] = hero.Name?.ToString() ?? hero.StringId,
                    ["isNotable"] = hero.IsNotable,
                    ["settlementId"] = home?.StringId ?? string.Empty,
                    ["nativeLoyaltyFallback"] = ruler == null ? 50 : hero.GetRelation(ruler)
                });
            }
            JArray enemies = new JArray(Kingdom.All.Where(x => x != null && x != player && !x.IsEliminated
                    && player != null && FactionManager.IsAtWarAgainstFaction(x, player))
                .Select(x => new JObject { ["kingdomId"] = x.StringId, ["rulerId"] = x.Leader?.StringId ?? string.Empty,
                    ["isAtWar"] = true }));
            JObject snapshot = new JObject { ["worldDay"] = day, ["playerKingdomId"] = player?.StringId ?? string.Empty,
                ["playerRulerId"] = ruler?.StringId ?? string.Empty, ["candidates"] = candidates, ["enemyKingdoms"] = enemies,
                ["disruptionReplay"] = ForeignAgentDisruptionReplaySchema };
            JObject controlledAction = ReignTestHarness.Current.Spymaster.PendingForeignAgentActionControl();
            if (controlledAction != null) snapshot["controlledAgentAction"] = controlledAction;
            return snapshot;
        }

        internal bool IsEligibleForeignAgentCandidate(Hero hero, Kingdom player, Hero ruler, float adultAge)
        {
            if (hero == null || hero.Age < adultAge || player == null)
                return false;
            if (hero == Hero.MainHero || hero == ruler || hero == ActiveSpymaster)
                return false;
            return hero.IsLord && hero.Clan?.Kingdom == player
                || hero.IsNotable && hero.HomeSettlement?.MapFaction == player;
        }

        internal void ApplyForeignAgentResponse(JObject response, float day)
        {
            if (response == null || response.Value<bool?>("ok") != true) return;
            ReignSpymasterState state = EnsureSpymasterState();
            bool typed = (string)response["schema"] == ForeignAgentAssignmentSchema;
            bool timedDisruption = typed && (string)response["disruptionReplay"] == ForeignAgentDisruptionReplaySchema;
            string timeline = typed ? (string)response["timelineId"] : string.Empty;
            foreach (var row in (response["agents"] as JArray ?? new JArray()).OfType<JObject>())
                ApplyForeignAgentAssignment(state, row, timeline, typed, exposed: false, day);
            if (typed)
                foreach (var row in (response["exposedAgents"] as JArray ?? new JArray()).OfType<JObject>())
                    ApplyForeignAgentAssignment(state, row, timeline, typed, exposed: true, day);
            foreach (var row in (response["actions"] as JArray ?? new JArray()).OfType<JObject>())
            {
                string agentId = (string)row["agentHeroStringId"] ?? string.Empty;
                ReignForeignAgentRecord agent = state.ForeignAgents.FirstOrDefault(x =>
                    string.Equals(x.AgentHeroStringId, agentId, StringComparison.OrdinalIgnoreCase));
                if (agent?.Exposed == true || (typed && (agent == null || !agent.Activated
                    || agent.AssignmentTimelineId != timeline || !string.Equals(agent.AgentHeroStringId, agentId, StringComparison.Ordinal)
                    || !HasForeignAgentRevision(row, agent.AssignmentId, 0))))
                    continue;
                string actionId = (string)row["actionId"] ?? string.Empty;
                if (string.IsNullOrWhiteSpace(actionId))
                {
                    if (timedDisruption) continue;
                    actionId = "legacy_agent_action_" + ((string)row["agentHeroStringId"] ?? string.Empty) + "_" + day.ToString("0.000") + "_" + ((string)row["effectType"] ?? "security");
                }
                if (state.AppliedForeignAgentActionIds.Contains(actionId, StringComparer.OrdinalIgnoreCase)
                    || state.Effects.Any(effect => string.Equals(effect.ForeignAgentActionId, actionId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                float duration = (float?)row["durationDays"] ?? 10f;
                float startDay = day, endDay = day + duration;
                if (timedDisruption && !TryReadForeignAgentDisruptionWindow(row, day, out startDay, out endDay))
                    continue;
                float magnitude = (float?)row["magnitude"] ?? -1f;
                var effect = new ReignSpymasterSettlementEffect
                {
                    SettlementStringId = (string)row["settlementStringId"] ?? string.Empty,
                    EffectType = (string)row["effectType"] ?? "security",
                    SourceKingdomStringId = (string)row["sponsorKingdomStringId"] ?? string.Empty,
                    AgentHeroStringId = agentId,
                    StartDay = startDay,
                    EndDay = endDay,
                    ForeignAgentActionId = actionId,
                    Magnitude = magnitude
                };
                var record = new ReignForeignAgentActionRecord
                {
                    ActionId = actionId,
                    AgentHeroStringId = (string)row["agentHeroStringId"] ?? string.Empty,
                    SponsorKingdomStringId = (string)row["sponsorKingdomStringId"] ?? string.Empty,
                    SettlementStringId = (string)row["settlementStringId"] ?? string.Empty,
                    EffectType = (string)row["effectType"] ?? "security",
                    WorldDay = startDay,
                    DurationDays = timedDisruption ? endDay - startDay : duration,
                    Magnitude = magnitude,
                    Detected = (bool?)row["detected"] == true,
                    SponsorAttributed = (bool?)row["sponsorAttributed"] == true,
                    Summary = (string)row["summary"] ?? "A hidden foreign agent disrupted the settlement."
                };
                var history = ReignServices.WorldHistory;
                if (timedDisruption && ReignCampaignIdentity.HasActiveCampaign() && !ReignSaveSyncCoordinator.IsAlignmentPending
                    && history?.TimelineReady == true && history.TimelineId == timeline
                    && agent.SettlementStringId == effect.SettlementStringId
                    && FindSettlement(effect.SettlementStringId)?.MapFaction is Kingdom targetKingdom)
                {
                    record.AssignmentCampaignId = ReignCampaignIdentity.CurrentCampaignId();
                    record.AssignmentTimelineId = timeline;
                    record.AssignmentId = agent.AssignmentId;
                    record.TargetKingdomStringId = targetKingdom.StringId;
                }
                state.Effects.Add(effect);
                state.ForeignAgentActions.Add(record);
                state.AppliedForeignAgentActionIds.Add(actionId);
            }
            StateChanged?.Invoke();
        }

        internal static bool TryReadForeignAgentDisruptionWindow(JObject row, float day, out float issued, out float expires)
        {
            issued = expires = 0f;
            if (row["issuedDay"]?.Type is not (JTokenType.Integer or JTokenType.Float)
                || row["expiresDay"]?.Type is not (JTokenType.Integer or JTokenType.Float))
                return false;
            issued = (float)row["issuedDay"];
            expires = (float)row["expiresDay"];
            return !float.IsInfinity(issued) && !float.IsInfinity(expires) && issued <= day && day < expires;
        }

        private static bool HasForeignAgentRevision(JObject row, string assignment, int revision)
            => !string.IsNullOrEmpty(assignment) && (string)row["assignmentId"] == assignment
                && row["exposureRevision"]?.Type == JTokenType.Integer && (int)row["exposureRevision"] == revision;

        private static void ApplyForeignAgentAssignment(ReignSpymasterState state, JObject row,
            string timeline, bool typed, bool exposed, float day)
        {
            string agentId = (string)row["agentHeroStringId"] ?? string.Empty;
            string sponsor = (string)row["sponsorKingdomStringId"] ?? string.Empty;
            string assignment = typed ? (string)row["assignmentId"] : string.Empty;
            if (string.IsNullOrWhiteSpace(agentId) || (typed && (string.IsNullOrEmpty(timeline)
                || !HasForeignAgentRevision(row, assignment, exposed ? 1 : 0))))
                return;
            float? recruitedDay = (float?)row["recruitedDay"];
            var agent = state.ForeignAgents.FirstOrDefault(x =>
                string.Equals(x.AgentHeroStringId, agentId, StringComparison.OrdinalIgnoreCase));

            if (agent != null && !typed && (!string.IsNullOrEmpty(agent.AssignmentId) || agent.Exposed))
                return;
            if (agent != null && typed && string.IsNullOrEmpty(agent.AssignmentId) && agent.Exposed)
            {
                // Old native saves only recorded the immutable recruitment fields.
                // Keep their exposure unless the server can bind that exact record.
                if (row["legacyOccurrence"]?.Type != JTokenType.Boolean || !(bool)row["legacyOccurrence"]
                    || agent.AgentHeroStringId != agentId || agent.SponsorKingdomStringId != sponsor
                    || !recruitedDay.HasValue || agent.RecruitedDay != recruitedDay.Value)
                    return;
                agent.AssignmentId = assignment;
                agent.AssignmentTimelineId = timeline;
                agent.ExposurePending = !exposed;
            }
            if (agent != null && agent.AssignmentId == assignment && agent.Exposed)
            {
                if (exposed) agent.ExposurePending = false;
                return;
            }
            if (agent == null)
            {
                agent = new ReignForeignAgentRecord();
                state.ForeignAgents.Add(agent);
            }

            agent.AgentHeroStringId = agentId;
            agent.SponsorKingdomStringId = sponsor;
            agent.SettlementStringId = (string)row["settlementStringId"] ?? string.Empty;
            agent.IsNotable = (bool?)row["isNotable"] == true;
            agent.AssignmentId = assignment;
            agent.AssignmentTimelineId = timeline;
            agent.ExposurePending = false;
            agent.Exposed = exposed;
            agent.ExposedDay = exposed ? (float?)row["exposedDay"] ?? -1f : -1f;
            agent.Activated = !exposed && (bool?)row["activated"] == true;
            agent.RecruitedDay = recruitedDay ?? agent.RecruitedDay;
            agent.NextActionDay = (float?)row["nextActionDay"] ?? day + 1f;
        }

        internal static Settlement ResolveNotableFortification(Hero hero)
        {
            Settlement home = hero?.HomeSettlement;
            if (home?.IsVillage == true) return home.Village?.Bound;
            return home;
        }

        internal static Settlement FindSettlement(string id)
        {
            return string.IsNullOrWhiteSpace(id) ? null : Settlement.All.FirstOrDefault(x => string.Equals(x.StringId, id, StringComparison.OrdinalIgnoreCase));
        }
    }
}
