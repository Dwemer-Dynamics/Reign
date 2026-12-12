using System;
using System.Collections.Generic;
using System.Linq;
using Helpers;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Shared.Rulers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Rulers
{
    public sealed partial class ReignRulerCampaignBehavior
    {
        private const float RulerHandoverContactRadius = 1.5f;
        private const float EmergencyDefenseScore = 0.03f;
        private Dictionary<MobileParty, (RulerJudgment Judgment, Hero Prisoner)> _handoverParties =
            new Dictionary<MobileParty, (RulerJudgment, Hero)>();
        private Dictionary<MobileParty, (RulerJudgment Judgment, Hero Prisoner)> _nextHandoverParties =
            new Dictionary<MobileParty, (RulerJudgment, Hero)>();

        private bool HandoverWarActive(RulerJudgment judgment) => JudgmentRealmsAtWar(judgment)
            && State.Wars.Any(war => war.Id == judgment.WarId && war.Active);

        private void RequestNewCaptureHandover(RulerJudgment judgment, Hero prisoner, MobileParty party)
        {
            // The capture callback may run before native combat has released the party.
            // In that case the existing custody reconciliation will request a route when safe.
            if (!ReignCampaignInitializationGate.IsPending && !ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress
                && (!judgment.CivilWar || Enabled(RulerOptions.CivilWars))
                && CanCarryOutRulerHandover(party) && HoldsHandoverPrisoner(party, prisoner)
                && party.GetNumDaysForFoodToLast() > 0.5f && !_handoverParties.ContainsKey(party))
            {
                _handoverParties.Add(party, (judgment, prisoner));
                party.Ai.RethinkAtNextHourlyTick = true;
            }
        }

        private void AdvanceRulerHandover(RulerJudgment judgment, Hero prisoner, PartyBase holder, Kingdom realm)
        {
            MobileParty party = holder?.MobileParty;
            if (!CanCarryOutRulerHandover(party) || !HoldsHandoverPrisoner(party, prisoner)) return;

            PartyBase destination = null;
            if (IsHandoverDungeon(party.CurrentSettlement, realm))
                destination = party.CurrentSettlement.Party;
            else
            {
                MobileParty sovereign = HandoverSovereignParty(realm);
                if (sovereign != null && PartiesAtHandoverContact(party, sovereign)) destination = sovereign.Party;
            }

            if (destination != null && destination.PrisonRoster.GetTroopCount(prisoner.CharacterObject) == 0)
            {
                TransferPrisonerAction.Apply(prisoner.CharacterObject, holder, destination);
                if (judgment.Stage == RulerJudgmentStage.AwaitingAuthority && prisoner.PartyBelongedToAsPrisoner == destination
                    && destination.PrisonRoster.GetTroopCount(prisoner.CharacterObject) == 1
                    && holder.PrisonRoster.GetTroopCount(prisoner.CharacterObject) == 0
                    && IsSovereignCustody(destination, realm))
                    StartSovereignCustody(judgment, realm.Leader);
                return;
            }

            if (party.GetNumDaysForFoodToLast() <= 0.5f || _nextHandoverParties.ContainsKey(party)) return;
            _nextHandoverParties.Add(party, (judgment, prisoner));
            // Ask for the next native decision once on admission or after an interruption.
            // Following decisions use the normal native cadence and remain interruptible.
            if (!_handoverParties.ContainsKey(party)) party.Ai.RethinkAtNextHourlyTick = true;
        }

        private void PreferRulerHandover(MobileParty party, PartyThinkParams think)
        {
            if (!_handoverParties.TryGetValue(party, out var pending) || ApplyingNative
                || ReignCampaignInitializationGate.IsPending || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress
                || !Enabled(RulerOptions.Judgments) || pending.Judgment.Stage != RulerJudgmentStage.AwaitingAuthority
                || pending.Judgment.CivilWar && !Enabled(RulerOptions.CivilWars)
                || !CanCarryOutRulerHandover(party) || !HoldsHandoverPrisoner(party, pending.Prisoner)
                || !HandoverWarActive(pending.Judgment) || party.GetNumDaysForFoodToLast() <= 0.5f
                || !(party.MapFaction is Kingdom realm) || realm.StringId != pending.Judgment.VictorKingdomId
                || !(pending.Prisoner.MapFaction is Kingdom defeated) || defeated.StringId != pending.Judgment.DefeatedKingdomId
                || defeated.Leader != pending.Prisoner || !TryRulerHandoverScore(think, out float score)) return;

            AIBehaviorData move = FindHandoverDungeon(party, realm);
            if (move == AIBehaviorData.Invalid)
            {
                // A landless realm can still receive its captive in the sovereign's own party.
                // A sovereign sheltered in a settlement outside the realm is not an accessible destination.
                MobileParty sovereign = HandoverSovereignParty(realm);
                if (sovereign == null || sovereign.CurrentSettlement != null || party.CurrentSettlement != null
                    || !HasLandRoute(party, sovereign, NativeCampaign.MapDiagonal * 5f)) return;
                move = new AIBehaviorData(sovereign, AiBehavior.EscortParty, MobileParty.NavigationType.Default,
                    willGatherArmy: false, isFromPort: false, isTargetingPort: false);
            }

            if (think.TryGetBehaviorScore(move, out _)) think.SetBehaviorScore(move, score);
            else think.AddBehaviorScore((move, score));
        }

        private static bool TryRulerHandoverScore(PartyThinkParams think, out float score)
        {
            score = 1.25f;
            if (think.DoNotChangeBehavior) return false;
            foreach (var (move, nativeScore) in think.AIBehaviorScores)
            {
                if (move.AiBehavior == AiBehavior.DefendSettlement && nativeScore >= EmergencyDefenseScore
                    || move.AiBehavior == AiBehavior.MoveToNearestLandOrPort && nativeScore > 0f) return false;
                score = Math.Max(score, nativeScore + 0.01f);
            }
            return true;
        }

        private static bool CanCarryOutRulerHandover(MobileParty party) => party?.IsLordParty == true && party.IsActive
            && !party.IsMainParty && !party.IsDisbanding && !party.IsCurrentlyUsedByAQuest && !party.ShouldBeIgnored
            && party.Army == null && party.AttachedTo == null && party.MapEvent == null && party.SiegeEvent == null
            && party.CurrentSettlement?.IsUnderSiege != true && !party.IsTransitionInProgress && !party.IsCurrentlyAtSea
            && !party.Ai.IsDisabled && !party.Ai.DoNotMakeNewDecisions && !party.Ai.IsAlerted && !party.IsFleeing()
            && party.ShortTermBehavior != AiBehavior.EngageParty && party.ShortTermBehavior != AiBehavior.GoAroundParty
            && party.DefaultBehavior != AiBehavior.DefendSettlement
            && party.LeaderHero is Hero leader && leader.IsAlive && !leader.IsPrisoner
            && ReignServices.CampaignCommand?.ActiveOrderFor(leader.StringId) == null;

        private static bool HoldsHandoverPrisoner(MobileParty party, Hero prisoner) => prisoner?.IsAlive == true
            && prisoner.IsPrisoner && prisoner != Hero.MainHero && prisoner.PartyBelongedToAsPrisoner == party.Party
            && party.PrisonRoster.GetTroopCount(prisoner.CharacterObject) == 1;

        private static bool IsHandoverDungeon(Settlement settlement, Kingdom realm) => settlement?.IsFortification == true
            && settlement.OwnerClan?.Kingdom == realm && !settlement.IsUnderSiege && settlement.Party.MapEvent == null
            && HasHandoverCapacity(settlement.Party);

        private static bool HasHandoverCapacity(PartyBase party) => party.NumberOfPrisoners < party.PrisonerSizeLimit;

        private static MobileParty HandoverSovereignParty(Kingdom realm)
        {
            Hero leader = realm.Leader;
            MobileParty party = leader?.PartyBelongedTo;
            return party?.LeaderHero == leader && party?.MapFaction == realm && CanCarryOutRulerHandover(party)
                && HasHandoverCapacity(party.Party) ? party : null;
        }

        private static bool PartiesAtHandoverContact(MobileParty carrier, MobileParty sovereign)
            => carrier.CurrentSettlement != null || sovereign.CurrentSettlement != null
                ? carrier.CurrentSettlement == sovereign.CurrentSettlement && carrier.CurrentSettlement.MapFaction == carrier.MapFaction
                : carrier.Position.Distance(sovereign.Position) <= RulerHandoverContactRadius
                    && HasLandRoute(carrier, sovereign, RulerHandoverContactRadius);

        private static bool HasLandRoute(MobileParty carrier, MobileParty sovereign, float maximumDistance)
        {
            var origin = carrier.CurrentNavigationFace;
            var destination = sovereign.CurrentNavigationFace;
            if (!carrier.HasLandNavigationCapability || !sovereign.HasLandNavigationCapability
                || !origin.IsValid() || !destination.IsValid()) return false;
            // The general party distance model can return straight-line distance even
            // across an obstacle. Require an actual land path for a field handover.
            var terrain = NativeCampaign.Current.Models.PartyNavigationModel
                .GetInvalidTerrainTypesForNavigationType(MobileParty.NavigationType.Default);
            return NativeCampaign.Current.MapSceneWrapper.GetPathDistanceBetweenAIFaces(origin, destination,
                carrier.GetPosition2D, sovereign.GetPosition2D, 0.3f, maximumDistance, out float distance,
                terrain, 0, 0) && distance >= 0f && distance <= maximumDistance;
        }

        private static AIBehaviorData FindHandoverDungeon(MobileParty party, Kingdom realm)
        {
            var best = AIBehaviorData.Invalid;
            float nearest = float.MaxValue;
            foreach (var fief in realm.Fiefs)
            {
                Settlement destination = fief.Settlement;
                if (!IsHandoverDungeon(destination, realm) || party.CurrentSettlement == destination) continue;
                Consider(destination, false);
                if (destination.HasPort && party.HasNavalNavigationCapability) Consider(destination, true);
            }
            return best;

            void Consider(Settlement destination, bool targetPort)
            {
                AiHelper.GetBestNavigationTypeAndAdjustedDistanceOfSettlementForMobileParty(party, destination,
                    targetPort, out var navigation, out float distance, out bool fromPort);
                if (navigation == MobileParty.NavigationType.None || !(distance >= 0f && distance < float.MaxValue)
                    || distance > nearest || distance == nearest && best.Party is Settlement prior
                        && string.CompareOrdinal(destination.StringId, prior.StringId) >= 0) return;
                best = new AIBehaviorData(destination, AiBehavior.GoToSettlement, navigation,
                    willGatherArmy: false, isFromPort: fromPort, isTargetingPort: targetPort);
                nearest = distance;
            }
        }
    }
}
