using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Reign.Client.Actions;
using Reign.Client.Characters.Integration;
using Reign.Client.WorldSimulation.UI;
using Reign.Client.Dialogue.Integration;
using Reign.Client.Dialogue.UI;
using Reign.Client.Persistence.Integration;
using Reign.Client.Persistence.Save;
using Reign.Client.Platform.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.Platform.Settings;
using Reign.Client.World;
using Reign.Client.WorldSimulation.Actions;
using Reign.Client.WorldSimulation.Rulers;
using Reign.Client.WorldSimulation.World;
using Reign.Core.Contracts.Actions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.Localization;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.Relationships.Campaign
{
    internal sealed class ReignRulerInvitation
    {
        public string Id, CampaignId, TimelineId, ActionId, RulerId, KingdomId, PlayerId, ClanId;
        public string TransitionActionId, AppliedActionId;
        public bool OathInfluence, OathRelation, OathEquipment, OathTroops, FirstOathReward;
        public double CapturedDay;
        public double? DeliveredDay;
        public bool Dispatched, Closed;
        public int ReservedGrant, PaidGrant, AgreedRate;
    }

    public sealed partial class ReignRelationshipCampaignBehavior
    {
        private List<ReignRulerInvitation> _rulerInvitations = new List<ReignRulerInvitation>();
        private List<string> _rulerInvitationSave;
        private bool _rulerMailInFlight, _rulerServerSupportsInvitations;
        private int _rulerMailScheduledHour = -1;

        private static string RulerTimeline => ReignServices.WorldHistory?.TimelineId ?? "main";
        private static string RulerCampaignId => ReignCampaignIdentity.CurrentCampaignId();

        private static bool RulerInvitationRuntimeReady => NativeCampaign.Current != null
            && Hero.MainHero != null && Clan.PlayerClan != null
            && !ReignCampaignInitializationGate.IsPending && !ReignSaveSyncCoordinator.IsAlignmentPending
            && !string.IsNullOrWhiteSpace(RulerCampaignId);

        private void SyncRulerInvitations(IDataStore store)
        {
            if (store.IsSaving)
                _rulerInvitationSave = ReignSavePayloadCodec.Encode(JsonConvert.SerializeObject(_rulerInvitations));
            store.SyncData("_reignRulerInvitationsV1", ref _rulerInvitationSave);
            if (store.IsLoading)
            {
                _rulerInvitations = _rulerInvitationSave?.Count > 0
                    ? JsonConvert.DeserializeObject<List<ReignRulerInvitation>>(ReignSavePayloadCodec.Decode(_rulerInvitationSave))
                        ?? new List<ReignRulerInvitation>()
                    : new List<ReignRulerInvitation>();
                _rulerServerSupportsInvitations = false;
                _rulerMailScheduledHour = -1;
            }
        }

        private static bool InvitationBelongsHere(ReignRulerInvitation offer) => offer.CampaignId == RulerCampaignId
            && offer.PlayerId == Hero.MainHero?.StringId && offer.ClanId == Clan.PlayerClan?.StringId;

        private static bool InvitationOpen(ReignRulerInvitation offer) => InvitationBelongsHere(offer)
            && !offer.Closed && ReignRulerRecruitment.IsOpen(CampaignTime.Now.ToDays, offer.CapturedDay, offer.DeliveredDay);

        internal bool OwnsRulerInvitation(string action, Kingdom kingdom) =>
            _rulerInvitations.Any(offer => InvitationOpen(offer) && offer.ActionId == action
                && (action == ReignRulerRecruitment.Mercenary || offer.KingdomId == kingdom?.StringId));

        internal bool CaptureRulerInvitation(string action, Kingdom kingdom)
        {
            if (!RulerInvitationRuntimeReady) return false;
            if (OwnsRulerInvitation(action, kingdom)) return true;
            if (!_rulerServerSupportsInvitations || ReignSettings.Instance?.CorrespondenceEnabled == false) return false;
            if (CheckRulerEligibility(action, kingdom?.Leader, kingdom, false).Length > 0) return true;

            _rulerInvitations.Add(new ReignRulerInvitation
            {
                Id = Guid.NewGuid().ToString("N"), CampaignId = RulerCampaignId, TimelineId = RulerTimeline,
                PlayerId = Hero.MainHero.StringId, ClanId = Clan.PlayerClan.StringId,
                RulerId = kingdom.Leader.StringId, KingdomId = kingdom.StringId, ActionId = action,
                CapturedDay = CampaignTime.Now.ToDays
            });
            return true;
        }

        private void ScheduleRulerCorrespondence()
        {
            if (!RulerInvitationRuntimeReady || _rulerMailInFlight) return;
            int hour = (int)CampaignTime.Now.ToHours;
            if (_rulerMailScheduledHour == hour) return;
            _rulerMailScheduledHour = hour;
            foreach (var funded in _rulerInvitations.Where(offer => offer.CampaignId == RulerCampaignId
                && offer.TransitionActionId != null && offer.ReservedGrant > 0))
                TryPayRecruitmentGrant(funded);
            foreach (var offer in _rulerInvitations.Where(InvitationBelongsHere))
            {
                if (offer.TimelineId != RulerTimeline)
                {
                    offer.TimelineId = RulerTimeline;
                    if (!offer.DeliveredDay.HasValue) offer.Dispatched = false;
                }
                var kingdom = ReignObjectResolver.FindKingdom(offer.KingdomId);
                if (kingdom == null || kingdom.IsEliminated || kingdom.Leader?.StringId != offer.RulerId)
                    offer.Closed = true;
            }
            _rulerInvitations.RemoveAll(offer => (!InvitationOpen(offer) || !InvitationBelongsHere(offer))
                && offer.ReservedGrant == 0 && CampaignTime.Now.ToDays > (offer.DeliveredDay ?? offer.CapturedDay) + 60);
            var pending = _rulerInvitations.Where(offer => InvitationOpen(offer) && !offer.Dispatched).Take(4).ToList();
            if (_rulerServerSupportsInvitations && pending.Count == 0 && hour % 24 != 0) return;
            _rulerMailInFlight = true;
            _ = DispatchRulerCorrespondence(pending);
        }

        private async Task DispatchRulerCorrespondence(List<ReignRulerInvitation> pending)
        {
            var campaign = NativeCampaign.Current;
            int generation = ReignSaveSyncCoordinator.CampaignGeneration;
            string timeline = RulerTimeline;
            bool Current() => ReferenceEquals(Instance, this) && ReferenceEquals(NativeCampaign.Current, campaign)
                && ReignSaveSyncCoordinator.CampaignGeneration == generation && RulerTimeline == timeline && RulerInvitationRuntimeReady;
            try
            {
                var health = await ReignServerClient.GetJsonAsync("/health").ConfigureAwait(false);
                bool supported = health?.Value<string>(ReignRulerRecruitment.Capability) == ReignRulerRecruitment.Schema;
                await ReignMainThread.InvokeAsync(() => { if (Current()) _rulerServerSupportsInvitations = supported; }).ConfigureAwait(false);
                if (!supported) return;
                foreach (var offer in pending)
                {
                    Task<bool> dispatch = null;
                    await ReignMainThread.InvokeAsync(() =>
                    {
                        if (!Current() || !InvitationOpen(offer) || offer.Dispatched) return;
                        var ruler = FindHero(offer.RulerId);
                        var kingdom = ReignObjectResolver.FindKingdom(offer.KingdomId);
                        if (ruler == null || kingdom?.Leader != ruler) return;
                        var location = ruler.CurrentSettlement ?? ruler.PartyBelongedTo?.LastVisitedSettlement;
                        string whereabouts = location == null ? "Ask after my whereabouts if you wish to meet."
                            : "I was most recently at " + location.Name + ". Ask after me if I have moved on.";
                        string reason = offer.ActionId == ReignRulerRecruitment.Mercenary
                            ? "I would like to discuss employing your clan as mercenaries under our banner."
                            : "Word of your growing reputation has reached me. I would like to discuss receiving your clan's oath of fealty.";
                        string text = Hero.MainHero.Name + ",\n\n" + reason + " If you are interested, come and speak with me in person so we can discuss the terms. "
                            + whereabouts + "\n\n" + ruler.Name + ", ruler of " + kingdom.Name;
                        dispatch = ReignCorrespondenceClient.SendRulerInvitationAsync(offer.Id, ruler, Hero.MainHero, text, CampaignTime.Now.ToDays);
                    }).ConfigureAwait(false);
                    if (dispatch != null && await dispatch.ConfigureAwait(false))
                        await ReignMainThread.InvokeAsync(() => { if (Current() && InvitationBelongsHere(offer)) offer.Dispatched = true; }).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { ReignLog.Warn("Ruler invitation correspondence: " + ex.Message); }
            finally
            {
                await ReignMainThread.InvokeAsync(() => { _rulerMailInFlight = false; }).ConfigureAwait(false);
            }
        }

        private bool ObserveRulerInvitationLetter(ReignLetter letter)
        {
            if (letter.Source != ReignRulerRecruitment.LetterSource) return true;
            var offer = _rulerInvitations.FirstOrDefault(item => item.Id == letter.Reason && InvitationOpen(item)
                && item.RulerId == letter.SenderId && item.PlayerId == letter.RecipientId);
            if (offer == null) return false;
            offer.TimelineId = RulerTimeline;
            offer.Dispatched = true;
            offer.DeliveredDay ??= letter.DeliveredDay;
            return true;
        }

        internal static bool IsRulerAudience(Hero ruler) => ruler != null && !ruler.IsPrisoner
            && (Hero.OneToOneConversationHero == ruler || ReignIndividualChatScreenManager.IsOpen
                && ReignIndividualChatScreenManager.ActiveHero == ruler);

        internal IEnumerable<ReignRulerInvitation> RulerInvitationsFor(Hero ruler, bool audience)
        {
            if (!RulerInvitationRuntimeReady || ruler == null || audience && !IsRulerAudience(ruler)) yield break;
            foreach (var offer in _rulerInvitations.Where(offer => InvitationOpen(offer)
                && offer.RulerId == ruler.StringId && offer.DeliveredDay.HasValue && offer.TimelineId == RulerTimeline))
                yield return offer;
        }

        internal void DeclineRulerInvitation(ReignRulerInvitation offer)
        {
            if (offer != null && _rulerInvitations.Contains(offer) && InvitationOpen(offer) && offer.TransitionActionId == null)
                offer.Closed = true;
        }

        private static string CheckRulerEligibility(string action, Hero ruler, Kingdom kingdom, bool atAudience)
        {
            if (kingdom == null || kingdom.IsEliminated || ruler == null || kingdom.Leader != ruler
                || ruler.IsDead || ruler.IsChild || ruler.IsPrisoner || ruler.IsFugitive)
                return "The ruler who sent the invitation is no longer available.";
            if (Hero.MainHero == null || Clan.PlayerClan?.Leader != Hero.MainHero || Hero.MainHero.IsPrisoner)
                return "Your clan currently cannot enter service.";
            if (ReignRulerCampaignBehavior.Restricted(Clan.PlayerClan, kingdom))
                return "Your exile currently prevents entering service.";
            bool eligible = action == ReignRulerRecruitment.Mercenary
                ? FactionHelper.CanPlayerOfferMercenaryService(kingdom, out _, out _)
                : FactionHelper.CanPlayerOfferVassalage(kingdom, out _, out _);
            if (!eligible) return "Your clan's allegiance, land, standing, clan tier or current wars no longer meet the kingdom's terms.";
            if (action == ReignRulerRecruitment.Vassal && atAudience)
            {
                if (!ReignRulerRecruitmentNative.CanApplyOathRewards)
                    return "The current game version's native oath rewards are unavailable.";
                if (NativeCampaign.Current.Models.DiplomacyModel.GetScoreOfKingdomToGetClan(kingdom, Clan.PlayerClan) <= 0f)
                    return "The ruler no longer wants to receive your oath.";
            }
            return "";
        }

        private static int NativeRecruitmentRate(Kingdom kingdom) => NativeCampaign.Current.Models.MinorFactionsModel
            .GetMercenaryAwardFactorToJoinKingdom(Clan.PlayerClan, kingdom, neededAmountForClanToJoinCalculation: true);

        private static int MaximumRecruitmentRate(Kingdom kingdom, int openingRate)
        {
            // Use the native quote even if the wallet currently has no room for
            // a premium. Keep a budget balance above the added exposure.
            int nativePremium = Math.Max(0, ReignRulerRecruitment.MaximumRate(openingRate) - openingRate);
            int budgetPremium = Math.Max(0, kingdom.KingdomBudgetWallet / 100);
            return openingRate + Math.Min(nativePremium, budgetPremium);
        }

        private static int MaximumRecruitmentGrant(Hero ruler) =>
            Math.Min(ReignRulerRecruitment.MaximumSigningGrant, Math.Max(0, ruler.Gold / 10));

        internal JArray RulerNegotiationFacts(Hero ruler)
        {
            return new JArray(RulerInvitationsFor(ruler, true).Select(offer =>
            {
                var kingdom = ReignObjectResolver.FindKingdom(offer.KingdomId);
                string reason = CheckRulerEligibility(offer.ActionId, ruler, kingdom, true);
                int rate = reason.Length == 0 && offer.ActionId == ReignRulerRecruitment.Mercenary ? NativeRecruitmentRate(kingdom) : 0;
                return new JObject
                {
                    ["invitationId"] = offer.Id, ["actionId"] = offer.ActionId, ["rulerId"] = ruler.StringId,
                    ["kingdomId"] = offer.KingdomId, ["openingRate"] = rate,
                    ["maximumRate"] = rate > 0 ? MaximumRecruitmentRate(kingdom, rate) : 0,
                    ["maximumSigningGrant"] = reason.Length == 0 && offer.ActionId == ReignRulerRecruitment.Vassal ? MaximumRecruitmentGrant(ruler) : 0,
                    ["eligible"] = reason.Length == 0, ["reason"] = reason
                };
            }));
        }

        internal ActionAgreement StandardRulerOffer(ReignRulerInvitation offer, Hero ruler)
        {
            if (!RulerInvitationsFor(ruler, true).Contains(offer)) return null;
            var kingdom = ReignObjectResolver.FindKingdom(offer.KingdomId);
            if (CheckRulerEligibility(offer.ActionId, ruler, kingdom, true).Length > 0) return null;
            var agreement = new ActionAgreement
            {
                PlayerId = offer.PlayerId, NpcId = offer.RulerId, ProposerId = offer.RulerId,
                ConversationId = ReignActionConversationPolicy.ConversationContextId(RulerCampaignId, RulerTimeline, offer.RulerId),
                Channel = AgreementChannel.InPerson, Origin = ActionOrigin.Conversation, State = AgreementState.Counteroffered,
                CreatedDay = CampaignTime.Now.ToDays, ExpiresDay = offer.DeliveredDay.Value + ReignRulerRecruitment.AudienceDays
            };
            var clause = new ActionClause { ActionId = offer.ActionId, ActorId = offer.RulerId, RecipientId = offer.PlayerId };
            clause.Arguments["targetKingdomId"] = offer.KingdomId;
            clause.Arguments["terms.invitationId"] = offer.Id;
            if (offer.ActionId == ReignRulerRecruitment.Mercenary)
                clause.Arguments["terms.awardMultiplier"] = NativeRecruitmentRate(kingdom).ToString(CultureInfo.InvariantCulture);
            agreement.Clauses.Add(clause);
            if (ReignActionService.Preview(agreement).Count > 0) return null;
            ReignActionWording.Render(agreement);
            agreement.NpcAcceptedHash = agreement.TermsHash();
            ReignServices.Agreement.RegisterRulerRecruitmentOffer(agreement);
            return agreement;
        }

        internal ReignActionResult ApplyRulerRecruitment(ReignWorldActionRecord action)
        {
            string reason = CheckRulerRecruitmentRecord(action, out var offer, out var kingdom, out int rate, out int grant);
            if (reason.Length > 0) return ReignActionResult.Obsolete(reason, "ruler_invitation_unavailable");
            if (offer.AppliedActionId == action.ActionId)
                return RecruitmentCompleted(offer, kingdom);

            if (!(Game.Current?.GameStateManager?.ActiveState is MapState)
                || Mission.Current != null || MobileParty.MainParty?.MapEvent != null
                || NativeCampaign.Current.ConversationManager?.IsConversationInProgress == true
                || ReignIndividualChatScreenManager.IsOpen || ReignPartyChatScreenManager.IsOpenOrPending
                || ReignSocialEventScreenManager.IsOpen || ReignCorrespondenceScreenManager.IsOpen)
                return ReignActionResult.Progress("The agreement will take effect when you return to the campaign map.", 1f / 1440f);
            if (offer.TransitionActionId == action.ActionId)
                return SettleRulerRecruitment(offer, kingdom);

            var clan = Clan.PlayerClan;
            var ruler = kingdom.Leader;
            var oldKingdom = clan.Kingdom;
            bool wasMercenary = clan.IsUnderMercenaryService;
            bool mercenary = offer.ActionId == ReignRulerRecruitment.Mercenary;
            if (grant > 0)
            {
                ruler.ChangeHeroGold(-grant);
                offer.ReservedGrant = grant;
            }
            try
            {
                if (mercenary)
                    ChangeKingdomAction.ApplyByJoinFactionAsMercenary(clan, kingdom, default, rate);
                else if (oldKingdom == kingdom && wasMercenary)
                    EndMercenaryServiceAction.EndByBecomingVassal(clan);
                else
                    // Native JoinKingdom ends an existing foreign mercenary contract within
                    // the join. A veto on the join leaves that old contract intact.
                    ChangeKingdomAction.ApplyByJoinToKingdom(clan, kingdom);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Native recruitment transition returned an error: " + ex.Message);
            }

            if (clan.Kingdom != kingdom || clan.IsUnderMercenaryService != mercenary
                || mercenary && clan.MercenaryAwardMultiplier != rate)
            {
                if (offer.ReservedGrant > 0)
                {
                    ruler.ChangeHeroGold(offer.ReservedGrant);
                    offer.ReservedGrant = 0;
                }
                if (clan.Kingdom != oldKingdom || clan.IsUnderMercenaryService != wasMercenary)
                {
                    offer.Closed = true;
                    return ReignActionResult.FailTerminal("The native faction transition changed your old service but could not complete the new one.",
                        "ruler_transition_incomplete", "native_partial");
                }
                return ReignActionResult.Obsolete("Bannerlord declined to change your allegiance.", "ruler_transition_blocked");
            }

            offer.TransitionActionId = action.ActionId;
            offer.AgreedRate = rate;
            offer.Closed = true;
            if (!mercenary) offer.FirstOathReward = ReignRulerRecruitmentNative.IsFirstOath();
            return SettleRulerRecruitment(offer, kingdom);
        }

        private static ReignActionResult SettleRulerRecruitment(ReignRulerInvitation offer, Kingdom kingdom)
        {
            try
            {
                if (!TryPayRecruitmentGrant(offer))
                    return ReignActionResult.Progress("Your clan joined. The agreed grant is reserved until your clan can receive it.");
                if (offer.ActionId == ReignRulerRecruitment.Vassal)
                    ReignRulerRecruitmentNative.ApplyOathRewards(offer, kingdom);
                offer.AppliedActionId = offer.TransitionActionId;
                return RecruitmentCompleted(offer, kingdom);
            }
            catch (Exception ex)
            {
                ReignLog.Warn("The ruler agreement joined the kingdom, but its reward is pending: " + ex.Message);
                return ReignActionResult.Progress("Your clan joined. The game is still settling the agreed rewards.");
            }
        }

        private static bool TryPayRecruitmentGrant(ReignRulerInvitation offer)
        {
            if (offer.ReservedGrant == 0) return true;
            if (offer.TransitionActionId == null) return false;
            var clan = ReignObjectResolver.FindClan(offer.ClanId);
            var original = FindHero(offer.PlayerId);
            var recipient = original is { IsAlive: true } && original.Clan == clan ? original : clan?.Leader;
            if (recipient == null || !recipient.IsAlive || (long)recipient.Gold + offer.ReservedGrant > int.MaxValue)
                return false;
            recipient.ChangeHeroGold(offer.ReservedGrant);
            offer.PaidGrant = offer.ReservedGrant;
            offer.ReservedGrant = 0;
            return true;
        }

        private static ReignActionResult RecruitmentCompleted(ReignRulerInvitation offer, Kingdom kingdom)
        {
            bool mercenary = offer.ActionId == ReignRulerRecruitment.Mercenary;
            string terms = mercenary ? "awardMultiplier=" + offer.AgreedRate : "signingGrant=" + offer.PaidGrant;
            string message = mercenary ? "Your clan entered mercenary service for " + kingdom.Name + " at "
                    + offer.AgreedRate + " denars per influence."
                : "Your clan swore fealty to " + kingdom.Name + "."
                    + (offer.PaidGrant > 0 ? " You received " + offer.PaidGrant + " denars as agreed." : "");
            return ReignActionResult.Done(message)
                .WithEffect(mercenary ? "mercenary_service_started" : "vassalage_started",
                    "kingdom", kingdom.StringId, kingdom.InformalName.ToString(), "clanId=" + offer.ClanId + ";" + terms)
                .WithChangedEntity("clan", offer.ClanId, Clan.PlayerClan.Name.ToString(), "kingdom_changed");
        }

        internal string PreviewRulerAgreement(ActionAgreement agreement)
        {
            var clause = agreement.Clauses.First(c => ReignRulerRecruitment.IsAction(c.ActionId));
            if (agreement.Origin != ActionOrigin.Conversation || agreement.Channel != AgreementChannel.InPerson
                || agreement.Clauses.Count != 1 || agreement.AdvancePayment || clause.ActorId != agreement.NpcId || clause.RecipientId != agreement.PlayerId
                || clause.Installments != 1 || clause.Timing != TermTiming.Immediate || clause.DurationDays != 0
                || clause.IntervalDays != 0 || clause.ConditionKind.Length != 0 || clause.ConditionTargetId.Length != 0
                || clause.DueDay > CampaignTime.Now.ToDays + 0.0001 || !IsRulerAudience(FindHero(clause.ActorId)))
                return "Only an immediate offer from the ruler in your current private audience can change your allegiance.";
            var record = ReignActionService.WorldRecord(agreement, clause);
            return CheckRulerRecruitmentRecord(record, out _, out _, out _, out _);
        }

        internal string CheckRulerRecruitmentRecord(ReignWorldActionRecord action, out ReignRulerInvitation offer,
            out Kingdom kingdom, out int rate, out int grant)
        {
            offer = null; kingdom = null; rate = 0; grant = 0;
            if (!RulerInvitationRuntimeReady || action.Source != "structured_agreement" || action.AuthorizationMode != "explicit_agreement")
                return "Kingdom service requires an approved in-person Reign agreement.";
            var terms = JObject.Parse(action.TermsJson ?? "{}");
            string invitationId = terms.Value<string>("invitationId");
            string kind = action.Type == ReignWorldActionType.RegularHirePlayerAsMercenary
                ? ReignRulerRecruitment.Mercenary : ReignRulerRecruitment.Vassal;
            offer = _rulerInvitations.FirstOrDefault(item => item.Id == invitationId && InvitationBelongsHere(item)
                && item.TimelineId == RulerTimeline && item.DeliveredDay.HasValue && item.ActionId == kind
                && item.RulerId == action.ActorHeroStringId && item.PlayerId == action.TargetHeroStringId
                && item.KingdomId == action.TargetKingdomStringId && item.KingdomId == action.ActorKingdomStringId);
            if (offer == null) return "The agreement does not match a delivered invitation from this ruler.";
            kingdom = ReignObjectResolver.FindKingdom(offer.KingdomId);
            if (offer.TransitionActionId == action.ActionId && kingdom != null
                && Clan.PlayerClan.Kingdom == kingdom && Clan.PlayerClan.IsUnderMercenaryService == (kind == ReignRulerRecruitment.Mercenary))
                return "";
            if (!InvitationOpen(offer)) return "This invitation has ended.";
            Hero ruler = FindHero(offer.RulerId);
            string reason = CheckRulerEligibility(kind, ruler, kingdom, true);
            if (reason.Length > 0) return reason;
            if (terms["minimumStayDays"] != null) return "Fixed periods of service are unavailable.";
            if (kind == ReignRulerRecruitment.Mercenary)
            {
                int native = NativeRecruitmentRate(kingdom);
                if (!ReignRulerRecruitment.TryReadNumber(terms.Value<string>("awardMultiplier"), 1,
                    MaximumRecruitmentRate(kingdom, native), out rate))
                    return "The proposed mercenary pay is outside the kingdom's current range. Review a fresh quote.";
            }
            else if (terms["signingGrant"] != null && (!ReignRulerRecruitment.TryReadNumber(terms.Value<string>("signingGrant"), 0,
                MaximumRecruitmentGrant(ruler), out grant) || (long)Hero.MainHero.Gold + grant > int.MaxValue))
                return "The ruler cannot currently fund that signing grant. Review a fresh quote.";
            return "";
        }
    }

    internal static class ReignRulerRecruitmentNative
    {
        private const string HarmonyId = "reign.ruler-recruitment";
        private static bool _attempted;
        internal static FieldInfo VassalRewardFlag { get; private set; }
        internal static bool CanApplyOathRewards => VassalRewardFlag?.FieldType == typeof(bool);

        internal static void Install()
        {
            if (_attempted) return;
            _attempted = true;
            var type = typeof(VassalAndMercenaryOfferCampaignBehavior);
            var mercenary = AccessTools.DeclaredMethod(type, "CreateMercenaryOffer", new[] { typeof(Kingdom) });
            var vassal = AccessTools.DeclaredMethod(type, "CreateVassalOffer", new[] { typeof(Kingdom) });
            var vassalSelection = AccessTools.DeclaredMethod(type, "VassalKingdomSelectionConditionsHold", new[] { typeof(Kingdom) });
            var mercenarySlot = AccessTools.DeclaredMethod(type, "CanPlayerClanReceiveMercenaryOffer", Type.EmptyTypes);
            var vassalSlot = AccessTools.DeclaredMethod(type, "CanPlayerClanReceiveVassalOffer", Type.EmptyTypes);
            VassalRewardFlag = AccessTools.DeclaredField(typeof(LordConversationsCampaignBehavior), "_receivedVassalRewards");
            if (mercenary?.ReturnType != typeof(void) || vassal?.ReturnType != typeof(void)
                || vassalSelection?.ReturnType != typeof(bool) || mercenarySlot?.ReturnType != typeof(bool)
                || vassalSlot?.ReturnType != typeof(bool) || !CanApplyOathRewards)
            {
                ReignLog.Warn("Native ruler recruitment signatures are unavailable. Bannerlord owns these offers.");
                return;
            }

            var harmony = new Harmony(HarmonyId);
            try
            {
                harmony.Patch(mercenary, prefix: new HarmonyMethod(typeof(ReignRulerRecruitmentNative), nameof(CaptureMercenary)));
                harmony.Patch(vassal, prefix: new HarmonyMethod(typeof(ReignRulerRecruitmentNative), nameof(CaptureVassal)));
                harmony.Patch(vassalSelection, postfix: new HarmonyMethod(typeof(ReignRulerRecruitmentNative), nameof(FilterVassal)));
                var slotCheck = new HarmonyMethod(typeof(ReignRulerRecruitmentNative), nameof(FilterOccupiedMercenarySlot));
                harmony.Patch(mercenarySlot, postfix: slotCheck);
                harmony.Patch(vassalSlot, postfix: slotCheck);
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(HarmonyId);
                ReignLog.Warn("Could not install ruler recruitment hooks. Bannerlord owns these offers. " + ex.Message);
            }
        }

        private static LordConversationsCampaignBehavior OathOwner =>
            NativeCampaign.Current.GetCampaignBehavior<LordConversationsCampaignBehavior>();

        internal static bool IsFirstOath() => CanApplyOathRewards && OathOwner is LordConversationsCampaignBehavior owner
            && VassalRewardFlag.GetValue(owner) is false;

        internal static void ApplyOathRewards(ReignRulerInvitation offer, Kingdom kingdom)
        {
            var rewards = NativeCampaign.Current.Models.VassalRewardsModel;
            if (!offer.OathInfluence)
            {
                GainKingdomInfluenceAction.ApplyForJoiningFaction(Hero.MainHero, rewards.InfluenceReward);
                offer.OathInfluence = true;
            }
            if (!offer.FirstOathReward) return;

            if (!offer.OathRelation)
            {
                ChangeRelationAction.ApplyPlayerRelation(kingdom.Leader, rewards.RelationRewardWithLeader);
                offer.OathRelation = true;
            }
            if (!offer.OathEquipment)
            {
                InventoryScreenHelper.OpenScreenAsReceiveItems(rewards.GetEquipmentRewardsForJoiningKingdom(kingdom),
                    new TextObject("{=exbSCGzi}Reward Items"));
                offer.OathEquipment = true;
            }
            if (!offer.OathTroops)
            {
                PartyScreenHelper.OpenScreenAsReceiveTroops(rewards.GetTroopRewardsForJoiningKingdom(kingdom),
                    new TextObject("{=tKW8m6bZ}Reward Troops"));
                offer.OathTroops = true;
            }
            VassalRewardFlag.SetValue(OathOwner, true);
        }

        private static bool CaptureMercenary(Kingdom __0) => Capture(ReignRulerRecruitment.Mercenary, __0);
        private static bool CaptureVassal(Kingdom __0) => Capture(ReignRulerRecruitment.Vassal, __0);
        private static bool Capture(string action, Kingdom kingdom)
        {
            try { return ReignRelationshipCampaignBehavior.Instance?.CaptureRulerInvitation(action, kingdom) != true; }
            catch (Exception ex)
            {
                ReignLog.Warn("Could not capture native ruler recruitment invitation: " + ex.Message);
                return true;
            }
        }

        private static void FilterOccupiedMercenarySlot(ref bool __result)
        {
            if (__result && ReignRelationshipCampaignBehavior.Instance?.OwnsRulerInvitation(ReignRulerRecruitment.Mercenary, null) == true)
                __result = false;
        }

        private static void FilterVassal(Kingdom __0, ref bool __result)
        {
            if (__result && ReignRelationshipCampaignBehavior.Instance?.OwnsRulerInvitation(ReignRulerRecruitment.Vassal, __0) == true)
                __result = false;
        }
    }
}
