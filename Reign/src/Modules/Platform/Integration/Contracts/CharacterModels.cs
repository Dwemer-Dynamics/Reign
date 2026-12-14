namespace Reign.Client.Platform.Integration
{
    public sealed class ReignHeroGenerationResult
    {
        public bool Ok { get; set; }
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Failed { get; set; }
        public int Total { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    public sealed class ReignCharacterConstructionResult
    {
        public bool Ok { get; set; }
        public int Constructed { get; set; }
        public int Failed { get; set; }
        public int Total { get; set; }
        public int LlmUsed { get; set; }
        public string Error { get; set; } = string.Empty;
    }
}
