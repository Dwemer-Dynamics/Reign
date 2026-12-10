using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Actions;
using Reign.Client.Actions;
using Reign.Client.Dialogue.UI;
using Reign.Client.PartyAgency;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.Relationships.UI;
using Reign.Shared.Rulers;
using Reign.Client.WorldSimulation.Rulers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;

namespace Reign.Client.Dialogue.Campaign
{
    public sealed partial class ReignRescueConversationBehavior
    {
        private sealed class AgreedRelease
        {
            public string Operation, AgreementId, Captor, Prisoner, Player, Holder, CapturedAt, Failure;
            public string Phase = "pledged";
            public bool Freed;
            public bool Developer;
            public int? HeldAtPledge, HeldAfterRelease, NativeReleaseAttempts;
            [JsonIgnore] public bool Greeted;
            [JsonIgnore] public bool Pending => Phase == "pledged" || Phase == "freed" || Phase == "presenting" || Phase == "speak";
        }

        private List<AgreedRelease> _releases = new List<AgreedRelease>();
        private bool _releaseWork;
        private float _nextReleaseCheck;
        private AgreedRelease _nativeHandoff;
        private AgreedRelease _guestInvitation;
        private float _nativeOpeningWait;

        private void SyncNegotiatedReleases(IDataStore store)
        {
            string json = store.IsSaving ? JsonConvert.SerializeObject(_releases) : "";
            store.SyncData("ReignAgreedReleasesV1", ref json);
            if (!store.IsLoading) return;
            _releases = string.IsNullOrWhiteSpace(json) ? new List<AgreedRelease>()
                : JsonConvert.DeserializeObject<List<AgreedRelease>>(json) ?? new List<AgreedRelease>();
            _nativeHandoff = null;
            _guestInvitation = null;
            foreach (var record in _releases)
            {
                if (record.Freed && (record.Phase == "presenting" || record.Phase == "speaking"))
                    record.Phase = record.Phase == "presenting" ? "freed" : "speak";
                if (record.Phase == "releasing")
                {
                    record.Phase = "failed";
                    record.Failure = "Native release was interrupted. The prisoner must be checked in their current custody.";
                }
            }
            _releaseWork = _releases.Any(r => r.Pending);
            _nextReleaseCheck = 0;
        }

        private static Settlement PlayerLocation => Settlement.CurrentSettlement ?? Hero.MainHero?.CurrentSettlement
            ?? MobileParty.MainParty?.CurrentSettlement;
        private static string HolderId(PartyBase holder) => holder?.Settlement != null ? "dungeon:" + holder.Settlement.StringId
            : holder?.MobileParty != null ? "party:" + holder.MobileParty.StringId : "";
        private static string CapturedAt(Hero prisoner) => prisoner.CaptivityStartTime.ToDays.ToString("R", CultureInfo.InvariantCulture);

        private static bool AtHolder(PartyBase holder)
        {
            if (holder?.Settlement != null) return holder.Settlement == PlayerLocation;
            var party = holder?.MobileParty;
            return party != null && MobileParty.MainParty != null && (party == MobileParty.MainParty
                || PlayerEncounter.EncounteredParty == holder || party.CurrentSettlement != null && party.CurrentSettlement == PlayerLocation
                || party.CurrentSettlement == null && PlayerLocation == null && party.Position.Distance(MobileParty.MainParty.Position) <= 1f);
        }

        private static bool LawfulRelease(Hero captor, Hero prisoner)
        {
            if (captor == null || captor.IsDead || captor.IsPrisoner || captor == Hero.MainHero
                || prisoner?.IsPrisoner != true || prisoner == Hero.MainHero || prisoner == captor
                || prisoner.IsDead || prisoner.IsChild || !prisoner.IsAlive || prisoner.IsHumanPlayerCharacter) return false;
            var holder = prisoner.PartyBelongedToAsPrisoner;
            if (holder == null || !AtHolder(holder) || holder.MapEvent != null || !holder.PrisonRoster.Contains(prisoner.CharacterObject)
                || holder.MobileParty?.IsCurrentlyUsedByAQuest == true || holder.MobileParty?.SiegeEvent != null
                || holder.Settlement?.IsUnderSiege == true) return false;
            bool authority = holder.Settlement != null
                ? holder.Owner == captor && (captor.CurrentSettlement ?? captor.PartyBelongedTo?.CurrentSettlement) == holder.Settlement
                : holder.MobileParty?.LeaderHero == captor && captor.PartyBelongedTo == holder.MobileParty;
            return authority && PendingReleaseJudgment(prisoner) == false;
        }

        private static bool? PendingReleaseJudgment(Hero prisoner) => ReignServices.Ruler == null ? (bool?)null
            : ReignRulerCampaignBehavior.BlocksRelease(prisoner) || ReignServices.Ruler.State.Judgments.Any(j =>
                j.Stage != RulerJudgmentStage.Completed && j.Stage != RulerJudgmentStage.Cancelled
                && (j.PrisonerId == prisoner.StringId || j.CivilWar && j.Clans.Any(c => c.LeaderId == prisoner.StringId)));

        internal IEnumerable<Hero> ReleaseCandidates(Hero captor)
        {
            if (captor == null) yield break;
            var settlement = PlayerLocation;
            var holding = new[] { captor.PartyBelongedTo?.Party, settlement?.Party };
            foreach (var party in holding.Where(p => p != null).Distinct())
                foreach (var troop in party.PrisonRoster.GetTroopRoster())
                {
                    Hero prisoner = troop.Character?.HeroObject;
                    if (LawfulRelease(captor, prisoner) && !_releases.Any(r => !r.Freed && r.Pending && r.Prisoner == prisoner.StringId))
                        yield return prisoner;
                }
        }

        internal void BindReleaseTerms(ActionAgreement agreement)
        {
            foreach (var clause in agreement.Clauses)
            {
                if (clause.ActionId == ReignNegotiatedRelease.ActionId
                    && !clause.Arguments.ContainsKey("custodianId") && !clause.Arguments.ContainsKey("capturedAt"))
                {
                    Hero prisoner = ReignActionService.HeroById(ReignActionService.Arg(clause, "prisonerId"));
                    if (!LawfulRelease(ReignActionService.HeroById(clause.ActorId), prisoner)) continue;
                    clause.Arguments["custodianId"] = HolderId(prisoner.PartyBelongedToAsPrisoner);
                    clause.Arguments["capturedAt"] = CapturedAt(prisoner);
                }
                else if (clause.ActionId == "accept_temporary_party_guest" && GuestInvitation(clause.ActorId))
                {
                    clause.Arguments["terms.termKind"] = "fixed";
                    clause.Arguments["terms.durationDays"] = ReignNegotiatedRelease.GuestDays.ToString(CultureInfo.InvariantCulture);
                }
            }
        }

        internal string CheckRelease(ActionAgreement agreement, ActionClause clause)
        {
            if (!ReignNegotiatedRelease.ValidParties(agreement, clause) || agreement.PlayerId != Hero.MainHero?.StringId)
                return "The prisoner must be released by the present captor to you in person.";
            string prisonerId = ReignActionService.Arg(clause, "prisonerId");
            Hero prisoner = ReignActionService.HeroById(prisonerId);
            if (!LawfulRelease(ReignActionService.HeroById(clause.ActorId), prisoner)
                || !ReignNegotiatedRelease.SameCaptivity(ReignActionService.Arg(clause, "custodianId"), HolderId(prisoner.PartyBelongedToAsPrisoner),
                    ReignActionService.Arg(clause, "capturedAt"), CapturedAt(prisoner)))
                return "The promised prisoner, captor or custody has changed, or a judgment prevents release.";
            if (agreement.Clauses.Any(c => c != clause && (ReignActionService.Arg(c, "prisonerId") == prisonerId
                || (c.ActionId == "give.prisoner" || c.ActionId == "marriage.release_prisoner")
                    && ReignActionService.Arg(c, "assetId") == prisoner.CharacterObject.StringId)))
                return "The same prisoner is already promised in this agreement.";
            if (_releases.Any(r => !r.Freed && r.Pending && r.Prisoner == prisonerId))
                return "This prisoner already has an agreed release waiting for the conversation to close.";
            return "";
        }

        internal void QueueRelease(ActionAgreement agreement, ActionClause clause, string snapshot, string key)
        {
            if (_releases.Any(r => r.Operation == key)) return;
            string reason = CheckRelease(agreement, clause);
            bool developer = ReignServices.Agreement?.HasDeveloperAuthorization(agreement) == true;
            if (reason.Length != 0 || !(agreement.HasRequiredConsents || developer)
                || !JToken.DeepEquals(JObject.Parse(snapshot), JObject.FromObject(clause)))
                throw new InvalidOperationException(reason.Length == 0 ? "The captor has not agreed to these release terms." : reason);
            if (_releases.Count >= 32 && ReignServices.Agreement != null)
            {
                // Fulfilled agreements own their long-term receipts. The presentation queue keeps only
                // recent terminal entries and every outstanding operation that a journal may observe.
                var settled = new HashSet<string>(ReignServices.Agreement.Agreements
                    .Where(j => j.Agreement.State == AgreementState.Completed || j.Agreement.State == AgreementState.Impossible
                        || j.Agreement.State == AgreementState.Cancelled).Select(j => j.Agreement.Id), StringComparer.Ordinal);
                var purge = _releases.Where(r => !r.Pending && r.Phase != "speaking"
                    && settled.Contains(r.AgreementId)).Take(Math.Max(0, _releases.Count - 24)).ToList();
                foreach (var old in purge) _releases.Remove(old);
            }
            var prisoner = ReignActionService.HeroById(ReignActionService.Arg(clause, "prisonerId"));
            _releases.Add(new AgreedRelease { Operation = key, AgreementId = agreement.Id, Captor = clause.ActorId, Player = agreement.PlayerId,
                Prisoner = prisoner.StringId, Holder = ReignActionService.Arg(clause, "custodianId"), Developer = developer,
                CapturedAt = ReignActionService.Arg(clause, "capturedAt"), NativeReleaseAttempts = 0,
                HeldAtPledge = prisoner.PartyBelongedToAsPrisoner.PrisonRoster.GetTroopCount(prisoner.CharacterObject) });
            _releaseWork = true;
        }

        internal bool ObservedRelease(string key)
        {
            var receipt = _releases.Find(r => r.Operation == key);
            if (receipt?.Phase == "failed") throw new InvalidOperationException(receipt.Failure);
            return receipt?.Freed == true;
        }

        internal bool GuestInvitation(string heroId) => _guestInvitation != null && _guestInvitation.Prisoner == heroId
            && _guestInvitation.Phase == "speaking" && _guestInvitation.Player == Hero.MainHero?.StringId;

        internal JObject LocalReleaseCustody()
        {
            var parties = MobileParty.All.Where(p => p.LeaderHero != null && !p.IsCurrentlyUsedByAQuest
                && p.SiegeEvent == null && AtHolder(p.Party)).Select(p => p.Party);
            var location = PlayerLocation;
            var dungeon = location != null && (location.IsTown || location.IsCastle) && !location.IsUnderSiege ? location.Party : null;
            var holders = new[] { dungeon }.Concat(parties).Where(p => p != null && p != PartyBase.MainParty && p.MapEvent == null)
                .Select(p => new { Party = p, Captor = p.Settlement != null ? p.Owner : p.MobileParty.LeaderHero })
                .Where(h => h.Captor != null && h.Captor != Hero.MainHero && h.Captor.IsAlive && !h.Captor.IsPrisoner
                    && (h.Party.Settlement == null ? h.Captor.PartyBelongedTo == h.Party.MobileParty
                        : (h.Captor.CurrentSettlement ?? h.Captor.PartyBelongedTo?.CurrentSettlement) == h.Party.Settlement))
                .OrderBy(h => HolderId(h.Party), StringComparer.Ordinal).Take(32);
            return new JObject { ["holders"] = new JArray(holders.Select(holder => new JObject
            {
                ["holderId"] = HolderId(holder.Party), ["captorId"] = holder.Captor.StringId,
                ["captives"] = new JArray(ReleaseCandidates(holder.Captor).Where(h => h.PartyBelongedToAsPrisoner == holder.Party).Take(32)
                    .Select(h => new JObject { ["prisonerId"] = h.StringId, ["captivityStart"] = CapturedAt(h),
                        ["clanId"] = h.Clan?.StringId ?? "", ["rosterCount"] = holder.Party.PrisonRoster.GetTroopCount(h.CharacterObject) }))
            })) };
        }

        internal JObject NegotiatedReleaseEvidence(string agreementId, string prisonerId)
        {
            var release = _releases.SingleOrDefault(r => r.AgreementId == agreementId && r.Prisoner == prisonerId
                && r.Player == Hero.MainHero?.StringId);
            var prisoner = ReignActionService.HeroById(prisonerId);
            if (prisoner == null) return new JObject { ["found"] = false, ["heroFound"] = false };
            var guests = ReignServices.TemporaryPartyGuest?.Records.Where(g => g.HeroStringId == prisonerId)
                ?? Enumerable.Empty<ReignTemporaryPartyGuestRecord>();
            var current = new JObject
            {
                ["found"] = release != null, ["heroFound"] = true, ["agreementId"] = agreementId, ["prisonerId"] = prisonerId,
                ["isPrisoner"] = prisoner.IsPrisoner, ["currentHolder"] = HolderId(prisoner.PartyBelongedToAsPrisoner),
                ["currentRosterCount"] = prisoner.PartyBelongedToAsPrisoner?.PrisonRoster.GetTroopCount(prisoner.CharacterObject),
                ["pendingJudgment"] = PendingReleaseJudgment(prisoner), ["clanId"] = prisoner.Clan?.StringId ?? "",
                ["mainPartyCount"] = PartyBase.MainParty?.MemberRoster.GetTroopCount(prisoner.CharacterObject),
                ["guests"] = new JArray(guests.Select(g => new JObject
                {
                    ["agreementId"] = g.AgreementId, ["phase"] = g.Phase.ToString(), ["originalClanId"] = g.OriginalClanStringId,
                    ["startedDay"] = g.StartedDay, ["reviewDueDay"] = g.ReviewDueDay, ["termKind"] = g.TermKind.ToString()
                }))
            };
            if (release == null) return current;
            var journal = ReignServices.Agreement?.Agreements.SingleOrDefault(j => j.Agreement.Id == agreementId);
            var agreement = journal?.Agreement;
            bool signed = agreement != null && !journal.OperatorAuthorized && agreement.HasBothConsents && agreement.Origin == ActionOrigin.Conversation
                && agreement.PlayerId == release.Player && agreement.NpcId == release.Captor
                && agreement.TermsHash() == journal.CommittedHash && agreement.Clauses.Any(c =>
                    c.ActionId == ReignNegotiatedRelease.ActionId && ReignNegotiatedRelease.ValidParties(agreement, c)
                    && ReignActionService.Arg(c, "prisonerId") == prisonerId
                    && ReignNegotiatedRelease.SameCaptivity(release.Holder, ReignActionService.Arg(c, "custodianId"),
                        release.CapturedAt, ReignActionService.Arg(c, "capturedAt")));
            var holder = release.Holder?.StartsWith("dungeon:", StringComparison.Ordinal) == true
                ? Settlement.All.FirstOrDefault(s => "dungeon:" + s.StringId == release.Holder)?.Party
                : MobileParty.All.FirstOrDefault(p => "party:" + p.StringId == release.Holder)?.Party;
            current.Merge(new JObject
            {
                ["operationId"] = release.Operation, ["captorId"] = release.Captor, ["playerId"] = release.Player,
                ["signed"] = signed, ["termsHash"] = journal?.CommittedHash ?? "", ["phase"] = release.Phase, ["freed"] = release.Freed,
                ["originalHolder"] = release.Holder, ["captivityStart"] = release.CapturedAt,
                ["heldAtPledge"] = release.HeldAtPledge, ["heldAfterRelease"] = release.HeldAfterRelease, ["releaseAttempts"] = release.NativeReleaseAttempts,
                ["failure"] = release.Failure ?? "",
                ["originalRosterCount"] = holder?.PrisonRoster.GetTroopCount(prisoner.CharacterObject),
                ["nativeMeeting"] = signed && _nativeHandoff == release && HasNativeHandoff(),
                ["guestConversation"] = signed && _guestInvitation == release && GuestInvitation(prisonerId)
                    && ReignIndividualChatScreenManager.ActiveHero == prisoner
            });
            return current;
        }

        internal void ClosedGuestConversation(Hero hero)
        {
            if (!GuestInvitation(hero?.StringId)) return;
            _guestInvitation.Phase = "departed";
            _guestInvitation = null;
        }

        private void RegisterNegotiatedReleaseLines(CampaignGameStarter starter)
        {
            starter.AddDialogLine("reign_agreed_release_greeting", "start", "reign_agreed_release_choice",
                "I am told you spoke for my release.", HasNativeHandoff, () => _nativeHandoff.Greeted = true, 10000);
            starter.AddPlayerLine("reign_agreed_release_listen", "reign_agreed_release_choice", "close_window",
                "You are free. Let us speak.", HasNativeHandoff, () => CompleteNativeChoice(true));
            starter.AddPlayerLine("reign_agreed_release_leave", "reign_agreed_release_choice", "close_window",
                "You are free to go.", HasNativeHandoff, () => CompleteNativeChoice(false));
        }

        private bool HasNativeHandoff() => _nativeHandoff?.Phase == "presenting" && _nativeHandoff.Freed
            && ConversationHero?.StringId == _nativeHandoff.Prisoner && Hero.MainHero?.StringId == _nativeHandoff.Player;
        private void CompleteNativeChoice(bool speak)
        {
            if (!HasNativeHandoff()) return;
            _nativeHandoff.Phase = speak ? "speak" : "departed";
            _nativeHandoff = null;
        }

        private void TickNegotiatedRelease(float dt)
        {
            if (!_releaseWork) return;
            if (_nativeOpeningWait > 0) _nativeOpeningWait -= dt;
            _nextReleaseCheck -= dt;
            if (_nextReleaseCheck > 0) return;
            _nextReleaseCheck = 0.5f;
            if (Hero.MainHero == null || ReignCampaignInitializationGate.IsPending || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress
                || Mission.Current != null || PartyBase.MainParty?.MapEvent != null || ReignIndividualChatScreenManager.IsOpen
                || ReignPartyChatScreenManager.IsOpenOrPending || ConversationHero != null || ReignPlayerApproachPopup.IsOpen
                || (ScreenManager.TopScreen?.GetType().Name ?? "").IndexOf("MapScreen", StringComparison.OrdinalIgnoreCase) < 0) return;
            var r = _releases.FirstOrDefault(x => x.Pending && x.Player == Hero.MainHero.StringId);
            if (r == null) { _releaseWork = false; return; }
            Hero hero = ReignActionService.HeroById(r.Prisoner);
            Hero captor = ReignActionService.HeroById(r.Captor);
            if (r.Phase == "pledged")
            {
                if (!LawfulRelease(captor, hero) || !ReignNegotiatedRelease.SameCaptivity(r.Holder,
                    HolderId(hero.PartyBelongedToAsPrisoner), r.CapturedAt, CapturedAt(hero)))
                {
                    FailRelease(r, "The promised prisoner is no longer available to this captor or a judgment now takes precedence.");
                    return;
                }
                var holder = hero.PartyBelongedToAsPrisoner;
                r.Phase = "releasing";
                r.NativeReleaseAttempts = (r.NativeReleaseAttempts ?? 0) + 1;
                try { EndCaptivityAction.ApplyByReleasedByChoice(hero, captor); }
                catch (Exception ex) { ReignLog.Warn("Negotiated native release: " + ex.Message); }
                r.HeldAfterRelease = holder.PrisonRoster.GetTroopCount(hero.CharacterObject);
                if (!hero.IsAlive || hero.IsPrisoner || hero.PartyBelongedToAsPrisoner != null || holder.PrisonRoster.Contains(hero.CharacterObject))
                {
                    FailRelease(r, "Bannerlord did not confirm the agreed release.");
                    return;
                }
                r.Freed = true;
                r.Phase = r.Developer ? "departed" : "freed";
                if (r.Developer) return;
            }
            if (hero?.IsAlive != true || hero.IsPrisoner || Hero.MainHero.IsPrisoner)
            { r.Phase = "departed"; return; }
            if (PlayerEncounter.Current != null) return;
            if (r.Phase == "freed" && !(r.Holder == HolderId(PlayerLocation?.Party)
                || r.Holder == HolderId(captor?.PartyBelongedTo?.Party) && AtHolder(captor.PartyBelongedTo.Party)))
            { r.Phase = "departed"; return; }
            if (r.Phase == "presenting")
            {
                if (!r.Greeted && _nativeOpeningWait > 0) return;
                // A player closing the native meeting has finished it. A failed open can be retried.
                r.Phase = r.Greeted ? "departed" : "freed"; _nativeHandoff = null; return;
            }
            if (r.Phase == "speak")
            {
                r.Phase = "speaking"; _guestInvitation = r;
                var evidence = new JObject { ["eventId"] = r.Operation, ["kind"] = ReignNegotiatedRelease.OpeningKind,
                    ["heroId"] = r.Prisoner, ["playerId"] = r.Player, ["captorId"] = r.Captor,
                    ["captorName"] = captor?.Name?.ToString() ?? "", ["guestDays"] = ReignNegotiatedRelease.GuestDays };
                ReignIndividualChatScreenManager.OpenForHero(hero, new JObject { ["approachOpening"] = true, ["rescueOpening"] = true,
                    ["rescueContext"] = evidence, ["sceneContextDirective"] = "You were freed by agreement with your captor. Speak first. You owe no service. If invited, you may choose a fifteen-day visit before review." },
                    () => ClosedGuestConversation(hero));
                if (!ReignIndividualChatScreenManager.IsOpen) { r.Phase = "speak"; _guestInvitation = null; }
                return;
            }
            var player = new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty, true, true, false, true, true, true);
            var partner = new ConversationCharacterData(hero.CharacterObject, hero.PartyBelongedTo?.Party, true, true, false, true, true, true);
            r.Phase = "presenting"; _nativeHandoff = r; r.Greeted = false; _nativeOpeningWait = 12f;
            try { CampaignMapConversation.OpenConversation(player, partner); }
            catch (Exception ex)
            {
                r.Phase = "freed"; _nativeHandoff = null; _nextReleaseCheck = 5f;
                ReignLog.Warn("Could not open the freed prisoner's native conversation: " + ex.Message);
            }
        }

        private static void FailRelease(AgreedRelease release, string reason)
        {
            release.Phase = "failed"; release.Failure = reason;
            InformationManager.DisplayMessage(new InformationMessage(reason));
        }
    }
}
