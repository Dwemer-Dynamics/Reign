using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.SaveSystem;
using ReignBeta.WorldSimulation.Campaign;
using ReignBeta.WorldSimulation.Events;

namespace ReignBeta.Events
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
        }

        internal void NormalizeLoadedCollections()
        {
            AttendeeHeroStringIds = AttendeeHeroStringIds ?? new List<string>();
            MovedHeroStringIds = MovedHeroStringIds ?? new List<string>();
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
            var venue = GetSettlement();
            return GetAttendees().Where(hero => IsGeneratedWildernessEvent || (venue != null &&
                (IsWedding ? hero.CurrentSettlement == venue && !hero.IsPrisoner :
                    ReignSocialEventsCampaignBehavior.IsSafeAttendee(hero, venue)))).ToList();
        }

        public IEnumerable<Hero> GetAttendees()
        {
            if (AttendeeHeroStringIds == null || AttendeeHeroStringIds.Count == 0)
            {
                yield break;
            }

            var wanted = new HashSet<string>(AttendeeHeroStringIds, System.StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, Hero>(System.StringComparer.OrdinalIgnoreCase);
            foreach (Hero hero in Hero.AllAliveHeroes)
            {
                if (hero != Hero.MainHero && hero?.StringId != null && wanted.Remove(hero.StringId))
                {
                    byId.Add(hero.StringId, hero);
                    if (wanted.Count == 0) break;
                }
            }
            foreach (string id in AttendeeHeroStringIds)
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
