using System.Collections.Generic;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;

namespace Reign.Client.Platform.Integration
{
    public sealed class ReignGeneratedWildernessRequest
    {
        public string TerrainKey { get; set; } = "plain";
        public string LocationText { get; set; } = "on the road";
        public string TimeOfDayText { get; set; } = "unknown time of day";
        public string ExternalHeroId { get; set; } = string.Empty;
        public string ExternalContext { get; set; } = string.Empty;
        public List<ReignGeneratedWildernessParticipant> Participants { get; set; } = new List<ReignGeneratedWildernessParticipant>();
        public List<ReignRecentWildernessEvent> RecentEvents { get; set; } = new List<ReignRecentWildernessEvent>();
    }

    public sealed class ReignRecentWildernessEvent
    {
        [JsonProperty("varietyKey")]
        public string VarietyKey { get; set; } = string.Empty;
        [JsonProperty("title")]
        public string Title { get; set; } = string.Empty;
        [JsonProperty("approachDescription")]
        public string ApproachDescription { get; set; } = string.Empty;
        [JsonProperty("openingText")]
        public string OpeningText { get; set; } = string.Empty;
    }

    public sealed class ReignGeneratedWildernessParticipant
    {
        public Hero Hero { get; set; }
        public string Role { get; set; } = string.Empty;
        public bool IsOutsideNpc { get; set; }
    }

    public sealed class ReignGeneratedWildernessScenario
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string VarietyKey { get; set; } = string.Empty;
        public string InitiatorHeroStringId { get; set; } = string.Empty;
        public string ApproachDescription { get; set; } = string.Empty;
        public string OpeningText { get; set; } = string.Empty;
        public string PlayerHook { get; set; } = string.Empty;
        public List<string> ParticipantHeroIds { get; set; } = new List<string>();
        public string ExternalHeroId { get; set; } = string.Empty;
        public string ExternalContext { get; set; } = string.Empty;
        public string TerrainKey { get; set; } = string.Empty;
        public string EmotionalPressure { get; set; } = string.Empty;
        public string SurfaceClues { get; set; } = string.Empty;
        public string HiddenContext { get; set; } = string.Empty;
        public string DiscoveryRoutes { get; set; } = string.Empty;
        public long ClientTotalMs { get; set; }
        public string TimingSummary { get; set; } = string.Empty;
    }
}
