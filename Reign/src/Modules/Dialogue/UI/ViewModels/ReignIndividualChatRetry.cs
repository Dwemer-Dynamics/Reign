using System;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Actions;
using Reign.Core.Contracts.Dialogue;
using Reign.Client.Campaign;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using Reign.Client.Dialogue.Runtime;
using Reign.Client.Platform.Integration;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Dialogue.UI
{
    public sealed partial class ReignIndividualChatScreenVM
    {
        private readonly ConversationRetryState _failedTurn = new ConversationRetryState();
        private ActionAgreement _failedActionDraft;
        private string _failedSightingSubjectId;
        private string _failedPlayerPromptLabel = "";
        private JObject _failedRecoveredInput;
        private object _failedCampaignInstance;
        private string _generationErrorStatus = "";
        private JArray _recoverableInputs = new JArray();
        private readonly ReignRecoveredDraftReview _recoveredDraftReview = new ReignRecoveredDraftReview();

        private string ConversationRetryScope => string.Join("|", ReignServerClient.GetCampaignId(),
            ReignServices.WorldHistory?.TimelineId ?? "main", Hero.MainHero?.StringId ?? "",
            _hero?.StringId ?? "", _conversationContext.Value<string>("sessionId") ?? "", ConversationGeneration);

        [DataSourceProperty]
        public string SendButtonText
        {
            get
            {
                if (!InputEnabled) return "Send";
                if (HasAcceptedNpcInvitation || HasPendingNpcLifeOpening) return "Retry";
                if (!string.IsNullOrWhiteSpace(InputText)) return "Send";
                if (_failedTurn.HasPending) return "Retry";
                if (_recoverableInputs.Count > 0) return "Recover";
                return CanOfferApproach ? "Approach" : "Send";
            }
        }

        private bool TryRecoverSavedInput()
        {
            if (_failedTurn.HasPending || _recoverableInputs.Count == 0 || IsBusy || IsPregnancyWarningVisible
                || !string.IsNullOrWhiteSpace(InputText)) return false;
            var draft = _recoverableInputs[0] as JObject;
            string restored = _recoveredDraftReview.Restore(draft, string.IsNullOrWhiteSpace(InputText), DateTime.UtcNow);
            if (restored == null) return false;
            InputText = restored;
            BusyText = "Earlier delivery is unconfirmed. Review the draft; Send submits a new message and can repeat actions.";
            return true;
        }

        private void ClearFailedConversationTurn()
        {
            _failedTurn.Clear(); _failedActionDraft = null; _failedCampaignInstance = null; _failedRecoveredInput = null;
            _failedSightingSubjectId = null;
            _failedPlayerPromptLabel = "";
            _generationErrorStatus = "";
            OnPropertyChanged(nameof(SendButtonText));
        }

        private void RetainFailedConversationTurn(string text, string correlation, string sceneTurn,
            string scope, object campaign, ActionAgreement draft, string error, JObject recoveredInput = null,
            string pickedLocalSightingSubjectId = null, string playerPromptLabel = "")
        {
            if (_isFinalized || campaign != TaleWorlds.CampaignSystem.Campaign.Current || scope != ConversationRetryScope)
            { ClearFailedConversationTurn(); return; }
            _failedTurn.Failed(new ConversationRetryTurn(scope, text, correlation, sceneTurn));
            _failedActionDraft = draft == null ? null : Reign.Client.Actions.ReignActionService.Copy(draft);
            _failedSightingSubjectId = pickedLocalSightingSubjectId;
            _failedPlayerPromptLabel = playerPromptLabel;
            _failedRecoveredInput = recoveredInput == null ? null : (JObject)recoveredInput.DeepClone();
            _failedCampaignInstance = campaign;
            string reason = FriendlyServerError(error);
            AddSystemLine(reason + (string.IsNullOrWhiteSpace(text) ? " Select Retry to hear the opening."
                : " Your message is saved. Select Retry to try this turn again, or write a new message."));
            _generationErrorStatus = (reason.Length > 94 ? reason.Substring(0, 94).TrimEnd() + "…" : reason) + " Select Retry.";
            BusyText = _generationErrorStatus;
            OnPropertyChanged(nameof(SendButtonText));
        }

        private ConversationRetryTurn BeginFailedConversationRetry()
        {
            if (_failedCampaignInstance != TaleWorlds.CampaignSystem.Campaign.Current)
            { ClearFailedConversationTurn(); BusyText = "The campaign changed. Reopen this conversation."; return null; }
            var turn = _failedTurn.Begin(ConversationRetryScope);
            OnPropertyChanged(nameof(SendButtonText));
            return turn;
        }
    }
}
