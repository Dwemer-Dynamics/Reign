using ReignPortraits;

namespace Reign.Client.Platform.Integration
{
    public sealed class ReignPortraitGenerationResult
    {
        public bool Ok { get; set; }
        public byte[] ImageBytes { get; set; }
        public string Provider { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Adapter { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public long ClientTotalMs { get; set; }
        public long ServerDurationMs { get; set; }
        public string TimingSummary { get; set; } = string.Empty;
        public string ProductSchema { get; set; } = string.Empty;
        public int ProductVersion { get; set; }
        public bool ProductAccepted { get; set; }
        public int PortraitWidth { get; set; }
        public int PortraitHeight { get; set; }
        public int SourceWidth { get; set; }
        public int SourceHeight { get; set; }
        public string PortraitSha256 { get; set; } = string.Empty;
        public string SourceSha256 { get; set; } = string.Empty;
        public string PromptSha256 { get; set; } = string.Empty;
        public string EffectivePrompt { get; set; } = string.Empty;
        public string PortraitProductReceiptJson { get; set; } = string.Empty;
        public string PortraitInputJson { get; set; } = string.Empty;
        public byte[] SourceImageBytes { get; set; }
        public PortraitFaceFocus FaceFocus { get; set; }
        public string GenerationOperationId { get; set; } = string.Empty;
        internal string WireOperationId { get; set; } = string.Empty;
        internal string WireCampaignId { get; set; } = string.Empty;
        internal string WireHeroId { get; set; } = string.Empty;
        internal string WireCacheKey { get; set; } = string.Empty;
        public string GenerationStatus { get; set; } = string.Empty;
        public bool GenerationMayStillComplete { get; set; }
        public bool Recovered { get; set; }
    }
}
