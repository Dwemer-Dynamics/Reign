using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Reign.Client.World;
using Reign.Client.Relationships.Integration;

namespace Reign.Client.Platform.Integration
{
    public sealed class ReignDialogueLine
    {
        public string ExchangeId { get; set; } = "";
        public ReignDialogueLine(string speaker, string text, string role, string channel = "in_person", string letterId = "", string threadId = "", string direction = "", double worldDay = 0d)
        {
            Speaker = speaker ?? string.Empty;
            Text = text ?? string.Empty;
            Role = role ?? string.Empty;
            Channel = string.IsNullOrWhiteSpace(channel) ? "in_person" : channel;
            LetterId = letterId ?? string.Empty;
            ThreadId = threadId ?? string.Empty;
            Direction = direction ?? string.Empty;
            WorldDay = worldDay;
        }

        public string Speaker { get; }
        public string Text { get; }
        public string Role { get; }
        public string Channel { get; }
        public string LetterId { get; }
        public string ThreadId { get; }
        public string Direction { get; }
        public double WorldDay { get; }
        public bool IsCorrespondence => string.Equals(Channel, "correspondence", StringComparison.OrdinalIgnoreCase);
        public string DisplaySpeaker => IsCorrespondence
            ? Speaker + " (Letter" + (WorldDay > 0d ? ", Day " + WorldDay.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : string.Empty) + ")"
            : Speaker;
    }

    public sealed class ReignDialogueReply
    {
        public bool Ok { get; set; }
        public string Text { get; set; } = string.Empty;
        public string Emotion { get; set; } = string.Empty;
        public string Intent { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public string EncyclopediaText { get; set; } = string.Empty;
        public string ActionShadowPreview { get; set; } = string.Empty;
        public bool ConceptionGateNeeded { get; set; }
        public ReignConceptionAttemptResult ConceptionAttempt { get; set; }
        // Combined evidence: test directives, then dialogue actions. Read-only for audits.
        public List<ReignWorldActionRecord> QueuedActions { get; set; } = new List<ReignWorldActionRecord>();
        // Test directives only; the sole list the Individual view imports.
        public List<ReignWorldActionRecord> TestDirectiveActions { get; set; } = new List<ReignWorldActionRecord>();
        public long ClientTotalMs { get; set; }
        public string TimingSummary { get; set; } = string.Empty;
        public string CorrelationId { get; set; } = string.Empty;
        public string RequestSceneTurnId { get; set; } = string.Empty;
        public string ConversationSessionId { get; set; } = string.Empty;
        public string ExchangeId { get; set; } = string.Empty;
        public JArray TurnIds { get; set; } = new JArray();
        public JArray SelectedContextPulls { get; set; } = new JArray();
        public JArray ContextBundles { get; set; } = new JArray();
        public JArray MemoryWrites { get; set; } = new JArray();
        public JObject ChancellorDecision { get; set; } = new JObject();
        public JObject RawResponse { get; set; } = new JObject();
    }

    public sealed class ReignConversationFinishResult
    {
        public bool Ok { get; set; }
        public string SessionId { get; set; } = string.Empty;
        public string SceneSummaryId { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public JObject Raw { get; set; } = new JObject();
    }

    public sealed class ReignEventReply
    {
        public bool Ok { get; set; }
        public string HeroStringId { get; set; } = string.Empty;
        public string CorrelationId { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string Participation { get; set; } = "speak";
        public string ReactionTargetHeroStringId { get; set; } = string.Empty;
        public string Emotion { get; set; } = string.Empty;
        public string Intent { get; set; } = string.Empty;
        public string RelationshipSignal { get; set; } = string.Empty;
        public JArray RelationshipAssessments { get; set; } = new JArray();
        public JArray SelectedContextPulls { get; set; } = new JArray();
        public JArray ContextBundles { get; set; } = new JArray();
        public JArray QueuedActions { get; set; } = new JArray();
        public JObject RawResponse { get; set; } = new JObject();
        public string Error { get; set; } = string.Empty;
        public string EncyclopediaText { get; set; } = string.Empty;
        public long ClientTotalMs { get; set; }
        public string TimingSummary { get; set; } = string.Empty;
    }

    public sealed class ReignPartyChatReply
    {
        public bool Ok { get; set; }
        public string SpeakerHeroStringId { get; set; } = string.Empty;
        public string SpeakerName { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string Emotion { get; set; } = string.Empty;
        public string Intent { get; set; } = string.Empty;
        public string RelationshipSignal { get; set; } = string.Empty;
        public JArray RelationshipAssessments { get; set; } = new JArray();
        public string Participation { get; set; } = "speak";
        public string ReactionTargetHeroStringId { get; set; } = string.Empty;
        public string PrivateAudienceHeroStringId { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public string EncyclopediaText { get; set; } = string.Empty;
        public string CorrelationId { get; set; } = string.Empty;
        public string ConversationSessionId { get; set; } = string.Empty;
        public string ExchangeId { get; set; } = string.Empty;
        public JArray SelectedContextPulls { get; set; } = new JArray();
        public JArray QueuedActions { get; set; } = new JArray();
        public long ClientTotalMs { get; set; }
        public string TimingSummary { get; set; } = string.Empty;
        public JObject RawResponse { get; set; } = new JObject();
    }
}
