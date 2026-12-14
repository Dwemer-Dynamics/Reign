using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Government;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using Reign.Client.Government.Domain;
using Reign.Client.Persistence.Save;
using Reign.Client.Platform.Runtime;
using Reign.Client.WorldSimulation.Rulers;

namespace Reign.Client.Government.Campaign
{
    public sealed class ReignGovernmentAttendanceRecord
    {
        public string BusinessId { get; set; } = "";
        public string HeroStringId { get; set; } = "";
        public string Status { get; set; } = "absent";
        public string Reason { get; set; } = "";
        public string HostSettlementStringId { get; set; } = "";
        public string OriginalSettlementStringId { get; set; } = "";
        public string HomeSettlementStringId { get; set; } = "";
        public string ConstituencySettlementStringId { get; set; } = "";
        public string RulerHeroStringId { get; set; } = "";
        public bool Moved { get; set; }
        public bool Released { get; set; }
        public bool Returning { get; set; }
    }

    public sealed partial class ReignGovernmentCampaignBehavior
    {
        internal List<ReignGovernmentAttendanceRecord> _governmentAttendance = new List<ReignGovernmentAttendanceRecord>();
        private List<string> _governmentHearingChunks = new List<string>();
        public long GovernmentAttendanceRevision { get; private set; }
        public bool IsGovernmentAttendanceReserved(Hero hero)
        {
            Settlement settlement = hero?.CurrentSettlement;
            if (settlement == null) return false;
            Kingdom kingdom = settlement.OwnerClan?.Kingdom;
            return _governmentAttendance.Any(lease => Same(lease.HeroStringId, hero.StringId)
                && Same(lease.HostSettlementStringId, settlement.StringId)
                && IsCurrentAttendanceReservation(lease, kingdom, GovernmentCapital(kingdom)))
                && GovernmentAttendanceBlock(hero, false).Length == 0;
        }

        private static bool NeedsGovernmentAttendance(ReignGovernmentBusinessRecord record) =>
            record?.Status == "presented" || record?.Status == "hearing";

        private static string AttendanceRulerId(Kingdom kingdom) =>
            ReignRulerCampaignBehavior.PlayerRules(kingdom) ? Hero.MainHero.StringId : kingdom?.Leader?.StringId ?? "";

        private static bool AttendanceSeatBelongsToKingdom(ReignGovernmentSeatRecord seat, Kingdom kingdom)
        {
            if (seat.SeatSourceValue == (int)ReignGovernmentSeatSource.LandholdingClanLeader)
            {
                Clan clan = FindClan(seat.ClanStringId);
                return clan != null && clan.Kingdom == kingdom && Same(clan.Leader?.StringId, seat.HeroStringId);
            }
            return !string.IsNullOrEmpty(seat.SettlementStringId)
                && Settlement.Find(seat.SettlementStringId)?.MapFaction == kingdom;
        }

        private bool AttendanceBindingMatches(ReignGovernmentAttendanceRecord lease, ReignGovernmentBusinessRecord record,
            Kingdom kingdom, Settlement capital) =>
            capital != null && NeedsGovernmentAttendance(record) && Same(record.KingdomStringId, kingdom.StringId)
            && Same(lease.HostSettlementStringId, capital.StringId)
            && Same(lease.RulerHeroStringId, AttendanceRulerId(kingdom))
            && _seats.Any(seat => Same(seat.KingdomStringId, record.KingdomStringId) && Same(seat.HeroStringId, lease.HeroStringId)
                && (string.IsNullOrEmpty(lease.ConstituencySettlementStringId)
                    || Same(seat.SettlementStringId, lease.ConstituencySettlementStringId))
                && AttendanceSeatBelongsToKingdom(seat, kingdom));

        private bool IsCurrentAttendanceReservation(ReignGovernmentAttendanceRecord lease, Kingdom kingdom, Settlement capital) =>
            !lease.Released && !lease.Returning
            && AttendanceBindingMatches(lease, _business.FirstOrDefault(record => Same(record.BusinessId, lease.BusinessId)), kingdom, capital);

        private bool QualifiesAsConstituencyResident(Hero hero, Settlement settlement, Kingdom kingdom)
        {
            if (hero == null || settlement == null || kingdom == null) return false;
            bool nativeResident = settlement.Notables.Contains(hero);
            if (!hero.IsNotable) return nativeResident;
            var visits = new List<GovernmentResidenceLease>();
            foreach (var lease in _governmentAttendance.Where(x => !x.Released && Same(x.HeroStringId, hero.StringId)))
            {
                var business = _business.FirstOrDefault(x => Same(x.BusinessId, lease.BusinessId));
                if (business == null) continue;
                string constituency = lease.ConstituencySettlementStringId;
                if (string.IsNullOrEmpty(constituency))
                {
                    // Older saves did not capture the seat explicitly. Recover it
                    // only from the same incumbent's recorded original/home place.
                    var homes = _participation.Constituencies.Where(x => x.KingdomId == business.KingdomStringId
                        && x.IncumbentId == hero.StringId && x.SettlementId.Length > 0
                        && (x.SettlementId == lease.OriginalSettlementStringId || x.SettlementId == lease.HomeSettlementStringId))
                        .Select(x => x.SettlementId).Distinct(StringComparer.Ordinal).ToList();
                    constituency = homes.Count == 1 ? homes[0] : "";
                }
                visits.Add(new GovernmentResidenceLease { HeroId = lease.HeroStringId, KingdomId = business.KingdomStringId,
                    HostSettlementId = lease.HostSettlementStringId, ConstituencySettlementId = constituency });
            }
            return GovernmentAttendanceResidencePolicy.Qualifies(hero.StringId, kingdom.StringId, settlement.StringId,
                hero.CurrentSettlement?.StringId ?? "", nativeResident, visits);
        }

        public IReadOnlyList<Hero> GetAttendingGovernmentHeroes(Settlement settlement)
        {
            Kingdom kingdom = settlement?.OwnerClan?.Kingdom;
            if (settlement == null || GovernmentCapital(kingdom) != settlement
                || !_business.Any(record => Same(record.KingdomStringId, kingdom.StringId) && NeedsGovernmentAttendance(record)))
                return Array.Empty<Hero>();
            return GetSeats(kingdom.StringId).Where(seat => AttendanceSeatBelongsToKingdom(seat, kingdom))
                .Select(seat => seat.HeroStringId).Distinct(StringComparer.OrdinalIgnoreCase).Select(FindHero)
                .Where(hero => hero != null && hero.CurrentSettlement == settlement && GovernmentAttendanceBlock(hero, false).Length == 0
                    && !_governmentAttendance.Any(lease => !lease.Released && Same(lease.HeroStringId, hero.StringId)
                        && !IsCurrentAttendanceReservation(lease, kingdom, settlement))).ToList();
        }

        private void RegisterGovernmentAttendanceEvents()
        {
            BusinessChanged += OnAttendanceBusinessChanged;
            CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, TickGovernmentAttendance);
            CampaignEvents.OnSiegeEventEndedEvent.AddNonSerializedListener(this, OnGovernmentAttendanceSiegeEnded);
            CampaignEvents.CanMoveToSettlementEvent.AddNonSerializedListener(this, OnGovernmentCanMoveToSettlement);
        }

        private void SyncGovernmentHearingData(IDataStore store)
        {
            if (store.IsSaving)
            {
                PruneReleasedGovernmentAttendance();
                _governmentHearingChunks = ReignSavePayloadCodec.Encode(BuildGovernmentHearingPersistenceSnapshot().ToString(Formatting.None));
            }
            store.SyncData("_reignGovernment_hearingChunks_v1", ref _governmentHearingChunks);
            if (!store.IsLoading) return;
            JObject state = _governmentHearingChunks == null || _governmentHearingChunks.Count == 0 ? new JObject()
                : JObject.Parse(ReignSavePayloadCodec.Decode(_governmentHearingChunks));
            _governmentAttendance = state["attendance"]?.ToObject<List<ReignGovernmentAttendanceRecord>>() ?? new List<ReignGovernmentAttendanceRecord>();
            _governmentCommitments = state["commitments"]?.ToObject<List<ReignGovernmentCommitmentRecord>>() ?? new List<ReignGovernmentCommitmentRecord>();
            _governmentConversationTurns.Clear();
            GovernmentAttendanceRevision++;
        }

        public JObject BuildGovernmentHearingPersistenceSnapshot() => new JObject
        {
            ["attendance"] = JArray.FromObject(_governmentAttendance),
            ["commitments"] = JArray.FromObject(_governmentCommitments)
        };

        internal Settlement GovernmentCapital(Kingdom kingdom)
        {
            if (kingdom == null || kingdom.IsEliminated) return null;
            Settlement capital = ReignRulerCampaignBehavior.GovernmentSeat(kingdom);
            return capital?.IsFortification == true && !capital.IsUnderSiege && capital.OwnerClan?.Kingdom == kingdom ? capital : null;
        }

        internal bool PlayerAttendsGovernment(Kingdom kingdom, Settlement capital) =>
            capital != null && ReignRulerCampaignBehavior.PlayerRules(kingdom)
            && Hero.MainHero.CurrentSettlement == capital && GovernmentAttendanceBlock(Hero.MainHero, false).Length == 0;

        private string GovernmentAttendanceBlock(Hero hero, bool requiresRelocation = true)
        {
            if (hero == null || !hero.IsAlive || !hero.IsActive || hero.IsDisabled) return "Unavailable";
            if (hero.IsPrisoner) return "Captive";
            if (hero.PartyBelongedTo?.Army != null) return "Serving with an army";
            if (hero.IsTraveling || hero.PartyBelongedTo?.MapEvent != null) return "On campaign or travelling";
            if (requiresRelocation && hero.PartyBelongedTo != null) return "On campaign or travelling";
            if (!requiresRelocation && (hero.CurrentSettlement == null || hero.CurrentSettlement.IsUnderSiege)) return "Away or occupied by a siege";
            if (requiresRelocation && hero.GovernorOf != null) return "Serving as governor";
            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
            if (hero.Issue != null || campaign?.QuestManager?.IsQuestGiver(hero) == true
                || campaign?.QuestManager?.TrackedObjects?.ContainsKey(hero) == true
                || campaign?.IssueManager?.IssueSolvingCompanionList?.Contains(hero) == true) return "Occupied with another duty";
#if !REIGN_EXCLUDE_COURT
            var court = ReignServices.Court;
            if (court != null && (court.IsNobleVisitorReserved(hero) || court.HasConflictingGovernmentAttendanceDuty(hero, requiresRelocation)
                || requiresRelocation && (court.Offices.Any(x => x.IsActive && Same(x.HeroStringId, hero.StringId))
                || court.Regents.Any(x => x.IsActive && Same(x.HeroStringId, hero.StringId))
                || court.Ambassadors.Any(x => x.Status != "recalled" && Same(x.HeroStringId, hero.StringId))
                || court.ForeignAmbassadors.Any(x => x.IsActive && Same(x.HeroStringId, hero.StringId))))) return "Assigned to another court duty";
#endif
            return "";
        }

        public IReadOnlyList<ReignGovernmentAttendanceRecord> GetBusinessAttendance(string businessId)
        {
            var record = _business.FirstOrDefault(x => Same(x.BusinessId, businessId));
            if (record == null) return new List<ReignGovernmentAttendanceRecord>();
            Settlement capital = GovernmentCapital(FindKingdom(record.KingdomStringId));
            return GetSeats(record.KingdomStringId).Select(seat =>
            {
                Hero hero = FindHero(seat.HeroStringId);
                string reason = GovernmentAttendanceBlock(hero, false);
                bool present = reason.Length == 0 && capital != null && hero.CurrentSettlement == capital;
                return new ReignGovernmentAttendanceRecord { BusinessId = businessId, HeroStringId = seat.HeroStringId,
                    Status = present ? "present" : "absent", HostSettlementStringId = capital?.StringId ?? "",
                    Reason = present ? "At the capital" : reason.Length > 0 ? reason : capital == null ? "No safe designated capital" : "Away from the capital" };
            }).ToList();
        }

        public bool CanDiscussGovernmentBusinessPrivately(string businessId, string heroId, out string reason)
        {
            var record = _business.FirstOrDefault(x => Same(x.BusinessId, businessId));
            Hero hero = FindHero(heroId);
            reason = "The member is not available for a private conversation about this matter.";
            if (record == null) return false;
            string blocked = GovernmentAttendanceBlock(hero, false);
            bool eligible = GovernmentPrivateConversationEligibility.CanDiscuss(
                GovernmentBusinessRules.CanRecommend(record.Status),
                !string.IsNullOrEmpty(record.VotesJson) && record.VotesJson != "[]",
                FindKingdom(record.KingdomStringId)?.Leader == Hero.MainHero,
                GetSeats(record.KingdomStringId).Any(x => Same(x.HeroStringId, heroId)),
                hero?.CurrentSettlement != null && hero.CurrentSettlement == Hero.MainHero?.CurrentSettlement,
                blocked.Length > 0);
            if (!eligible) { if (blocked.Length > 0) reason = blocked; return false; }
            reason = ""; return true;
        }

        private void OnAttendanceBusinessChanged(ReignGovernmentBusinessRecord record)
        {
            if (GovernmentBusinessRules.IsClosed(record.Status)) { NotifyGovernmentBusinessClosed(record); return; }
            if (!NeedsGovernmentAttendance(record)) return;
            Kingdom kingdom = FindKingdom(record.KingdomStringId);
            Settlement capital = GovernmentCapital(kingdom);
            if (capital == null) return;
            foreach (var seat in GetSeats(record.KingdomStringId))
            {
                if (!AttendanceSeatBelongsToKingdom(seat, kingdom)) continue;
                Hero hero = FindHero(seat.HeroStringId);
                if (hero == null || hero == Hero.MainHero) continue;
                var active = _governmentAttendance.Where(lease => !lease.Released && Same(lease.HeroStringId, seat.HeroStringId)).ToList();
                if (active.Any(lease => Same(lease.BusinessId, record.BusinessId)
                    || !IsCurrentAttendanceReservation(lease, kingdom, capital))
                    || (active.Count > 0 && hero.CurrentSettlement != capital)
                    || GovernmentAttendanceBlock(hero).Length > 0) continue;
                var shared = active.FirstOrDefault(lease => lease.Moved);
                var lease = new ReignGovernmentAttendanceRecord { BusinessId = record.BusinessId, HeroStringId = hero.StringId,
                    HostSettlementStringId = capital.StringId, OriginalSettlementStringId = shared?.OriginalSettlementStringId ?? hero.CurrentSettlement?.StringId ?? "",
                    HomeSettlementStringId = shared?.HomeSettlementStringId ?? hero.HomeSettlement?.StringId ?? "",
                    ConstituencySettlementStringId = seat.SettlementStringId ?? "", RulerHeroStringId = AttendanceRulerId(kingdom) };
                // A hearing can close its venue repeatedly. Retain one row per hearing and seat.
                _governmentAttendance.RemoveAll(prior => prior.Released && Same(prior.BusinessId, record.BusinessId)
                    && Same(prior.HeroStringId, hero.StringId));
                _governmentAttendance.Add(lease);
                GovernmentAttendanceRevision++;
                try
                {
                    bool requiresMove = hero.CurrentSettlement != capital;
                    if (requiresMove) TeleportHeroAction.ApplyImmediateTeleportToSettlement(hero, capital);
                    lease.Moved = shared?.Moved == true || requiresMove && hero.CurrentSettlement == capital;
                    lease.Status = hero.CurrentSettlement == capital ? "present" : "absent";
                    lease.Reason = lease.Status == "present" ? "Attending the government session" : "Native arrival could not be confirmed";
                }
                catch (Exception ex) { lease.Moved = hero.CurrentSettlement == capital; lease.Reason = "Arrival failed: " + ex.Message; }
            }
        }

        private void OnGovernmentCanMoveToSettlement(Hero hero, ref bool result)
        {
            if (result && IsGovernmentAttendanceReserved(hero)) result = false;
        }

        private void OnGovernmentAttendanceSiegeEnded(SiegeEvent siege)
        {
            Settlement settlement = siege?.BesiegedSettlement;
            Kingdom kingdom = settlement?.OwnerClan?.Kingdom;
            if (settlement != null && GovernmentCapital(kingdom) == settlement) RefreshCapitalAttendance(kingdom);
        }

        internal void RefreshCapitalAttendance(Kingdom kingdom)
        {
            if (kingdom != null) TickGovernmentAttendance(kingdom);
        }

        private void TickGovernmentAttendance() => TickGovernmentAttendance(null);

        private void TickGovernmentAttendance(Kingdom onlyKingdom)
        {
            foreach (var lease in _governmentAttendance.Where(x => !x.Released).ToList())
            {
                var record = _business.FirstOrDefault(x => Same(x.BusinessId, lease.BusinessId));
                var kingdom = FindKingdom(record?.KingdomStringId);
                if (onlyKingdom != null && kingdom != onlyKingdom) continue;
                Settlement capital = GovernmentCapital(kingdom);
                Hero hero = FindHero(lease.HeroStringId);
                if (lease.Returning || !AttendanceBindingMatches(lease, record, kingdom, capital)
                    || hero?.CurrentSettlement != capital || GovernmentAttendanceBlock(hero).Length > 0)
                    ReturnGovernmentAttendee(lease);
            }

            // Native siege teardown can notify before the venue is safe. The daily pass
            // also revisits open hearings whose earlier attendees have already returned.
            foreach (var record in _business.Where(record => NeedsGovernmentAttendance(record)
                && (onlyKingdom == null || Same(record.KingdomStringId, onlyKingdom.StringId))).ToList())
                OnAttendanceBusinessChanged(record);
            if (onlyKingdom == null) PruneReleasedGovernmentAttendance();
        }

        private void PruneReleasedGovernmentAttendance()
        {
            var retainedBusinessIds = new HashSet<string>(_business.Select(record => record.BusinessId), StringComparer.OrdinalIgnoreCase);
            if (_governmentAttendance.RemoveAll(lease => lease.Released && !retainedBusinessIds.Contains(lease.BusinessId)) > 0)
                GovernmentAttendanceRevision++;
        }

        private void NotifyGovernmentBusinessClosed(ReignGovernmentBusinessRecord record)
        {
            foreach (var lease in _governmentAttendance.Where(x => !x.Released && Same(x.BusinessId, record.BusinessId)).ToList()) ReturnGovernmentAttendee(lease);
            foreach (var commitment in _governmentCommitments.Where(x => Same(x.BusinessId, record.BusinessId) && x.Status == "active")) commitment.Status = "concluded";
        }

        private void ReturnGovernmentAttendee(ReignGovernmentAttendanceRecord lease)
        {
            GovernmentAttendanceRevision++;
            lease.Returning = true;
            Hero hero = FindHero(lease.HeroStringId);
            string blocked = GovernmentAttendanceBlock(hero);
            var action = GovernmentAttendanceReturnPolicy.Decide(lease.Moved,
                hero != null && hero.IsAlive && hero.IsActive && !hero.IsDisabled,
                hero?.CurrentSettlement != null && !string.IsNullOrWhiteSpace(lease.HostSettlementStringId)
                    && Same(hero.CurrentSettlement.StringId, lease.HostSettlementStringId), blocked.Length > 0);
            if (action == GovernmentAttendanceReturnAction.Release)
            { lease.Released = true; lease.Reason = "Released to current duties"; return; }
            if (action == GovernmentAttendanceReturnAction.Defer)
            { lease.Reason = "Return deferred: " + blocked; return; }
            Settlement host = hero.CurrentSettlement;
            Kingdom hostKingdom = host.OwnerClan?.Kingdom;
            if (GovernmentCapital(hostKingdom) == host && _governmentAttendance.Any(other => other != lease
                && Same(other.HeroStringId, lease.HeroStringId) && IsCurrentAttendanceReservation(other, hostKingdom, host)))
            { lease.Released = true; lease.Reason = "Remaining for another hearing"; return; }
            var kingdom = hero.Clan?.Kingdom ?? hero.HomeSettlement?.OwnerClan?.Kingdom;
            Func<Settlement, bool> safe = s => s != null && !s.IsUnderSiege && s.OwnerClan?.Kingdom != null && kingdom != null && !kingdom.IsAtWarWith(s.OwnerClan.Kingdom);
            Settlement target = Settlement.Find(lease.OriginalSettlementStringId);
            if (!safe(target)) target = Settlement.Find(lease.HomeSettlementStringId);
            if (!safe(target)) target = Settlement.All.Where(x => (x.IsTown || x.IsCastle) && safe(x)).OrderBy(x => x.StringId, StringComparer.Ordinal).FirstOrDefault();
            if (target == null) { lease.Released = true; lease.Reason = "No safe return; released to native movement"; return; }
            try
            {
                TeleportHeroAction.ApplyImmediateTeleportToSettlement(hero, target);
                lease.Released = hero.CurrentSettlement == target;
                lease.Reason = lease.Released ? "Returned after the hearing" : "Return pending";
            }
            catch (Exception ex) { lease.Reason = "Return pending: " + ex.Message; }
        }
    }
}
