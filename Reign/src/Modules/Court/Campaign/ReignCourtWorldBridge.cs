using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Actions;
using Reign.Client.Characters.Integration;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.Spymaster.Campaign;
using Reign.Client.WorldSimulation.Actions;
using Reign.Client.WorldSimulation.Domain;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;

namespace Reign.Client.Court.Campaign
{
    // World Simulation reaches Court only through ICourtWorldBridge (ReignServices.CourtWorld). Every member
    // forwards to the existing Court member; HasExposedAgentEvidence moved here from ReignArrestCampaignBehavior.
    public sealed partial class ReignCourtCampaignBehavior : ICourtWorldBridge
    {
        bool ICourtWorldBridge.IsRuleModeActive => IsRuleModeActive;
        Hero ICourtWorldBridge.ActiveSpymaster => ActiveSpymaster;
        int ICourtWorldBridge.ActiveSpymasterMissionCount => ActiveSpymasterMissionCount;
        int ICourtWorldBridge.SpymasterMissionCapacity => SpymasterMissionCapacity;

        IReadOnlyList<ReignActionOption> ICourtWorldBridge.AgreementSocialChoices(ActionClause clause) => AgreementSocialChoices(clause);
        List<string> ICourtWorldBridge.CheckCourtAgreement(ActionClause clause) => CheckCourtAgreement(clause);
        IEnumerable<string> ICourtWorldBridge.CheckCourtAgreementPackage(ActionAgreement agreement) => CheckCourtAgreementPackage(agreement);
        JObject ICourtWorldBridge.CaptureCourtAgreement(ActionClause clause) => CaptureCourtAgreement(clause);
        void ICourtWorldBridge.ApplyCourtAgreement(ActionAgreement agreement, ActionClause clause, AgreementStep step) => ApplyCourtAgreement(agreement, clause, step);
        bool ICourtWorldBridge.ObserveCourtAgreement(ActionClause clause, AgreementStep step) => ObserveCourtAgreement(clause, step);

        bool ICourtWorldBridge.IsProtectedDocketCustody(Hero prisoner) => IsProtectedDocketCustody(prisoner);
        void ICourtWorldBridge.ProcessEconomyShipmentArrivals() => ProcessEconomyShipmentArrivals();
        float ICourtWorldBridge.GetDocketVillageProductionFactor(Village village) => GetDocketVillageProductionFactor(village);
        float ICourtWorldBridge.GetSpymasterFoodFactor(Town town) => GetSpymasterFoodFactor(town);
        float ICourtWorldBridge.GetSpymasterConstructionFactor(Town town) => GetSpymasterConstructionFactor(town);
        float ICourtWorldBridge.GetSpymasterSecurityDelta(Town town) => GetSpymasterSecurityDelta(town);
        float ICourtWorldBridge.GetSpymasterLoyaltyDelta(Town town) => GetSpymasterLoyaltyDelta(town);
        bool ICourtWorldBridge.IsNobleVisitorReserved(Hero hero) => IsNobleVisitorReserved(hero);

        bool ICourtWorldBridge.HasExposedAgentEvidence(Hero accused, out string evidence)
        {
            evidence = string.Empty;
            string accusedId = accused?.StringId;
            var history = ReignServices.WorldHistory;
            if (string.IsNullOrWhiteSpace(accusedId) || !ReignCampaignIdentity.HasActiveCampaign()
                || ReignSaveSyncCoordinator.IsAlignmentPending || history?.TimelineReady != true
                || !ReferenceEquals(ReignServices.CourtWorld, this))
                return false;

            string timeline = history.TimelineId;
            ReignSpymasterState state = SpymasterState;
            ReignForeignAgentRecord agent = state?.ForeignAgents?.FirstOrDefault(candidate => candidate?.Exposed == true
                && !candidate.ExposurePending
                && string.Equals(candidate.AgentHeroStringId, accusedId, StringComparison.Ordinal)
                // Older native records can lack assignment scope. A typed assignment must match this timeline.
                && (string.IsNullOrEmpty(candidate.AssignmentTimelineId)
                    ? string.IsNullOrEmpty(candidate.AssignmentId)
                    : string.Equals(candidate.AssignmentTimelineId, timeline, StringComparison.Ordinal)));
            if (agent == null) return false;
            // Detected actions only retain a hero ID, without the assignment or timeline.
            evidence = "foreign_agent:" + agent.AgentHeroStringId;
            return true;
        }

        bool ICourtWorldBridge.HasPublicMurderArrestEvidence(Hero accused, out string evidence)
        {
            evidence = string.Empty;
            var history = ReignServices.WorldHistory;
            if (string.IsNullOrWhiteSpace(accused?.StringId) || !ReignCampaignIdentity.HasActiveCampaign()
                || ReignSaveSyncCoordinator.IsAlignmentPending || history?.TimelineReady != true
                || !ReferenceEquals(ReignServices.CourtWorld, this) || _rulerDocketState?.NobleMatters == null)
                return false;

            string campaignId = ReignCampaignIdentity.CurrentCampaignId();
            string timelineId = history.TimelineId;
            foreach (var matter in _rulerDocketState.NobleMatters)
            {
                evidence = matter?.PublicMurderArrestEvidenceId(campaignId, timelineId, accused.StringId) ?? string.Empty;
                if (evidence.Length > 0)
                    return true;
            }
            return false;
        }

        bool ICourtWorldBridge.HasPublicSabotageArrestEvidence(Hero ruler, Hero accused, out string evidence)
        {
            evidence = string.Empty;
            var history = ReignServices.WorldHistory;
            Kingdom kingdom = ruler?.Clan?.Kingdom;
            ReignSpymasterState state = SpymasterState;
            if (kingdom == null || kingdom.IsEliminated || kingdom.Leader != ruler || accused == null
                || !ReignCampaignIdentity.HasActiveCampaign() || ReignSaveSyncCoordinator.IsAlignmentPending
                || history?.TimelineReady != true || !ReferenceEquals(ReignServices.CourtWorld, this)
                || state?.ForeignAgents == null || state.ForeignAgentActions == null
                || state.AppliedForeignAgentActionIds == null)
                return false;

            string campaignId = ReignCampaignIdentity.CurrentCampaignId();
            string timelineId = history.TimelineId;
            var agents = state.ForeignAgents.Where(agent => agent?.AgentHeroStringId == accused.StringId
                && agent.AssignmentTimelineId == timelineId).Take(2).ToArray();
            if (agents.Length != 1)
                return false;

            foreach (var action in state.ForeignAgentActions)
            {
                string candidate = action?.PublicSabotageArrestEvidenceId(campaignId, timelineId,
                    kingdom.StringId, accused.StringId, agents[0]);
                if (!string.IsNullOrEmpty(candidate)
                    && state.AppliedForeignAgentActionIds.Count(id => id == action.ActionId) == 1
                    && state.ForeignAgentActions.Count(row => row?.ActionId == action.ActionId) == 1)
                {
                    evidence = candidate;
                    return true;
                }
            }
            return false;
        }
    }
}
