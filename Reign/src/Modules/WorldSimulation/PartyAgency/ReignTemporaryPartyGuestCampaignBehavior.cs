using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Client.Campaign;
using Reign.Client.UI;
using Reign.Client.World;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using static Reign.Client.WorldSimulation.World.ReignWorldParsing;
using Reign.Client.Characters.Campaign;
using Reign.Client.Dialogue.Runtime;
using Reign.Client.Dialogue.UI;
using Reign.Client.PartyAgency;
using Reign.Client.Platform.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.WorldSimulation.Rulers;
using Reign.Client.WorldSimulation.Runtime;
using Reign.Client.WorldSimulation.World;

namespace Reign.Client.WorldSimulation.PartyAgency
{
    public sealed partial class ReignTemporaryPartyGuestCampaignBehavior : CampaignBehaviorBase
    {
        public const float OpenEndedReviewDays = 30f;
        public const float MaximumFixedTermDays = (float)ReignCalendarService.DaysPerYear;
        public const float MinimumFixedTermDays = 1f;
        public const float MinimumReturnHours = 1f;
        public const float MaximumReturnHours = 12f;
        internal static readonly PartyRole[] GuestPartyRoles =
        {
            PartyRole.Scout, PartyRole.Surgeon, PartyRole.Engineer, PartyRole.Quartermaster,
            PartyRole.FirstMate, PartyRole.Navigator
        };

        private List<ReignTemporaryPartyGuestRecord> _records = new List<ReignTemporaryPartyGuestRecord>();
        private bool _reviewInquiryOpen;
        private string _reviewHeroStringId = string.Empty;
        private string _reviewAgreementId = string.Empty;
        private string _reviewInquirySessionId = string.Empty;
        private bool _ownsReviewTimeLock;
        private TaleWorlds.CampaignSystem.Campaign _reviewTimeLockCampaign;
        private MapEvent _guestPlayerBattle;
        private readonly Dictionary<string, ReignGuestReviewSession> _reviewCloseResolutions =
            new Dictionary<string, ReignGuestReviewSession>(StringComparer.OrdinalIgnoreCase);

        public static ReignTemporaryPartyGuestCampaignBehavior Instance => ReignServices.TemporaryPartyGuest;

        public IReadOnlyList<ReignTemporaryPartyGuestRecord> Records =>
            (_records ?? new List<ReignTemporaryPartyGuestRecord>()).Where(x => x != null).ToList();

        public override void RegisterEvents()
        {
            ReignServices.TemporaryPartyGuest = this;
            CampaignEvents.OnGameLoadFinishedEvent.AddNonSerializedListener(this, OnGameLoadFinished);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, OnHourlyTick);
            CampaignEvents.MapEventStarted.AddNonSerializedListener(this, OnMapEventStarted);
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
            CampaignEvents.MobilePartyDestroyed.AddNonSerializedListener(this, OnMobilePartyDestroyed);
            CampaignEvents.CanHeroEquipmentBeChangedEvent.AddNonSerializedListener(this, OnCanHeroEquipmentBeChanged);
            CampaignEvents.OnPartySizeChangedEvent.AddNonSerializedListener(this, OnGuestPartySizeChanged);
            CampaignEvents.HeroPrisonerTaken.AddNonSerializedListener(this, (captor, hero) => OnGuestUnavailableForRole(hero));
            CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, (hero, killer, detail, show) => OnGuestUnavailableForRole(hero));
        }

        public override void SyncData(IDataStore dataStore)
        {
            dataStore.SyncData("_reign_temporary_party_guests_v1", ref _records);
            if (_records == null) _records = new List<ReignTemporaryPartyGuestRecord>();
        }

        public bool IsProtectedCamp(MobileParty party)
        {
            if (party == null || string.IsNullOrWhiteSpace(party.StringId)) return false;
            if (ReignServices.NpcLives?.IsSummonsCamp(party) == true) return true;
            return (_records ?? new List<ReignTemporaryPartyGuestRecord>()).Any(record =>
                record != null
                && record.IsLive
                && record.Phase != ReignTemporaryGuestPhase.Completed
                && string.Equals(record.SourcePartyStringId, party.StringId, StringComparison.OrdinalIgnoreCase));
        }

        internal bool ReservesGuestService(Hero hero)
        {
            if (hero?.IsAlive != true || hero.IsPrisoner) return false;
            // Temporary absences and agreed return travel can leave the guest partyless.
            // The agreement owns that interval until its return or release is complete.
            return FindLiveRecord(hero.StringId)?.Phase is ReignTemporaryGuestPhase.Active
                or ReignTemporaryGuestPhase.ReviewDue
                or ReignTemporaryGuestPhase.HostileBanishmentPending
                or ReignTemporaryGuestPhase.Departing
                or ReignTemporaryGuestPhase.Returning;
        }

        public bool IsGuestClanLeaderInMainParty(Clan clan)
        {
            Hero leader = clan?.Leader;
            if (leader == null || leader.PartyBelongedTo != MobileParty.MainParty) return false;
            return FindLiveRecord(leader.StringId) != null;
        }

        public bool IsTemporaryGuestEquipmentLocked(Hero hero)
        {
            return hero != null
                && hero.PartyBelongedTo == MobileParty.MainParty
                && FindLiveRecord(hero.StringId) != null;
        }

        private void OnCanHeroEquipmentBeChanged(Hero hero, ref bool canBeChanged)
        {
            if (IsTemporaryGuestEquipmentLocked(hero)) canBeChanged = false;
        }

        internal bool IsTemporaryGuestRoleCandidate(Hero hero)
        {
            if (hero == null || !hero.IsAlive || hero.IsPrisoner || hero.IsChild
                || hero.PartyBelongedTo != MobileParty.MainParty || MobileParty.MainParty == null
                || MobileParty.MainParty.MemberRoster.GetTroopCount(hero.CharacterObject) != 1) return false;
            var record = FindLiveRecord(hero.StringId);
            return record != null && (record.Phase == ReignTemporaryGuestPhase.Active || record.Phase == ReignTemporaryGuestPhase.ReviewDue)
                && !record.TemporarilyExcludedFromBattle;
        }

        internal IEnumerable<Hero> TemporaryGuestRoleCandidates()
        {
            return Records.Where(record => record.IsLive).Select(record => FindHero(record.HeroStringId))
                .Where(IsTemporaryGuestRoleCandidate);
        }

        internal bool RequiresGuestRoleAdmission(Hero hero) => hero != null && hero.Clan != Clan.PlayerClan
            && hero.CompanionOf != Clan.PlayerClan && _records.Any(record => record != null
                && record.Phase != ReignTemporaryGuestPhase.AwaitingStart && record.HeroStringId == hero.StringId);

        private void OnGuestPartySizeChanged(PartyBase party)
        {
            if (party == MobileParty.MainParty?.Party) ReconcileGuestRoles();
        }

        private void OnGuestUnavailableForRole(Hero hero)
        {
            if (RequiresGuestRoleAdmission(hero) || FindLiveRecord(hero?.StringId) != null)
                MobileParty.MainParty?.RemoveAllPartyRolesOfHero(hero);
        }

        private void ReconcileGuestRoles()
        {
            var party = MobileParty.MainParty;
            if (party == null) return;
            foreach (Hero hero in GuestPartyRoles.Select(party.GetRoleHolder).Where(RequiresGuestRoleAdmission).Distinct())
            {
                var record = FindLiveRecord(hero.StringId);
                if (record?.TemporarilyExcludedFromBattle == true && hero.IsAlive && !hero.IsPrisoner) continue;
                if (record == null || record.Phase == ReignTemporaryGuestPhase.Returning
                    || !hero.IsAlive || hero.IsPrisoner || hero.PartyBelongedTo != party
                    || party.MemberRoster.GetTroopCount(hero.CharacterObject) != 1)
                    party.RemoveAllPartyRolesOfHero(hero);
            }
        }

        public ReignActionResult AcceptGuest(ReignWorldActionRecord action, Hero hero)
        {
            ReignTemporaryPartyGuestRecord pending = FindLiveRecord(hero?.StringId);
            JObject terms = ParseTerms(action.TermsJson);
            if (pending?.Phase == ReignTemporaryGuestPhase.AwaitingStart && ReadBool(terms, "startNow", false))
            {
                JObject agreed = ParseTerms(pending.PendingTermsJson);
                agreed.Merge(terms, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
                agreed["deferStart"] = false;
                terms = agreed;
                action.TermsJson = agreed.ToString(Newtonsoft.Json.Formatting.None);
            }
            if (!ValidateAcceptAction(action, hero, out string reason))
                return ReignActionResult.ValidationFailed(reason);

            float now = CurrentDay();
            ReignTemporaryGuestTermKind termKind = ParseTermKind(terms);
            float fixedDays = termKind == ReignTemporaryGuestTermKind.Fixed
                ? ReadFloat(terms, "durationDays", 0f)
                : 0f;
            string purpose = CleanPurpose(ReadString(terms, "purpose", action.Reason));
            bool armyExitAccepted = ReadBool(terms, "armyExitAccepted", false);
            MobileParty priorParty = hero.IsPrisoner ? null : hero.PartyBelongedTo;
            PartyBase priorCustody = hero.IsPrisoner ? hero.PartyBelongedToAsPrisoner : null;
            bool agreedFormerPrisoner = hero.IsReleased && ReignServices.RescueConversation?.GuestInvitation(hero.StringId) == true;
            Settlement priorSettlement = hero.CurrentSettlement;
            Town priorGovernorship = hero.GovernorOf;
            int residentPayment = 0;
            MobileParty sourceParty = priorParty != null && priorParty.LeaderHero == hero
                ? priorParty
                : null;

            ReignTemporaryPartyGuestRecord record = new ReignTemporaryPartyGuestRecord
            {
                HeroStringId = hero.StringId,
                OriginalClanStringId = hero.Clan?.StringId ?? string.Empty,
                OriginalKingdomStringId = hero.Clan?.Kingdom?.StringId ?? string.Empty,
                OriginalCompanionClanStringId = hero.CompanionOf?.StringId ?? string.Empty,
                SourcePartyStringId = sourceParty?.StringId ?? string.Empty,
                Purpose = purpose,
                TermKind = termKind,
                StartedDay = now,
                FixedTermDays = fixedDays,
                ReviewDueDay = now + (termKind == ReignTemporaryGuestTermKind.Fixed ? fixedDays : OpenEndedReviewDays),
                Phase = ReignTemporaryGuestPhase.Active,
                ArmyExitAccepted = armyExitAccepted,
                LastStateChangeDay = now
            };
            if (pending?.Phase == ReignTemporaryGuestPhase.AwaitingStart) record.AgreementId = pending.AgreementId;
            SetGuestWageTerms(record, terms, hero, now);
            if (ReadBool(terms, "deferStart", false))
            {
                record.Phase = ReignTemporaryGuestPhase.AwaitingStart;
                record.SourcePartyStringId = string.Empty;
                record.PendingTermsJson = terms.ToString(Newtonsoft.Json.Formatting.None);
                if (pending != null) _records.Remove(pending);
                _records.Add(record);
                return ReignActionResult.Done(hero.Name + " agreed to the future service; party membership has not changed.")
                    .WithResultCode("temporary_guest_agreement_awaiting_start")
                    .WithEffect("temporary_guest_service_agreed", "hero", hero.StringId, hero.Name.ToString(),
                        "agreementId=" + record.AgreementId + ";start=awaiting_explicit_departure");
            }

            try
            {
                // Accepting service includes stepping down, even in another kingdom.
                // Deferred agreements leave the assignment intact until departure starts.
                if (priorGovernorship != null)
                {
                    ChangeGovernorAction.RemoveGovernorOf(hero);
                    if (hero.GovernorOf != null || priorGovernorship.Governor == hero)
                        throw new InvalidOperationException("Bannerlord did not relinquish the consenting noble's governorship.");
                }

                if (priorParty?.Army != null)
                {
                    if (priorParty.Army.LeaderParty == priorParty)
                        DisbandArmyAction.ApplyByUnknownReason(priorParty.Army);
                    else
                        priorParty.Army = null;
                }

                if (sourceParty != null)
                {
                    if (sourceParty.CurrentSettlement != null)
                        LeaveSettlementAction.ApplyForParty(sourceParty);
                    CaptureAndProtectCamp(record, sourceParty, hero);
                }

                if (!hero.IsLord)
                {
                    var residents = ReignServices.EncounteredResidents
                        ?? throw new InvalidOperationException("The civilian departure service is unavailable.");
                    residents.RegisterCivilianDeparture(hero);
                    if (hero.IsNotable && !ReignRecruitedNotableCampaignBehavior.ClearDepartingNotableRole(hero))
                        throw new InvalidOperationException("The notable's businesses must be relinquished before joining your party.");
                    hero.SetNewOccupation(Occupation.Special);
                }
                // Release immediately before transfer, after consent and departure setup.
                // Native release events cannot be undone by restoring custody on failure.
                if (priorCustody != null)
                {
                    if (!CanReleasePrisonerForGuest(hero))
                        throw new InvalidOperationException("The prisoner is no longer in player-controlled custody.");
                    EndCaptivityAction.ApplyByReleasedByChoice(hero, Hero.MainHero);
                    if (hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null
                        || priorCustody.PrisonRoster.GetTroopCount(hero.CharacterObject) != 0)
                        throw new InvalidOperationException("Bannerlord did not release the consenting prisoner.");
                }
                // Both a native release now and a separately agreed earlier release can leave Released state.
                bool activateReleasedGuest = priorCustody != null || agreedFormerPrisoner;
                if (activateReleasedGuest) hero.ChangeState(Hero.CharacterStates.Active);
                AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, false);
                if (hero.IsPrisoner || (activateReleasedGuest && !hero.IsActive) || hero.PartyBelongedTo != MobileParty.MainParty
                    || MobileParty.MainParty.MemberRoster.GetTroopCount(hero.CharacterObject) != 1)
                    throw new InvalidOperationException("Bannerlord did not add the consenting noble to the player party.");
                if (!IdentityMatches(record, hero))
                    throw new InvalidOperationException("The native party transfer changed a permanent noble affiliation.");

                ReignServices.TavernHouse?.CompleteTemporaryDeparture(hero);
                if (pending != null) _records.Remove(pending);
                _records.Add(record);
                if (ReignServices.EncounteredResidents?.Find(hero) != null)
                {
                    int payment = terms.Value<int?>("agreedGold") ?? 0;
                    if (payment > 0)
                    {
                        GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, hero, payment, true);
                        residentPayment = payment;
                    }
                    ReignServices.EncounteredResidents.DetachDepartingRole(hero);
                }
                InformationManager.DisplayMessage(new InformationMessage(
                    hero.Name + " has joined your party temporarily for: " + purpose + "."));
                return ReignActionResult.Done(hero.Name + " joined the player party as a temporary guest.")
                    .WithEffect("temporary_party_guest_joined", "hero", hero.StringId, hero.Name.ToString(),
                        "agreementId=" + record.AgreementId + ";reviewDay=" + record.ReviewDueDay
                        + ";releasedFromCustody=" + (priorCustody != null)
                        + ";relinquishedGovernorship=" + (priorGovernorship?.Settlement.StringId ?? string.Empty))
                    .WithChangedEntity("hero", hero.StringId, hero.Name.ToString(), "party_membership_changed");
            }
            catch (Exception ex)
            {
                _records.Remove(record);
                if (pending != null && !_records.Contains(pending)) _records.Add(pending);
                if (residentPayment > 0)
                    GiveGoldAction.ApplyBetweenCharacters(hero, Hero.MainHero, residentPayment, true);
                if (hero.PartyBelongedTo == MobileParty.MainParty)
                    MobileParty.MainParty.MemberRoster.AddToCounts(hero.CharacterObject, -1);
                string custodyFailure = string.Empty;
                if (priorCustody != null && hero.IsAlive)
                {
                    try
                    {
                        if (!hero.IsPrisoner) TakePrisonerAction.Apply(priorCustody, hero);
                        if (!hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != priorCustody
                            || priorCustody.PrisonRoster.GetTroopCount(hero.CharacterObject) != 1)
                            custodyFailure = "Custody restoration requires attention.";
                    }
                    catch (Exception restoreError)
                    {
                        custodyFailure = "Custody restoration failed: " + restoreError.Message;
                    }
                }
                else if (priorParty != null && priorParty.IsActive && hero.IsAlive && !hero.IsPrisoner)
                {
                    if (sourceParty == priorParty)
                        TeleportHeroAction.ApplyImmediateTeleportToPartyAsPartyLeader(hero, priorParty);
                    else
                        AddHeroToPartyAction.Apply(hero, priorParty, false);
                }
                else if (priorSettlement != null && hero.IsAlive && !hero.IsPrisoner)
                    EnterSettlementAction.ApplyForCharacterOnly(hero, priorSettlement);
                if (agreedFormerPrisoner && hero.IsAlive && !hero.IsPrisoner && hero.PartyBelongedTo == null && !hero.IsReleased)
                    hero.ChangeState(Hero.CharacterStates.Released);
                ReleaseCamp(record, false);
                if (priorGovernorship != null && priorGovernorship.Governor == null && hero.GovernorOf == null && !hero.IsPrisoner)
                    ChangeGovernorAction.Apply(priorGovernorship, hero);
                if (!string.IsNullOrEmpty(custodyFailure))
                    return ReignActionResult.FailTerminal(ex.Message + " " + custodyFailure,
                        "temporary_guest_custody_restore_failed", "native_party_transfer");
                return ReignActionResult.FailTerminal(ex.Message, "temporary_guest_join_failed", "native_party_transfer");
            }
        }

        public bool ValidateAction(ReignWorldActionRecord action, Hero hero, out string reason, bool proposal = false)
        {
            if (action?.Type == ReignWorldActionType.RegularAcceptTemporaryPartyGuest)
                return ValidateAcceptAction(action, hero, out reason, proposal);
            reason = string.Empty;
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(hero?.StringId);
            if (record == null || hero == null)
            {
                reason = "This action requires an active temporary noble guest agreement.";
                return false;
            }
            if (action.Type == ReignWorldActionType.RegularEndTemporaryPartyGuest
                && !ValidateDepartureTarget(record, ParseTerms(action.TermsJson), out reason)) return false;
            if (action.Type == ReignWorldActionType.RegularRenewTemporaryPartyGuest)
            {
                JObject terms = ParseTerms(action.TermsJson);
                if (!ValidateRenewalTarget(record, terms, out reason)) return false;
                if (!ValidateGuestWageTerms(terms, hero, out reason)) return false;
                if (hero.PartyBelongedTo != MobileParty.MainParty)
                {
                    reason = "Only a guest who is still in the player party can renew the agreement.";
                    return false;
                }
                if (!proposal && !ReignActionValidator.HasOperatorAuthorization(action) && !ReadBool(terms, "consentConfirmed", false))
                {
                    reason = "Renewal requires fresh, explicit NPC consent.";
                    return false;
                }
                ReignTemporaryGuestTermKind kind = ParseTermKind(terms);
                float days = ReadFloat(terms, "durationDays", 0f);
                if (kind == ReignTemporaryGuestTermKind.Fixed
                    && (float.IsNaN(days) || float.IsInfinity(days) || days < MinimumFixedTermDays || days > MaximumFixedTermDays))
                {
                    reason = "A fixed guest agreement must last from 1 through 126 campaign days, preserving fractional seasons.";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(CleanPurpose(ReadString(terms, "purpose", record.Purpose))))
                {
                    reason = "A temporary guest agreement requires a narrative purpose.";
                    return false;
                }
            }
            if (action.Type == ReignWorldActionType.RegularAcknowledgeOwnFactionCombatRisk)
            {
                if (string.IsNullOrWhiteSpace(record.HostileFactionStringId)
                    || (!proposal && !ReignActionValidator.HasOperatorAuthorization(action) && !ReadBool(ParseTerms(action.TermsJson), "consentConfirmed", false)))
                {
                    reason = "The guest must explicitly accept an active own-faction combat warning.";
                    return false;
                }
            }
            return true;
        }

        public ReignActionResult RenewGuest(ReignWorldActionRecord action, Hero hero)
        {
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(hero?.StringId);
            if (record == null || hero?.PartyBelongedTo != MobileParty.MainParty)
                return ReignActionResult.ValidationFailed("RenewTemporaryPartyGuest requires an active guest in the player party.");
            JObject terms = ParseTerms(action.TermsJson);
            if (!ValidateRenewalTarget(record, terms, out string targetFailure))
                return ReignActionResult.ValidationFailed(targetFailure);
            if (!ReignActionValidator.HasOperatorAuthorization(action) && !ReadBool(terms, "consentConfirmed", false))
                return ReignActionResult.ValidationFailed("The noble must explicitly consent to the renewed temporary-party agreement.");
            if (!string.IsNullOrWhiteSpace(record.HostileFactionStringId)
                && !record.HostilityWarningAcknowledged)
                return ReignActionResult.ValidationFailed("The own-faction combat warning must be acknowledged before this guest can remain.");

            ReignTemporaryGuestTermKind kind = ParseTermKind(terms);
            float days = kind == ReignTemporaryGuestTermKind.Fixed
                ? ReadFloat(terms, "durationDays", 0f)
                : 0f;
            if (kind == ReignTemporaryGuestTermKind.Fixed
                && (float.IsNaN(days) || float.IsInfinity(days) || days < MinimumFixedTermDays || days > MaximumFixedTermDays))
                return ReignActionResult.ValidationFailed("A fixed guest agreement must last from 1 through 126 campaign days, preserving fractional seasons.");
            string purpose = CleanPurpose(ReadString(terms, "purpose", record.Purpose));
            if (string.IsNullOrWhiteSpace(purpose))
                return ReignActionResult.ValidationFailed("A temporary guest agreement requires a narrative purpose.");

            float now = CurrentDay();
            if (!ValidateGuestWageTerms(terms, hero, out string wageFailure))
                return ReignActionResult.ValidationFailed(wageFailure);
            PayGuestWages(record, hero, now);
            if (record.WageArrearsGold > 0)
                return ReignActionResult.ValidationFailed("Outstanding agreed wages must be settled before renewing paid service.");
            if (terms["wageGold"] != null && (record.WageGold != terms.Value<int>("wageGold")
                || record.WagePeriodDays != ReadFloat(terms, "wagePeriodDays", 0f)
                || record.WageRecipientHeroStringId != GuestWageRecipient(terms, hero)?.StringId))
                SetGuestWageTerms(record, terms, hero, now);
            record.Purpose = purpose;
            record.TermKind = kind;
            record.FixedTermDays = days;
            record.ReviewDueDay = now + (kind == ReignTemporaryGuestTermKind.Fixed ? days : OpenEndedReviewDays);
            record.AgreementRevision++;
            record.Phase = ReignTemporaryGuestPhase.Active;
            record.LastReviewReason = string.Empty;
            record.LastStateChangeDay = now;
            _reviewCloseResolutions.Remove(hero.StringId);
            return ReignActionResult.Done(hero.Name + " renewed the temporary party agreement.")
                .WithEffect("temporary_party_guest_renewed", "hero", hero.StringId, hero.Name.ToString(),
                    "agreementId=" + record.AgreementId + ";reviewDay=" + record.ReviewDueDay);
        }

        public ReignActionResult EndGuest(ReignWorldActionRecord action, Hero hero)
        {
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(hero?.StringId);
            if (record == null)
                return ReignActionResult.ValidationFailed("EndTemporaryPartyGuest requires an active temporary guest.");
            if (!ValidateDepartureTarget(record, ParseTerms(action.TermsJson), out string targetFailure))
                return ReignActionResult.ValidationFailed(targetFailure);
            if (record.Phase == ReignTemporaryGuestPhase.AwaitingStart)
            {
                record.Phase = ReignTemporaryGuestPhase.Completed;
                record.LastStateChangeDay = CurrentDay();
                return ReignActionResult.Done(hero.Name + " ended the pending service agreement.")
                    .WithEffect("temporary_guest_service_cancelled", "hero", hero.StringId, hero.Name.ToString(), "party_membership=unchanged");
            }
            record.WageAccrualEndDay = CurrentDay();
            PayGuestWages(record, hero, CurrentDay());
            record.Phase = ReignTemporaryGuestPhase.Departing;
            record.LastReviewReason = ReadString(ParseTerms(action.TermsJson), "departureReason", action.Reason);
            record.LastStateChangeDay = CurrentDay();
            if (!ReignPartyChatScreenManager.IsOpen) BeginDeparture(record);
            return ReignActionResult.Done(hero.Name + " ended the temporary party agreement.")
                .WithEffect("temporary_party_guest_departing", "hero", hero.StringId, hero.Name.ToString(),
                    "agreementId=" + record.AgreementId);
        }

        public ReignActionResult AcknowledgeOwnFactionRisk(ReignWorldActionRecord action, Hero hero)
        {
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(hero?.StringId);
            if (record == null || string.IsNullOrWhiteSpace(record.HostileFactionStringId))
                return ReignActionResult.ValidationFailed("There is no active own-faction combat warning for this guest.");
            if (!ReignActionValidator.HasOperatorAuthorization(action) && !ReadBool(ParseTerms(action.TermsJson), "consentConfirmed", false))
                return ReignActionResult.ValidationFailed("The guest must explicitly acknowledge the banishment risk.");

            record.HostilityWarningAcknowledged = true;
            record.LastStateChangeDay = CurrentDay();
            if (record.ReviewDueDay > CurrentDay())
            {
                record.Phase = ReignTemporaryGuestPhase.Active;
                record.LastReviewReason = string.Empty;
            }
            return ReignActionResult.Done(hero.Name + " explicitly accepted the own-faction combat risk.")
                .WithEffect("temporary_party_guest_hostility_warning_acknowledged", "hero", hero.StringId,
                    hero.Name.ToString(), "factionId=" + record.HostileFactionStringId);
        }

        public bool ValidateAcceptAction(ReignWorldActionRecord action, Hero hero, out string reason, bool proposal = false)
        {
            reason = string.Empty;
            JObject terms = ParseTerms(action?.TermsJson);
            bool resident = hero != null && !hero.IsLord;
            bool releasablePrisoner = CanReleasePrisonerForGuest(hero);
            if (hero != null && ReignServices.RescueConversation?.GuestInvitation(hero.StringId) == true
                && (ParseTermKind(terms) != ReignTemporaryGuestTermKind.Fixed
                    || ReadFloat(terms, "durationDays", 0f) != Reign.Core.Contracts.Actions.ReignNegotiatedRelease.GuestDays
                    || ReadBool(terms, "deferStart", false)))
            {
                reason = "An invitation following an agreed release lasts fifteen days from joining, then comes up for review.";
                return false;
            }
            if (resident && (ReignServices.EncounteredResidents == null
                || !ReignServices.EncounteredResidents.ValidateDeparture(hero, out reason, releaseIntoGuestService: true))) return false;
            if (hero == null || hero == Hero.MainHero || hero.CompanionOf != null
                || !ReignConversationEligibility.IsAdultLivingNpc(hero))
            {
                reason = "A temporary guest must be a living, adult noble or known civilian.";
                return false;
            }
            if (hero.IsPrisoner && !releasablePrisoner)
            {
                reason = "A prisoner must be in your party or a dungeon owned by your clan to be released into temporary service.";
                return false;
            }
            if (hero.IsPrisoner && ReignRulerCampaignBehavior.BlocksRelease(hero))
            {
                reason = "A ruler sentenced to execution cannot be released into temporary service.";
                return false;
            }
            if (!resident && (hero.Clan == null || hero.Clan == Clan.PlayerClan))
            {
                reason = "Temporary noble guests must retain membership in a different clan.";
                return false;
            }
            ReignTemporaryPartyGuestRecord existing = FindLiveRecord(hero.StringId);
            if (existing != null && !(existing.Phase == ReignTemporaryGuestPhase.AwaitingStart
                && (ReadBool(terms, "startNow", false) || ReadBool(terms, "deferStart", false))))
            {
                reason = "This noble already has an active temporary-party agreement.";
                return false;
            }
            MobileParty party = hero.PartyBelongedTo;
            PartyBase custody = hero.IsPrisoner ? hero.PartyBelongedToAsPrisoner : null;
            if (custody != null && (custody.MapEvent != null
                || custody.MobileParty?.IsCurrentlyUsedByAQuest == true
                || custody.MobileParty?.SiegeEvent != null || custody.MobileParty?.BesiegerCamp != null
                || custody.Settlement?.IsUnderSiege == true))
            {
                reason = "A prisoner cannot enter temporary service during a battle, siege or quest-bound transfer.";
                return false;
            }
            if (party?.IsCurrentlyUsedByAQuest == true)
            {
                reason = "A noble whose party is required by an active quest cannot become a temporary guest.";
                return false;
            }
            if (party != null && (party.MapEvent != null || party.SiegeEvent != null || party.BesiegerCamp != null))
            {
                reason = "The noble cannot leave a party that is in battle or committed to a siege.";
                return false;
            }
            if (!ValidateGuestWageTerms(terms, hero, out reason)) return false;
            if (resident && (terms["agreedGold"] != null && (terms["agreedGold"].Type != JTokenType.Integer
                || terms.Value<long>("agreedGold") < 0 || terms.Value<long>("agreedGold") > Hero.MainHero.Gold)))
            {
                reason = "The exact agreed guest payment must be nonnegative and affordable.";
                return false;
            }
            if (!proposal && !ReignActionValidator.HasOperatorAuthorization(action) && !ReadBool(terms, "consentConfirmed", false))
            {
                reason = "The noble must explicitly consent to the temporary-party agreement.";
                return false;
            }
            string purpose = CleanPurpose(ReadString(terms, "purpose", action?.Reason));
            if (string.IsNullOrWhiteSpace(purpose))
            {
                reason = "A temporary-party agreement requires a narrative purpose.";
                return false;
            }
            ReignTemporaryGuestTermKind kind = ParseTermKind(terms);
            float days = ReadFloat(terms, "durationDays", 0f);
            if (kind == ReignTemporaryGuestTermKind.Fixed
                && (float.IsNaN(days) || float.IsInfinity(days) || days < MinimumFixedTermDays || days > MaximumFixedTermDays))
            {
                reason = "A fixed guest agreement must last from 1 through 126 campaign days, preserving fractional seasons.";
                return false;
            }
            if (party?.Army != null && !ReadBool(terms, "armyExitAccepted", false))
            {
                reason = "Leaving an army must be accepted as a separate part of the agreement.";
                return false;
            }
            if (!IsInPerson(hero))
            {
                reason = "Initial temporary-party invitations must be made in person.";
                return false;
            }
            return true;
        }

        public void ApplicationTick()
        {
            if (TaleWorlds.CampaignSystem.Campaign.Current == null || MobileParty.MainParty == null)
            {
                ReleaseReviewTimeLock();
                _reviewCloseResolutions.Clear();
                return;
            }
            if (_reviewInquiryOpen && !IsCurrentReview(FindLiveRecord(_reviewHeroStringId), FindHero(_reviewHeroStringId), _reviewAgreementId))
            {
                InformationManager.HideInquiry();
                ClearReviewInquiry();
            }
            PromotePastDueReviews();
            ResolveClosedReviews();
            TryShowDueReview();
            RefreshReviewTimeLock();
        }

        private void PromotePastDueReviews()
        {
            float now = CurrentDay();
            foreach (ReignTemporaryPartyGuestRecord record in Records
                .Where(x => x.Phase == ReignTemporaryGuestPhase.Active
                    && now >= x.ReviewDueDay).ToList())
            {
                Hero hero = FindHero(record.HeroStringId);
                if (hero == null || hero.IsDead || hero.IsPrisoner) continue;
                if (hero.PartyBelongedTo != MobileParty.MainParty
                    && !record.TemporarilyExcludedFromBattle) continue;
                record.Phase = ReignTemporaryGuestPhase.ReviewDue;
                record.LastReviewReason = record.TermKind == ReignTemporaryGuestTermKind.Fixed
                    ? "The agreed fixed term has ended."
                    : "The five-day open-ended review is due.";
                record.LastStateChangeDay = now;
            }
        }

        public JObject BuildConversationContext(Hero hero)
        {
            if (hero == null || TaleWorlds.CampaignSystem.Campaign.Current == null) return new JObject();
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(hero.StringId)
                ?? Records.LastOrDefault(x => string.Equals(x.HeroStringId, hero.StringId, StringComparison.OrdinalIgnoreCase));
            if (record == null) return new JObject();
            JObject reviewAction = ReviewActionReceipt(record);
            return new JObject
            {
                ["schema"] = "reign-temporary-guest-dialogue-v1",
                ["enabled"] = true,
                ["heroId"] = hero.StringId,
                ["agreementId"] = record.AgreementId,
                ["agreementRevision"] = record.AgreementRevision,
                ["purpose"] = record.Purpose,
                ["termKind"] = record.TermKind.ToString(),
                ["phase"] = record.Phase.ToString(),
                ["startedDay"] = record.StartedDay,
                ["wageGold"] = record.WageGold,
                ["wagePeriodDays"] = record.WagePeriodDays,
                ["wageRecipientHeroId"] = record.WageRecipientHeroStringId ?? string.Empty,
                ["wageNextDueDay"] = record.WageNextDueDay,
                ["wageArrearsGold"] = record.WageArrearsGold,
                ["pendingTerms"] = record.Phase == ReignTemporaryGuestPhase.AwaitingStart ? ParseTerms(record.PendingTermsJson) : null,
                ["reviewDueDay"] = record.ReviewDueDay,
                ["reviewActionStatus"] = reviewAction.Value<string>("status"),
                ["reviewActionMessage"] = reviewAction.Value<string>("message"),
                ["returnDueDay"] = record.ReturnDueDay,
                ["returnSettlementId"] = record.ReturnSettlementStringId,
                ["inMainParty"] = MobileParty.MainParty != null && hero.PartyBelongedTo == MobileParty.MainParty,
                ["temporarilyExcludedFromBattle"] = record.TemporarilyExcludedFromBattle,
                ["departureDeferredForChat"] = record.Phase == ReignTemporaryGuestPhase.Departing && ReignPartyChatScreenManager.IsOpen,
                ["observedWorldDay"] = CampaignTime.Now.ToDays
            };
        }

        public JObject BuildHarnessSnapshot()
        {
            JArray records = new JArray(Records.Select(record => new JObject
            {
                ["agreementId"] = record.AgreementId,
                ["agreementRevision"] = record.AgreementRevision,
                ["heroId"] = record.HeroStringId,
                ["sourcePartyId"] = record.SourcePartyStringId,
                ["purpose"] = record.Purpose,
                ["termKind"] = record.TermKind.ToString(),
                ["phase"] = record.Phase.ToString(),
                ["reviewDueDay"] = record.ReviewDueDay,
                ["returnDueDay"] = record.ReturnDueDay,
                ["hostilityWarningAcknowledged"] = record.HostilityWarningAcknowledged,
                ["temporarilyExcludedFromBattle"] = record.TemporarilyExcludedFromBattle,
                ["ownFactionCombatPending"] = record.OwnFactionCombatPending,
                ["returnSettlementId"] = record.ReturnSettlementStringId,
                ["originalClanId"] = record.OriginalClanStringId,
                ["originalKingdomId"] = record.OriginalKingdomStringId,
                ["originalCompanionClanId"] = record.OriginalCompanionClanStringId,
                ["identityPreserved"] = IdentityMatches(record, FindHero(record.HeroStringId)),
                ["campProtected"] = string.IsNullOrWhiteSpace(record.SourcePartyStringId)
                    || IsProtectedCamp(FindParty(record.SourcePartyStringId))
            }));
            return new JObject
            {
                ["ok"] = true,
                ["schema"] = "reign-party-agency-harness-v1",
                ["recordCount"] = records.Count,
                ["activeCount"] = Records.Count(record => record.IsLive),
                ["reviewDueCount"] = Records.Count(record => record.Phase == ReignTemporaryGuestPhase.ReviewDue),
                ["returningCount"] = Records.Count(record => record.Phase == ReignTemporaryGuestPhase.Returning),
                ["completedCount"] = Records.Count(record => record.Phase == ReignTemporaryGuestPhase.Completed),
                ["records"] = records,
                ["reviewInquiryOpen"] = _reviewInquiryOpen,
                ["reviewHeroId"] = _reviewHeroStringId,
                ["reviewAgreementId"] = _reviewAgreementId,
                ["reviewInquirySessionId"] = _reviewInquirySessionId,
                ["ownsReviewTimeLock"] = _ownsReviewTimeLock,
                ["reviewSessions"] = new JArray(_reviewCloseResolutions.Values.Select(session => new JObject
                {
                    ["sessionId"] = session.SessionId, ["heroId"] = session.HeroId,
                    ["agreementId"] = session.AgreementId, ["closed"] = session.ClosedUtc.HasValue,
                    ["providerPending"] = session.ProviderPending, ["providerFailed"] = session.ProviderFailed,
                    ["actionIds"] = new JArray(session.ActionIds)
                })),
                ["partyChatLifecycle"] = ReignPartyChatScreenManager.BuildLifecycleSnapshot(),
                ["policy"] = new JObject
                {
                    ["openEndedReviewDays"] = OpenEndedReviewDays,
                    ["fixedTermMinimumDays"] = MinimumFixedTermDays,
                    ["fixedTermMaximumDays"] = MaximumFixedTermDays,
                    ["minimumReturnHours"] = MinimumReturnHours,
                    ["maximumReturnHours"] = MaximumReturnHours
                }
            };
        }

        private void OnGameLoadFinished()
        {
            ReconcileGuestRoles();
            _reviewCloseResolutions.Clear();
            ClearReviewInquiry();
            ReleaseReviewTimeLock();
            foreach (ReignTemporaryPartyGuestRecord record in Records.Where(x => x.IsLive))
            {
                if (record.Phase == ReignTemporaryGuestPhase.AwaitingStart) continue;
                MobileParty camp = FindParty(record.SourcePartyStringId);
                if (camp != null && record.Phase != ReignTemporaryGuestPhase.Completed)
                    EnforceCampProtection(record, camp);
            }
        }

        private void OnHourlyTick()
        {
            ReconcileGuestRoles();
            float now = CurrentDay();
            foreach (ReignTemporaryPartyGuestRecord record in Records.Where(x => x.IsLive || x.WageArrearsGold > 0).ToList())
            {
                Hero hero = FindHero(record.HeroStringId);
                if (record.Phase == ReignTemporaryGuestPhase.Completed)
                {
                    if (hero?.IsAlive == true) PayGuestWages(record, hero, now);
                    continue;
                }
                if (record.Phase == ReignTemporaryGuestPhase.AwaitingStart)
                {
                    if (hero == null || hero.IsDead) record.Phase = ReignTemporaryGuestPhase.Completed;
                    continue;
                }
                MobileParty camp = FindParty(record.SourcePartyStringId);
                if (camp != null && record.Phase != ReignTemporaryGuestPhase.Completed)
                    EnforceCampProtection(record, camp);

                if (hero == null || hero.IsDead || hero.IsPrisoner)
                {
                    CompleteUnavailable(record);
                    continue;
                }
                if (record.Phase == ReignTemporaryGuestPhase.Returning && now >= record.ReturnDueDay)
                {
                    CompleteReturn(record, hero);
                    continue;
                }
                if (record.Phase == ReignTemporaryGuestPhase.Departing && !ReignPartyChatScreenManager.IsOpen)
                {
                    BeginDeparture(record);
                    continue;
                }
                if (record.Phase == ReignTemporaryGuestPhase.Active || record.Phase == ReignTemporaryGuestPhase.ReviewDue)
                    PayGuestWages(record, hero, now);
                if (record.Phase == ReignTemporaryGuestPhase.Active)
                {
                    // Personal leave/meeting attendance temporarily changes physical
                    // presence, never the guest's service agreement or protected camp.
                    bool personalAbsence = ReignServices.NpcLives?.IsAwayOnPersonalBusiness(hero.StringId) == true;
                    if (!personalAbsence && hero.PartyBelongedTo != MobileParty.MainParty && !record.TemporarilyExcludedFromBattle)
                    {
                        ReignLog.Warn("Temporary guest left the player roster with an active agreement: hero="
                            + hero.StringId + " party=" + (hero.PartyBelongedTo?.StringId ?? "none")
                            + " governorOf=" + (hero.GovernorOf?.Settlement?.StringId ?? "none") + ".");
                        CompleteUnavailable(record);
                        continue;
                    }
                    DetectHostilityReview(record, hero);
                    if (record.Phase == ReignTemporaryGuestPhase.Active && now >= record.ReviewDueDay)
                    {
                        record.Phase = ReignTemporaryGuestPhase.ReviewDue;
                        record.LastReviewReason = record.TermKind == ReignTemporaryGuestTermKind.Fixed
                            ? "The agreed fixed term has ended."
                            : "The five-day open-ended review is due.";
                        record.LastStateChangeDay = now;
                    }
                }
            }
        }

        private void DetectHostilityReview(ReignTemporaryPartyGuestRecord record, Hero hero)
        {
            IFaction originalFaction = ResolveOriginalFaction(record, hero);
            IFaction playerFaction = Hero.MainHero?.MapFaction;
            if (originalFaction == null || playerFaction == null
                || !originalFaction.IsAtWarWith(playerFaction)) return;
            if (record.HostilityWarningAcknowledged
                && string.Equals(record.HostileFactionStringId, originalFaction.StringId,
                    StringComparison.OrdinalIgnoreCase)) return;
            record.HostileFactionStringId = originalFaction.StringId;
            record.HostilityWarningAcknowledged = false;
            record.Phase = ReignTemporaryGuestPhase.ReviewDue;
            record.LastReviewReason = "Their faction is now hostile. Remaining requires explicit acceptance of banishment if they fight their own faction.";
            record.LastStateChangeDay = CurrentDay();
        }

        private void OnMapEventStarted(MapEvent mapEvent, PartyBase attacker, PartyBase defender)
        {
            if (mapEvent == null || !mapEvent.IsPlayerMapEvent) return;
            _guestPlayerBattle = mapEvent;
            BattleSideEnum opponent = mapEvent.PlayerSide.GetOppositeSide();
            foreach (ReignTemporaryPartyGuestRecord record in Records.Where(x => x.IsLive).ToList())
            {
                Hero hero = FindHero(record.HeroStringId);
                if (hero == null || hero.IsPrisoner || hero.IsWounded) continue;
                if (!OpponentContainsOriginalFaction(mapEvent, opponent, record)) continue;
                if (!record.HostilityWarningAcknowledged)
                {
                    if (hero.PartyBelongedTo == MobileParty.MainParty)
                    {
                        record.TemporarilyExcludedFromBattle = true;
                        MobileParty.MainParty.MemberRoster.AddToCounts(hero.CharacterObject, -1);
                    }
                    continue;
                }
                record.OwnFactionCombatPending = true;
                record.Phase = ReignTemporaryGuestPhase.HostileBanishmentPending;
                record.LastStateChangeDay = CurrentDay();
            }
        }

        private void OnMapEventEnded(MapEvent mapEvent)
        {
            if (mapEvent == null || (!ReferenceEquals(mapEvent, _guestPlayerBattle) && !mapEvent.IsPlayerMapEvent)) return;
            _guestPlayerBattle = null;
            foreach (ReignTemporaryPartyGuestRecord record in Records.Where(x => x.IsLive).ToList())
            {
                Hero hero = FindHero(record.HeroStringId);
                if (record.TemporarilyExcludedFromBattle)
                {
                    record.TemporarilyExcludedFromBattle = false;
                    if (hero != null && hero.IsAlive && !hero.IsPrisoner && hero.PartyBelongedTo == null)
                        AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, false);
                }
                ApplyVerifiedOwnFactionCombatResult(record, hero);
            }
            ReconcileGuestRoles();
        }

        internal bool ApplyVerifiedOwnFactionCombatResult(
            ReignTemporaryPartyGuestRecord record, Hero hero)
        {
            if (record == null || !record.OwnFactionCombatPending) return false;
            ApplyHostileBanishment(record, hero);
            return record.Phase == ReignTemporaryGuestPhase.Completed
                && hero?.Clan == Clan.PlayerClan;
        }

        private void ApplyHostileBanishment(ReignTemporaryPartyGuestRecord record, Hero hero)
        {
            record.OwnFactionCombatPending = false;
            if (hero == null || hero.IsDead || hero.IsPrisoner)
            {
                CompleteUnavailable(record);
                return;
            }
            Clan oldClan = hero.Clan;
            if (oldClan != null && oldClan != Clan.PlayerClan && oldClan.Leader == hero)
            {
                Hero successor = oldClan.GetHeirApparents()
                    .OrderByDescending(x => x.Value)
                    .ThenBy(x => x.Key?.StringId)
                    .Select(x => x.Key)
                    .FirstOrDefault(x => x != null && x != hero && x.IsAlive);
                if (successor == null)
                    successor = oldClan.Heroes.FirstOrDefault(x => x != null && x != hero && x.IsAlive && x.IsLord);
                if (successor != null)
                {
                    oldClan.SetLeader(successor);
                    CampaignEventDispatcher.Instance.OnClanLeaderChanged(hero, successor);
                }
            }
            if (oldClan?.Leader == hero)
            {
                CompleteUnavailable(record);
                InformationManager.DisplayMessage(new InformationMessage(
                    hero.Name + " cannot be transferred because their former clan has no valid successor."));
                return;
            }
            hero.Clan = Clan.PlayerClan;
            if (hero.PartyBelongedTo != MobileParty.MainParty)
                AddHeroToPartyAction.Apply(hero, MobileParty.MainParty, false);
            record.Phase = ReignTemporaryGuestPhase.Completed;
            record.LastStateChangeDay = CurrentDay();
            ReleaseCamp(record, true);
            InformationManager.DisplayMessage(new InformationMessage(
                hero.Name + " has been banished by their former faction and is now a member of your clan."));
        }

        private void OnMobilePartyDestroyed(MobileParty party, PartyBase destroyer)
        {
            if (party == null) return;
            foreach (ReignTemporaryPartyGuestRecord record in Records.Where(x => x.IsLive
                && string.Equals(x.SourcePartyStringId, party.StringId, StringComparison.OrdinalIgnoreCase)))
            {
                record.SourcePartyStringId = string.Empty;
            }
        }

        private void CaptureAndProtectCamp(ReignTemporaryPartyGuestRecord record, MobileParty party, Hero hero)
        {
            record.CampX = party.Position.X;
            record.CampY = party.Position.Y;
            record.CampIsOnLand = party.Position.IsOnLand;
            record.ProtectedCampMorale = party.Morale;
            record.ProtectedCampMoraleCaptured = true;
            record.SourcePartyHadCustomName = !TextObject.IsNullOrEmpty(party.Party.CustomName);
            record.SourcePartyOriginalName = party.Party.CustomName?.ToString() ?? string.Empty;
            EnforceCampProtection(record, party);
            party.Party.SetCustomName(new TextObject(hero.Name + "'s Waiting Camp"));
        }

        private void EnforceCampProtection(ReignTemporaryPartyGuestRecord record, MobileParty party)
        {
            if (party == null || !party.IsActive) return;
            if (!record.ProtectedCampMoraleCaptured)
            {
                record.ProtectedCampMorale = party.Morale;
                record.ProtectedCampMoraleCaptured = true;
            }
            ProtectWaitingCamp(party, new CampaignVec2(new Vec2(record.CampX, record.CampY), record.CampIsOnLand), record.ProtectedCampMorale);
        }

        internal static void ProtectWaitingCamp(MobileParty party, CampaignVec2 fixedPosition, float protectedMorale)
        {
            if (party == null || !party.IsActive) return;
            party.IsVisible = true;
            party.IsDisbanding = false;
            party.SetPartyUsedByQuest(true);
            party.Ai.SetDoNotMakeNewDecisions(true);
            party.SetMoveModeHold();
            party.IgnoreByOtherPartiesTill(CampaignTime.Never);
            float moraleDelta = protectedMorale - party.Morale;
            if (Math.Abs(moraleDelta) >= 0.001f)
                party.RecentEventsMorale += moraleDelta;
            if (party.Position != fixedPosition) party.Position = fixedPosition;
        }

        private void ReleaseCamp(ReignTemporaryPartyGuestRecord record, bool useNativeLeaderlessHandling)
        {
            MobileParty party = FindParty(record?.SourcePartyStringId);
            if (party == null) return;
            party.IgnoreByOtherPartiesTill(CampaignTime.Now);
            party.SetPartyUsedByQuest(false);
            party.Ai.SetDoNotMakeNewDecisions(false);
            party.IsDisbanding = false;
            if (record.SourcePartyHadCustomName && !string.IsNullOrWhiteSpace(record.SourcePartyOriginalName))
                party.Party.SetCustomName(new TextObject(record.SourcePartyOriginalName));
            else
                party.Party.SetCustomName(TextObject.GetEmpty());
            if (useNativeLeaderlessHandling && party.LeaderHero == null)
                DisbandPartyAction.StartDisband(party);
        }

        private void BeginDeparture(ReignTemporaryPartyGuestRecord record)
        {
            Hero hero = FindHero(record.HeroStringId);
            if (hero == null || hero.IsDead || hero.IsPrisoner)
            {
                CompleteUnavailable(record);
                return;
            }
            MobileParty destinationParty = FindParty(record.SourcePartyStringId);
            Settlement destinationSettlement = destinationParty == null ? FindSafeReturnSettlement(hero) : null;
            record.ReturnSettlementStringId = destinationSettlement?.StringId ?? string.Empty;
            float hours = CalculateReturnHours(MobileParty.MainParty?.Position,
                destinationParty?.Position ?? destinationSettlement?.GatePosition);
            record.ReturnDueDay = CurrentDay() + hours / CampaignTime.HoursInDay;
            record.Phase = ReignTemporaryGuestPhase.Returning;
            record.LastStateChangeDay = CurrentDay();
            OnGuestUnavailableForRole(hero);
            if (hero.PartyBelongedTo == MobileParty.MainParty)
                MobileParty.MainParty.MemberRoster.AddToCounts(hero.CharacterObject, -1);
            if (hero.CurrentSettlement != null) LeaveSettlementAction.ApplyForCharacterOnly(hero);
            hero.ChangeState(Hero.CharacterStates.Traveling);
            InformationManager.DisplayMessage(new InformationMessage(
                hero.Name + " has left your party and will arrive in about " + Math.Ceiling(hours) + " hours."));
        }

        private void CompleteReturn(ReignTemporaryPartyGuestRecord record, Hero hero)
        {
            MobileParty party = FindParty(record.SourcePartyStringId);
            if (party != null && party.IsActive)
            {
                TeleportHeroAction.ApplyImmediateTeleportToPartyAsPartyLeader(hero, party);
                ReleaseCamp(record, false);
            }
            else
            {
                Settlement settlement = FindSettlement(record.ReturnSettlementStringId) ?? FindSafeReturnSettlement(hero);
                if (settlement != null)
                    TeleportHeroAction.ApplyImmediateTeleportToSettlement(hero, settlement);
                else
                    hero.ChangeState(Hero.CharacterStates.Active);
            }
            record.Phase = ReignTemporaryGuestPhase.Completed;
            record.LastStateChangeDay = CurrentDay();
        }

        private void CompleteUnavailable(ReignTemporaryPartyGuestRecord record)
        {
            OnGuestUnavailableForRole(FindHero(record.HeroStringId));
            if (record.WageAccrualEndDay <= 0f) record.WageAccrualEndDay = CurrentDay();
            record.Phase = ReignTemporaryGuestPhase.Completed;
            record.LastStateChangeDay = CurrentDay();
            ReleaseCamp(record, true);
            _reviewCloseResolutions.Remove(record.HeroStringId ?? string.Empty);
        }

        private void TryShowDueReview()
        {
            if (_reviewInquiryOpen || ReignPartyChatScreenManager.IsOpenOrPending || !CanPresentReview()) return;
            ReignTemporaryPartyGuestRecord record = Records
                .Where(x => IsCurrentReview(x, FindHero(x.HeroStringId), x.AgreementId)
                    && !_reviewCloseResolutions.ContainsKey(x.HeroStringId))
                .OrderBy(x => x.LastStateChangeDay)
                .ThenBy(x => x.HeroStringId)
                .FirstOrDefault();
            Hero hero = FindHero(record?.HeroStringId);
            if (record == null || hero == null) return;
            AcquireReviewTimeLock();
            _reviewInquiryOpen = true;
            _reviewHeroStringId = hero.StringId;
            _reviewAgreementId = record.AgreementId;
            string inquirySessionId = Guid.NewGuid().ToString("N");
            _reviewInquirySessionId = inquirySessionId;
            string term = record.TermKind == ReignTemporaryGuestTermKind.Fixed
                ? "Fixed term: " + record.FixedTermDays.ToString("0.#") + " days"
                : "Open-ended; reviewed every thirty days";
            string body = hero.Name + " wants to review the journey.\n\nPurpose: " + record.Purpose
                + "\nElapsed: " + Math.Max(0f, CurrentDay() - record.StartedDay).ToString("0.0") + " days"
                + "\n" + term + "\n\n" + record.LastReviewReason;
            InformationManager.ShowInquiry(new InquiryData(
                "Temporary Party Guest Review", body, true, true,
                "Speak Now", "Let Them Depart",
                () =>
                {
                    if (!_reviewInquiryOpen || _reviewInquirySessionId != inquirySessionId
                        || _reviewAgreementId != record.AgreementId) return;
                    OpenReviewConversation(record, hero);
                },
                () =>
                {
                    if (!_reviewInquiryOpen || _reviewInquirySessionId != inquirySessionId || _reviewAgreementId != record.AgreementId
                        || !IsCurrentReview(record, hero, record.AgreementId)) return;
                    ClearReviewInquiry();
                    BeginDeparture(record);
                    RefreshReviewTimeLock();
                }), true);
        }

        private void OpenReviewConversation(ReignTemporaryPartyGuestRecord record, Hero hero)
        {
            ClearReviewInquiry();
            if (!IsCurrentReview(record, hero, record?.AgreementId)) return;
            var session = new ReignGuestReviewSession(hero.StringId, record.AgreementId);
            _reviewCloseResolutions[hero.StringId] = session;
            string context = "This is a mandatory temporary-party review. " + hero.Name
                + " must discuss whether the journey is still needed and explicitly consent to any renewal. Purpose: "
                + record.Purpose + ". " + record.LastReviewReason;
            ReignPartyChatScreenManager.OpenTargetedReview(hero, context,
                providerFailed => OnReviewChatClosed(session, providerFailed), session,
                () => IsCurrentReview(record, hero, session.AgreementId));
        }

        private void OnReviewChatClosed(ReignGuestReviewSession session, bool providerFailed)
        {
            if (!_reviewCloseResolutions.TryGetValue(session.HeroId, out var current)
                || !ReferenceEquals(current, session)) return;
            if (providerFailed && !session.ProviderPending) session.CompleteTurn(false, null);
            session.Close(DateTime.UtcNow);
            ReignLog.Info("Guest review closed hero=" + session.HeroId + " agreement=" + session.AgreementId
                + " session=" + session.SessionId + " pending=" + session.ProviderPending);
        }

        internal bool NotifyDisposableLiveTestReviewProviderFailure(string heroId)
        {
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(heroId);
            if (record == null || record.Phase != ReignTemporaryGuestPhase.ReviewDue)
                return false;
            InformationManager.HideInquiry();
            ClearReviewInquiry();
            var session = new ReignGuestReviewSession(heroId, record.AgreementId);
            _reviewCloseResolutions[heroId] = session;
            OnReviewChatClosed(session, true);
            return true;
        }

        internal bool LetDisposableLiveTestReviewGuestDepart(string heroId)
        {
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(heroId);
            if (record == null || record.Phase != ReignTemporaryGuestPhase.ReviewDue)
                return false;
            InformationManager.HideInquiry();
            ClearReviewInquiry();
            _reviewCloseResolutions.Remove(heroId ?? string.Empty);
            BeginDeparture(record);
            return record.Phase == ReignTemporaryGuestPhase.Returning
                || record.Phase == ReignTemporaryGuestPhase.Completed;
        }

        internal MobileParty ReleaseDisposableLiveTestSourceParty(string heroId)
        {
            ReignTemporaryPartyGuestRecord record = FindLiveRecord(heroId);
            if (record == null) return null;
            MobileParty source = FindParty(record.SourcePartyStringId);
            if (source != null) ReleaseCamp(record, false);
            return source;
        }

        internal void RunDisposableLiveTestHourlyTick()
        {
            OnHourlyTick();
            ApplicationTick();
        }

        internal void RunDisposableLiveTestHourlyStateOnly()
        {
            OnHourlyTick();
        }

        private void ResolveClosedReviews()
        {
            foreach (var pending in _reviewCloseResolutions.ToList())
            {
                ReignTemporaryPartyGuestRecord record = FindLiveRecord(pending.Key);
                Hero hero = FindHero(pending.Key);
                var ledger = ReignServices.AI?.Actions;
                bool nativePending = pending.Value.ActionIds.Any(id =>
                    ledger?.FirstOrDefault(action => action.ActionId == id)?.IsTerminal != true);
                ReignGuestReviewResolution resolution = pending.Value.Resolve(record?.HeroStringId,
                    record?.AgreementId, record?.Phase.ToString(), IsReviewParticipant(hero), nativePending, DateTime.UtcNow);
                if (resolution == ReignGuestReviewResolution.Pending) continue;
                _reviewCloseResolutions.Remove(pending.Key);
                if (resolution != ReignGuestReviewResolution.Retry) continue;
                record.LastReviewReason = pending.Value.ProviderPending || nativePending
                    ? "The review action has not finished. No renewal has been applied. Retry or explicitly let the guest depart."
                    : pending.Value.ProviderFailed
                        ? "The conversation provider did not complete the review. Retry or let the guest depart."
                        : "No native renewal was confirmed. " + ReviewActionReceipt(record).Value<string>("message")
                            + " Retry the review or explicitly let the guest depart.";
                // Provider success, an empty action list, or a failed action is never authority to depart.
                ReignLog.Info("Guest review unresolved hero=" + pending.Key + " session=" + pending.Value.SessionId);
            }
        }

        private void ClearReviewInquiry()
        {
            _reviewInquiryOpen = false; _reviewHeroStringId = string.Empty;
            _reviewAgreementId = string.Empty; _reviewInquirySessionId = string.Empty;
        }

        private static bool IsReviewParticipant(Hero hero)
            => hero != null && hero.IsAlive && !hero.IsPrisoner && MobileParty.MainParty != null
                && hero.PartyBelongedTo == MobileParty.MainParty;

        private bool IsCurrentReview(ReignTemporaryPartyGuestRecord record, Hero hero, string agreementId)
            => record != null && record.Phase == ReignTemporaryGuestPhase.ReviewDue
                && record.AgreementId == agreementId && ReferenceEquals(record, FindLiveRecord(hero?.StringId))
                && IsReviewParticipant(hero) && !record.TemporarilyExcludedFromBattle;

        private static bool ValidateRenewalTarget(ReignTemporaryPartyGuestRecord record, JObject terms, out string reason)
        {
            bool matches = ReignGuestReviewSession.MatchesRenewal(record.AgreementId, record.ReviewDueDay,
                record.Phase.ToString(), ReadString(terms, "agreementId", ""),
                ReadFloat(terms, "expectedReviewDueDay", float.NaN), record.AgreementRevision,
                terms.Value<int?>("expectedAgreementRevision") ?? -1);
            reason = matches ? string.Empty : "This renewal no longer matches the current guest agreement and review deadline. Please review the current terms again.";
            return matches;
        }

        private static bool ValidateDepartureTarget(ReignTemporaryPartyGuestRecord record, JObject terms, out string reason)
        {
            // Legacy departures did not carry a revision. Bound new actions may never end a replacement/renewed agreement.
            if (terms["agreementId"] == null && terms["expectedReviewDueDay"] == null && terms["expectedAgreementRevision"] == null)
            { reason = string.Empty; return true; }
            bool matches = ReadString(terms, "agreementId", "") == record.AgreementId
                && ReadFloat(terms, "expectedReviewDueDay", float.NaN) == record.ReviewDueDay
                && (terms.Value<int?>("expectedAgreementRevision") ?? 0) == record.AgreementRevision
                && (record.Phase == ReignTemporaryGuestPhase.Active || record.Phase == ReignTemporaryGuestPhase.ReviewDue
                    || record.Phase == ReignTemporaryGuestPhase.AwaitingStart);
            reason = matches ? string.Empty : "This departure belongs to an older guest agreement or review. Please confirm the current decision again.";
            return matches;
        }

        private static JObject ReviewActionReceipt(ReignTemporaryPartyGuestRecord record)
        {
            var action = ReignServices.AI?.Actions.LastOrDefault(x => x != null
                && x.ActorHeroStringId == record.HeroStringId
                && (x.Type == ReignWorldActionType.RegularRenewTemporaryPartyGuest
                    || x.Type == ReignWorldActionType.RegularAcceptTemporaryPartyGuest
                    || x.Type == ReignWorldActionType.RegularEndTemporaryPartyGuest)
                && (ReadString(ParseTerms(x.TermsJson), "agreementId", record.AgreementId) == record.AgreementId));
            return new JObject
            {
                ["actionId"] = action?.ActionId ?? "", ["status"] = action?.Status.ToString() ?? "none",
                ["message"] = action == null ? "No guest action receipt is available."
                    : !string.IsNullOrWhiteSpace(action.FailureReason) ? action.FailureReason
                    : action.Status == ReignWorldActionStatus.Completed ? "The guest action completed; the current native phase and deadline above are authoritative."
                    : "The guest action is " + action.Status + "."
            };
        }

        private void AcquireReviewTimeLock()
        {
            if (TaleWorlds.CampaignSystem.Campaign.Current == null) return;
            if (_reviewTimeLockCampaign != TaleWorlds.CampaignSystem.Campaign.Current) ReleaseReviewTimeLock();
            TaleWorlds.CampaignSystem.Campaign.Current.TimeControlMode = CampaignTimeControlMode.Stop;
            if (!TaleWorlds.CampaignSystem.Campaign.Current.TimeControlModeLock)
            {
                TaleWorlds.CampaignSystem.Campaign.Current.SetTimeControlModeLock(true);
                _ownsReviewTimeLock = true;
                _reviewTimeLockCampaign = TaleWorlds.CampaignSystem.Campaign.Current;
            }
        }

        private void RefreshReviewTimeLock()
        {
            bool hasDueReview = Records.Any(x => IsCurrentReview(x, FindHero(x.HeroStringId), x.AgreementId));
            if (hasDueReview || _reviewInquiryOpen)
            {
                AcquireReviewTimeLock();
                return;
            }
            ReleaseReviewTimeLock();
        }

        private void ReleaseReviewTimeLock()
        {
            if (_ownsReviewTimeLock && _reviewTimeLockCampaign != null)
            {
                _reviewTimeLockCampaign.SetTimeControlModeLock(false);
                _ownsReviewTimeLock = false;
            }
            _reviewTimeLockCampaign = null;
        }

        private static bool CanPresentReview()
        {
            if (TaleWorlds.CampaignSystem.Campaign.Current == null || MobileParty.MainParty == null
                || Mission.Current != null || CharacterObject.OneToOneConversationCharacter != null)
                return false;
            if (MobileParty.MainParty.MapEvent != null || MapEvent.PlayerMapEvent != null
                || MobileParty.MainParty.SiegeEvent != null || TaleWorlds.CampaignSystem.Campaign.Current.CurrentMenuContext != null)
                return false;
            MapState state = Game.Current?.GameStateManager?.ActiveState as MapState;
            return state != null && !state.AtMenu && !state.MapConversationActive && !state.IsSimulationActive;
        }

        internal static bool CanReleasePrisonerForGuest(Hero hero)
        {
            PartyBase custody = hero?.PartyBelongedToAsPrisoner;
            return custody != null && ReignTemporaryGuestCustodyPolicy.CanRelease(
                hero.IsPrisoner, Hero.MainHero != null && !Hero.MainHero.IsPrisoner,
                custody.PrisonRoster.GetTroopCount(hero.CharacterObject),
                custody == PartyBase.MainParty,
                custody.Settlement != null && MobileParty.MainParty?.CurrentSettlement == custody.Settlement
                    && Clan.PlayerClan != null
                    && custody.Settlement.OwnerClan == Clan.PlayerClan);
        }

        private static bool IsInPerson(Hero hero)
        {
            if (hero == null) return false;
            if (ReignServices.RescueConversation?.GuestInvitation(hero.StringId) == true) return true;
            if (hero.IsPrisoner && hero.PartyBelongedToAsPrisoner == PartyBase.MainParty) return true;
            if (CharacterObject.OneToOneConversationCharacter?.HeroObject == hero) return true;
            if (ReignTestHarness.Current
                .IsDisposablePartyAgencyFixtureConversationActive(hero)) return true;
            Settlement playerSettlement = Settlement.CurrentSettlement
                ?? Hero.MainHero?.CurrentSettlement
                ?? MobileParty.MainParty?.CurrentSettlement;
            if (playerSettlement != null && hero.CurrentSettlement == playerSettlement) return true;
            MobileParty party = hero.PartyBelongedTo;
            return party != null && PlayerEncounter.EncounteredParty == party.Party;
        }

        private static float CalculateReturnHours(CampaignVec2? from, CampaignVec2? to)
        {
            if (!from.HasValue || !to.HasValue) return MinimumReturnHours;
            float distance = from.Value.ToVec2().Distance(to.Value.ToVec2());
            return Math.Max(MinimumReturnHours, Math.Min(MaximumReturnHours, 1f + distance / 12f));
        }

        private static Settlement FindSafeReturnSettlement(Hero hero)
        {
            var resident = ReignServices.EncounteredResidents?.Find(hero);
            Settlement residentHome = resident == null ? null : FindSettlement(resident.HomeId);
            if (residentHome != null && !residentHome.IsUnderSiege) return residentHome;
            IEnumerable<Settlement> candidates = Settlement.All.Where(settlement => settlement != null
                && settlement.IsFortification && !settlement.IsUnderSiege
                && hero?.MapFaction != null && !hero.MapFaction.IsAtWarWith(settlement.MapFaction));
            Settlement home = hero?.HomeSettlement;
            if (home != null && candidates.Contains(home)) return home;
            Vec2 origin = MobileParty.MainParty?.Position.ToVec2() ?? Vec2.Zero;
            return candidates.OrderBy(x => x.GatePosition.ToVec2().Distance(origin)).FirstOrDefault();
        }

        private static bool OpponentContainsOriginalFaction(MapEvent mapEvent, BattleSideEnum side,
            ReignTemporaryPartyGuestRecord record)
        {
            return mapEvent.PartiesOnSide(side).Any(entry =>
            {
                PartyBase party = entry?.Party;
                if (party == null) return false;
                if (!string.IsNullOrWhiteSpace(record.OriginalKingdomStringId)
                    && string.Equals(party.MapFaction?.StringId, record.OriginalKingdomStringId,
                        StringComparison.OrdinalIgnoreCase)) return true;
                return string.IsNullOrWhiteSpace(record.OriginalKingdomStringId)
                    && !string.IsNullOrWhiteSpace(record.OriginalClanStringId)
                    && string.Equals(party.MobileParty?.ActualClan?.StringId, record.OriginalClanStringId,
                        StringComparison.OrdinalIgnoreCase);
            });
        }

        private static IFaction ResolveOriginalFaction(ReignTemporaryPartyGuestRecord record, Hero hero)
        {
            if (!string.IsNullOrWhiteSpace(record?.OriginalKingdomStringId))
                return Kingdom.All.FirstOrDefault(x => string.Equals(x.StringId,
                    record.OriginalKingdomStringId, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(record?.OriginalClanStringId))
                return Clan.All.FirstOrDefault(x => string.Equals(x.StringId,
                    record.OriginalClanStringId, StringComparison.OrdinalIgnoreCase));
            return ReignServices.EncounteredResidents?.Find(hero) != null ? null : hero?.MapFaction;
        }

        private ReignTemporaryPartyGuestRecord FindLiveRecord(string heroId)
        {
            if (string.IsNullOrWhiteSpace(heroId)) return null;
            return (_records ?? new List<ReignTemporaryPartyGuestRecord>()).FirstOrDefault(x =>
                x != null && x.IsLive && string.Equals(x.HeroStringId, heroId, StringComparison.OrdinalIgnoreCase));
        }

        internal void CompleteResidentRecruitment(Hero hero)
        {
            CompletePermanentRecruitment(hero);
        }

        internal void CompletePermanentRecruitment(Hero hero)
        {
            if (hero == null || hero.Clan != Clan.PlayerClan) return;
            var record = FindLiveRecord(hero.StringId);
            if (record == null) return;
            if (record.Phase != ReignTemporaryGuestPhase.AwaitingStart)
            {
                record.WageAccrualEndDay = CurrentDay();
                PayGuestWages(record, hero, CurrentDay());
            }
            record.Phase = ReignTemporaryGuestPhase.Completed;
            record.LastStateChangeDay = CurrentDay();
            ReleaseCamp(record, true);
            _reviewCloseResolutions.Remove(hero.StringId);
            RefreshReviewTimeLock();
        }

        private static bool IdentityMatches(ReignTemporaryPartyGuestRecord record, Hero hero)
        {
            if (record == null || hero == null) return false;
            return string.Equals(record.OriginalClanStringId, hero.Clan?.StringId ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && string.Equals(record.OriginalKingdomStringId, hero.Clan?.Kingdom?.StringId ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && string.Equals(record.OriginalCompanionClanStringId, hero.CompanionOf?.StringId ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        private static Hero FindHero(string id)
        {
            return string.IsNullOrWhiteSpace(id) ? null : Hero.FindFirst(x =>
                string.Equals(x.StringId, id, StringComparison.OrdinalIgnoreCase));
        }

        private static MobileParty FindParty(string id)
        {
            return string.IsNullOrWhiteSpace(id) ? null : MobileParty.All.FirstOrDefault(x => x != null
                && string.Equals(x.StringId, id, StringComparison.OrdinalIgnoreCase));
        }

        private static Settlement FindSettlement(string id)
        {
            return string.IsNullOrWhiteSpace(id) ? null : Settlement.All.FirstOrDefault(x => x != null
                && string.Equals(x.StringId, id, StringComparison.OrdinalIgnoreCase));
        }

        private static float CurrentDay()
        {
            return (float)CampaignTime.Now.ToDays;
        }

        private static ReignTemporaryGuestTermKind ParseTermKind(JObject terms)
        {
            string value = ReadString(terms, "termKind", "open_ended")
                .Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
            if (value == "fixed" || value == "fixed_term")
                return ReignTemporaryGuestTermKind.Fixed;
            if (value == "open_ended" || value == "openended" || value == "open")
                return ReignTemporaryGuestTermKind.OpenEnded;
            float duration = ReadFloat(terms, "durationDays", 0f);
            return duration >= MinimumFixedTermDays && duration <= MaximumFixedTermDays
                ? ReignTemporaryGuestTermKind.Fixed
                : ReignTemporaryGuestTermKind.OpenEnded;
        }

        private static string CleanPurpose(string purpose)
        {
            string clean = (purpose ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            return clean.Length <= 240 ? clean : clean.Substring(0, 240);
        }

        private static string ReadString(JObject obj, string key, string fallback)
        {
            JToken token = obj?[key];
            return token == null ? fallback ?? string.Empty : token.ToString();
        }

        private static float ReadFloat(JObject obj, string key, float fallback)
        {
            return obj?[key]?.Value<float?>() ?? fallback;
        }

        private static bool ReadBool(JObject obj, string key, bool fallback)
        {
            return obj?[key]?.Value<bool?>() ?? fallback;
        }

    }
}
