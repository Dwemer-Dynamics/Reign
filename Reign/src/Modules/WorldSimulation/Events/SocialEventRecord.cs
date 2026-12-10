using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.SaveSystem;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.WorldSimulation.Events;

namespace Reign.Client.Events
{
    public class SocialEventRecord
    {
        [SaveableField(1)]
        public string EventId;

        [SaveableField(2)]
        public string TemplateId;

        [SaveableField(3)]
        public string DisplayName;

        [SaveableField(4)]
        public string SettlementStringId;

        [SaveableField(5)]
        public string HostHeroStringId;

        [SaveableField(6)]
        public List<string> AttendeeHeroStringIds;

        [SaveableField(7)]
        public float AnnouncementDay;

        [SaveableField(8)]
        public float ExpiresDay;

        [SaveableField(9)]
        public int RequiredPlayerClanTier;

        [SaveableField(10)]
        public int StatusValue;

        [SaveableField(11)]
        public bool AnnouncementSent;

        [SaveableField(12)]
        public List<string> MovedHeroStringIds;

        [SaveableField(13)]
        public bool IsGeneratedWildernessEvent;

        [SaveableField(14)]
        public string GeneratedTerrainKey;

        [SaveableField(15)]
        public string GeneratedLocationText;

        [SaveableField(16)]
        public string GeneratedTitle;

        [SaveableField(17)]
        public string GeneratedApproachText;

        [SaveableField(18)]
        public string GeneratedOpeningText;

        [SaveableField(19)]
        public string GeneratedPlayerHook;

        [SaveableField(20)]
        public string GeneratedExternalHeroStringId;

        [SaveableField(21)]
        public string GeneratedExternalContextText;

        [SaveableField(22)]
        public string GeneratedEmotionalPressure;

        [SaveableField(23)]
        public string GeneratedSurfaceClues;

        [SaveableField(24)]
        public string GeneratedHiddenContext;

        [SaveableField(25)]
        public string GeneratedDiscoveryRoutes;

        [SaveableField(26)]
        public string GeneratedTimeOfDayText;

        [SaveableField(27)]
        public string GeneratedVarietyKey;

        [SaveableField(28)]
        public string GeneratedInitiatorHeroStringId;

        [SaveableField(29)]
        public List<string> TournamentParticipantHeroStringIds;

        // Legacy invitation state is retained for saves from the arrival-roll implementation.
        [SaveableField(30)]
        public bool TavernInvitationArrivalRolled;

        [SaveableField(31)]
        public bool TavernInvitationBreakRolled;

        [SaveableField(32)]
        public bool TavernInvitationAdmitted;

        [SaveableField(33)]
        public int TavernInvitationProgress;

        [SaveableField(34)]
        public int TavernInvitationRolledProgress;

        [SaveableField(35)]
        public List<string> TavernInvitationDeliveredHeroStringIds;

        // These are transient ceremony metadata, rebuilt from the wedding ledger.
        // Native save loading bypasses constructors and leaves them absent on
        // ordinary saved events. Never rely on a field initializer here.
        private string _weddingId;
        private string _weddingCustoms;
        public string WeddingId { get => _weddingId ?? string.Empty; set => _weddingId = value ?? string.Empty; }
        public string WeddingCustoms { get => _weddingCustoms ?? string.Empty; set => _weddingCustoms = value ?? string.Empty; }
        public bool IsWedding => !string.IsNullOrEmpty(WeddingId);
        public int WeddingRosterCount;

        public SocialEventRecord()
        {
            AttendeeHeroStringIds = new List<string>();
            MovedHeroStringIds = new List<string>();
            TournamentParticipantHeroStringIds = new List<string>();
        }

        internal void NormalizeLoadedCollections()
        {
            AttendeeHeroStringIds = AttendeeHeroStringIds ?? new List<string>();
            MovedHeroStringIds = MovedHeroStringIds ?? new List<string>();
            TournamentParticipantHeroStringIds = TournamentParticipantHeroStringIds ?? new List<string>();
            TavernInvitationRolledProgress = Math.Max(0, TavernInvitationRolledProgress);
            TavernInvitationProgress = Math.Max(TavernInvitationRolledProgress, TavernInvitationProgress);
            TavernInvitationDeliveredHeroStringIds = (TavernInvitationDeliveredHeroStringIds ?? new List<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public SocialEventStatus Status
        {
            get { return (SocialEventStatus)StatusValue; }
            set { StatusValue = (int)value; }
        }

        public bool IsOpen(float campaignDay)
        {
            return Status == SocialEventStatus.Pending && (IsDeferredWildernessEvent || campaignDay <= ExpiresDay);
        }

        // This state uses the existing native-save fields; waiting in town must
        // not consume the wilderness event's presentation window.
        public bool IsDeferredWildernessEvent => IsGeneratedWildernessEvent
            && Status == SocialEventStatus.Pending && !AnnouncementSent
            && (EventId ?? string.Empty).StartsWith("reign_wilderness_", System.StringComparison.Ordinal);

        public bool HasTimedOut(float campaignDay)
        {
            return Status == SocialEventStatus.Pending && !IsDeferredWildernessEvent && campaignDay > ExpiresDay;
        }

        public Settlement GetSettlement()
        {
            return Settlement.All.FirstOrDefault(x => x.StringId == SettlementStringId);
        }

        public Hero GetHost()
        {
            return Hero.AllAliveHeroes.FirstOrDefault(x => x.StringId == HostHeroStringId);
        }

        public Hero GetGeneratedExternalHero()
        {
            return string.IsNullOrWhiteSpace(GeneratedExternalHeroStringId)
                ? null
                : Hero.AllAliveHeroes.FirstOrDefault(x => x.StringId == GeneratedExternalHeroStringId);
        }

        public bool IsGeneratedExternalHero(Hero hero)
        {
            return IsGeneratedWildernessEvent
                && hero != null
                && !string.IsNullOrWhiteSpace(GeneratedExternalHeroStringId)
                && hero.StringId == GeneratedExternalHeroStringId;
        }

        internal List<Hero> GetPresentAttendees()
        {
            if (IsGeneratedWildernessEvent) return GetAttendees().ToList();
            var venue = GetSettlement();
            if (venue == null) return new List<Hero>();
            if (IsWedding) return GetAttendees().Where(hero => hero.CurrentSettlement == venue && !hero.IsPrisoner).ToList();

            bool tournament = ReignSocialEventsCampaignBehavior.IsTournamentCelebrationRecord(this);
            var fighters = tournament && TournamentParticipantHeroStringIds?.Count > 0
                ? new HashSet<string>(TournamentParticipantHeroStringIds, StringComparer.OrdinalIgnoreCase)
                : null;
            return GetAttendees().Where(hero =>
                ReignSocialEventsCampaignBehavior.IsSafeAttendee(hero, venue, tournament)
                || (fighters?.Contains(hero.StringId) == true && ReignSocialEventsCampaignBehavior.CanAttendSocialEvent(hero)))
                .ToList();
        }

        public IEnumerable<Hero> GetAttendees() => ResolveAttendees(AttendeeHeroStringIds);

        internal IEnumerable<Hero> GetTournamentParticipants() => ResolveAttendees(TournamentParticipantHeroStringIds);

        private static IEnumerable<Hero> ResolveAttendees(List<string> attendeeIds)
        {
            if (attendeeIds == null || attendeeIds.Count == 0)
            {
                yield break;
            }

            var wanted = new HashSet<string>(attendeeIds, StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, Hero>(StringComparer.OrdinalIgnoreCase);
            foreach (Hero hero in Hero.AllAliveHeroes)
            {
                if (hero != Hero.MainHero && hero?.StringId != null && wanted.Remove(hero.StringId))
                {
                    byId.Add(hero.StringId, hero);
                    if (wanted.Count == 0) break;
                }
            }
            foreach (string id in attendeeIds)
            {
                if (id != null && byId.TryGetValue(id, out Hero hero))
                {
                    byId.Remove(id);
                    yield return hero;
                }
            }
        }
    }
}
