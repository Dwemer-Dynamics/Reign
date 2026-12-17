using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AIPortraits;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Reign.Core.Contracts.Actions;
using Reign.Client.Characters.Actions;
using Reign.Client.Campaign;
using Reign.Shared.Characters;
using Reign.Client.UI.EventArt;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using Reign.Client.Characters.Campaign;
using Reign.Client.Characters.Integration;
using Reign.Client.Dialogue.Integration;
using Reign.Client.Dialogue.UI;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Settings;
using Reign.Client.Portraits.Integration;
using Reign.Client.Portraits.UI;
using Reign.Client.UI.ViewModels;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Characters.UI
{
    public sealed class ReignTavernHouseScreenVM : ViewModel, IReignTavernActionHost
    {
        private ReignActionComposerVM _composer;
        private Reign.Core.Contracts.Actions.ActionAgreement _pendingActionDraft;
        public ReignActionComposerVM Composer => _composer ?? (_composer = new ReignActionComposerVM(() => OnPropertyChanged(nameof(InputText))));
        [DataSourceProperty] public string ActionComposerId => Composer.Id;
        public IReadOnlyList<Hero> ActionParticipants => IsVisiting
            ? _receipt.ParticipantHeroIds.Select(id => _staff.FirstOrDefault(h => h.StringId == id)).Where(h => h != null).ToList()
            : new List<Hero> { _madam };
        public Reign.Core.Contracts.Actions.TavernHouseActionContext TavernActionContext => _fixture || _finalized || _receipt != null ? null : _house?.VisitActionContext(Town, _conversationId);
        public bool ActionBusy => !CanSend || _fixture || _pendingTurn != null;
        private readonly Action _close;
        private readonly ReignTavernHouseCampaignBehavior _house;
        private readonly List<Hero> _staff;
        private readonly Hero _madam;
        private readonly bool _fixture;
        private string _conversationId = Guid.NewGuid().ToString("N");
        private JObject _recruitmentAgreement;
        private TavernHouseVisitReceipt _receipt;
        private bool _finalized, _busy, _imageBusy;
        private int _transcriptRevision, _chatScrollVersion;
        private string _statusText = "", _sceneImageId = "", _imageStatus = "A scene will appear after you agree on a visit.";
        private ReignPartyChatMemberVM _preview;
        private JObject _pendingTurn;
        private string _pendingSightingSubjectId;
        private string _pendingRequestId;
        private List<Hero> _pendingSpeakers;
        private int _pendingSpeakerIndex;
        private float _portraitPoll = 1f;
        public Settlement Town { get; }
        [DataSourceProperty] public MBBindingList<ReignPartyChatMemberVM> Madam { get; } = new MBBindingList<ReignPartyChatMemberVM>();
        [DataSourceProperty] public MBBindingList<ReignPartyChatMemberVM> Workers { get; } = new MBBindingList<ReignPartyChatMemberVM>();
        [DataSourceProperty] public MBBindingList<ReignChatLineVM> ChatLines { get; } = new MBBindingList<ReignChatLineVM>();
        [DataSourceProperty] public bool IsOverlayVisible => !_finalized;
        [DataSourceProperty] public string Title => "Visit the Madam";
        [DataSourceProperty] public string TownName => Town?.Name?.ToString() ?? "";
        [DataSourceProperty] public bool IsBusy => _busy;
        [DataSourceProperty] public bool IsVisiting => _receipt?.ServerConfirmed == true && !_receipt.Ended;
        [DataSourceProperty] public bool HasQuote => _recruitmentAgreement != null;
        [DataSourceProperty] public bool PaymentConfirmationPending => _receipt?.Paid == true && !_receipt.ServerConfirmed;
        [DataSourceProperty] public bool CanAccept => !_fixture && !_busy && (HasQuote || _receipt?.Paid == true && !_receipt.ServerConfirmed);
        [DataSourceProperty] public bool CanNegotiate => !_busy && HasQuote;
        [DataSourceProperty] public bool InputEnabled => !_fixture && !_busy && _pendingTurn == null && (_receipt == null || IsVisiting);
        [DataSourceProperty] public bool CanSend => !_busy && (InputEnabled || _pendingTurn != null);
        [DataSourceProperty] public bool CanLookAgain => IsVisiting && ImagesEnabled && !_busy && !_imageBusy && _pendingTurn == null;
        [DataSourceProperty] public bool HasSceneImage => !string.IsNullOrEmpty(_sceneImageId);
        [DataSourceProperty] public bool ShowScenePlaceholder => !HasSceneImage;
        [DataSourceProperty] public string SceneImageId => _sceneImageId;
        [DataSourceProperty] public string ImageStatus => !ImagesEnabled ? "Scene images are off." : !IsVisiting
            ? (_receipt?.Paid == true ? "Payment received. Confirming your visit before creating a scene." : _receipt != null ? "This payment requires recovery. No additional payment will be taken." : "Agree on names and prices, then send the private visit action with Alt+A.")
            : _imageStatus;
        [DataSourceProperty] public bool HasImageStatus => !string.IsNullOrWhiteSpace(ImageStatus);
        [DataSourceProperty] public string StatusText => _statusText;
        [DataSourceProperty] public int ChatScrollVersion => _chatScrollVersion;
        [DataSourceProperty] public string SendText => _pendingTurn == null ? "SEND" : "RETRY";
        [DataSourceProperty] public string AcceptText => _recruitmentAgreement != null ? "ACCEPT RECRUITMENT"
            : "RETRY CONFIRMATION";
        [DataSourceProperty] public string QuoteText => _recruitmentAgreement != null
            ? _recruitmentAgreement.Value<string>("displayName") + " offers to join your clan permanently.\nAgreed payment: "
                + _recruitmentAgreement.Value<int>("agreedGold") + " denars.\nAccepting ends this tavern visit."
            : "";
        [DataSourceProperty] public string VisitSummary => IsVisiting
            ? "Private visit · " + string.Join(", ", _receipt.ParticipantHeroIds.Select(id => _staff.FirstOrDefault(h => h.StringId == id)?.Name?.ToString() ?? id))
            : _receipt?.Paid == true ? "Payment complete · confirmation pending" : "Speak with the madam to agree on company and payment.";
        [DataSourceProperty] public string InputText { get => Composer.State.Text; set => Composer.SetText(value); }
        [DataSourceProperty] public bool ImagesEnabled => ReignSettings.Instance?.TavernHouseImageGeneration ?? true;
        [DataSourceProperty] public string ImageToggleText => ImagesEnabled ? "Scene images: ON" : "Scene images: OFF";
        [DataSourceProperty] public bool IsPortraitPreviewVisible => _preview != null;
        [DataSourceProperty] public string PortraitPreviewName => _preview?.Name ?? "";
        [DataSourceProperty] public string PortraitPreviewId => _preview?.PortraitId ?? "";
        [DataSourceProperty] public string PortraitPreviewAdditionalArgs => _preview?.PortraitAdditionalArgs ?? "";
        [DataSourceProperty] public string PortraitPreviewTextureProviderName => _preview?.PortraitTextureProviderName ?? "";
        [DataSourceProperty] public string PortraitPreviewCacheKey => _preview?.PortraitCacheKey ?? "";

        public ReignTavernHouseScreenVM(Settlement town, Action close, bool calibrationFixture = false)
        {
            Town = town; _close = close; _fixture = calibrationFixture;
            if (_fixture)
            {
                _staff = Hero.AllAliveHeroes.Where(h => !h.IsChild && h != Hero.MainHero).Take(6).ToList();
                _madam = _staff.FirstOrDefault();
                foreach (Hero hero in _staff)
                {
                    var member = new ReignPartyChatMemberVM(hero, false, PreviewPortrait, PreviewPortrait, PreviewPortrait, null);
                    (hero == _madam ? Madam : Workers).Add(member);
                }
                _statusText = "Calibration preview · no campaign actions or providers";
                AddLine("Madam", "Welcome. Tell me whose company interests you, and we can discuss the terms.", "npc");
                AddLine("Player", "I would like to hear about the house and its people.", "player");
                return;
            }
            _house = ReignServices.TavernHouse ?? throw new InvalidOperationException("The tavern house is not ready.");
            _house.EnsureTown(town);
            _staff = _house.GetStaff(town).ToList(); _madam = _house.GetMadam(town);
            if (_madam == null) throw new InvalidOperationException("No madam is available at this town.");
            foreach (Hero hero in _staff)
            {
                var member = new ReignPartyChatMemberVM(hero, false, PreviewPortrait, PreviewPortrait,
                    PreviewPortrait, GeneratePortrait);
                (hero == _madam ? Madam : Workers).Add(member);
            }
            _receipt = _house.GetOpenVisit(town);
            if (_receipt != null && !string.IsNullOrWhiteSpace(_receipt.ConversationId)) _conversationId = _receipt.ConversationId;
            Reign.Client.Characters.Actions.ReignTavernHouseAction.Open(this, () => TavernActionContext);
            Refresh();
        }

        public void Begin()
        {
            if (_fixture) return;
            if (_receipt?.Paid == true) { _ = ConfirmAsync(); return; }
            if (_receipt != null) { _statusText = "This saved payment requires recovery and will not be charged again."; Refresh(); return; }
            StartTurn("");
        }

        public void Tick(float dt)
        {
            if (_finalized) return;
            _portraitPoll += dt;
            if (_portraitPoll < 1f) return;
            _portraitPoll = 0;
            foreach (var member in Madam.Concat(Workers))
            {
                bool selected = _receipt?.ParticipantHeroIds.Contains(member.Hero.StringId) == true;
                member.Status = PortraitCache.IsPending(member.PortraitCacheKey) ? "Portrait pending"
                    : !PortraitCache.ExistsOnDisk(member.PortraitCacheKey) ? "Use the eye for a portrait"
                    : selected && IsVisiting ? "Visiting with you" : member.Hero == _madam ? "Madam" : "House worker";
            }
        }

        public void ExecuteSend()
        {
            if (!CanSend || _finalized) return;
            if (_pendingTurn != null) { _ = ContinueTurnAsync(); return; }
            string text = InputText.Trim();
            if (text.Length == 0) return;
            if (!Composer.TryCaptureSighting(text, out string pickedLocalSightingSubjectId))
            {
                _statusText = "The campaign changed. Clear the question and choose the lord again.";
                Refresh();
                return;
            }
            var action = Composer.State.Draft == null ? null : Reign.Client.Actions.ReignActionService.Copy(Composer.State.Draft);
            InputText = ""; AddLine(Hero.MainHero.Name.ToString(), text, "player");
            StartTurn(text, action, pickedLocalSightingSubjectId);
        }

        private void StartTurn(string text, Reign.Core.Contracts.Actions.ActionAgreement action = null,
            string pickedLocalSightingSubjectId = null)
        {
            _pendingActionDraft = action;
            _recruitmentAgreement = null;
            _pendingTurn = ReignTavernHouseClient.BuildTavernHousePayload(Town, _conversationId);
            _pendingTurn["structuredActionRecipientId"] = action?.NpcId ?? "";
            _pendingTurn["playerText"] = text;
            _pendingSightingSubjectId = pickedLocalSightingSubjectId;
            _pendingTurn["playerTurnId"] = Guid.NewGuid().ToString("N");
            _pendingRequestId = null;
            _pendingSpeakers = IsVisiting
                ? _receipt.ParticipantHeroIds.Select(id => _staff.FirstOrDefault(h => h.StringId == id)).Where(h => h != null).ToList()
                : new List<Hero> { _madam };
            _pendingSpeakerIndex = 0;
            _ = ContinueTurnAsync();
        }

        private async Task ContinueTurnAsync()
        {
            _busy = true; _statusText = "Waiting for a reply…"; Refresh();
            try
            {
                while (_pendingSpeakerIndex < _pendingSpeakers.Count)
                {
                    int index = _pendingSpeakerIndex;
                    Hero speaker = _pendingSpeakers[index];
                    JObject request = (JObject)_pendingTurn.DeepClone();
                    bool restoringRequest = _pendingRequestId != null && request.Value<bool>("localSightingRestoredRetry");
                    request["speakerHeroStringId"] = speaker.StringId;
                    request["requestId"] = _pendingRequestId ?? request.Value<string>("playerTurnId") + "_" + index;
                    JObject response = await ReignTavernHouseClient.PostTavernHouseAsync("respond", request,
                        _pendingActionDraft?.NpcId == speaker.StringId ? _pendingActionDraft : null,
                        _pendingSightingSubjectId).ConfigureAwait(false);
                    bool next = await ReignMainThread.InvokeAsync(() =>
                    {
                        if (_finalized) return false;
                        if (response.Value<bool?>("ok") != true) { _statusText = Error(response); return false; }
                        string reply = response.Value<string>("reply") ?? "";
                        if (!string.IsNullOrWhiteSpace(reply))
                        {
                            speaker.SetHasMet();
                            AddLine(speaker.Name.ToString(), reply, "npc");
                        }
                        _transcriptRevision = response.Value<int?>("transcriptRevision") ?? _transcriptRevision;
                        if (response["recruitmentAgreement"] is JObject recruitment) _recruitmentAgreement = recruitment;
                        _statusText = response.Value<string>("quoteError") ?? "";
                        _pendingRequestId = null;
                        // A restored sighting can replay this speaker's reply, but the
                        // original picker attachment is unavailable for another speaker.
                        _pendingSpeakerIndex = restoringRequest && ReignLocalSightings.TranscriptOnly(response)
                            ? _pendingSpeakers.Count : index + 1;
                        return true;
                    }).ConfigureAwait(false);
                    if (!next) return;
                }
                await ReignMainThread.InvokeAsync(() =>
                {
                    _pendingTurn = null;
                    _pendingSpeakers = null;
                    _pendingSightingSubjectId = null;
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SetErrorAsync(ex.Message).ConfigureAwait(false); }
            finally { await ReignMainThread.InvokeAsync(() => {
                _busy = false;
                _receipt = _house.GetOpenVisit(Town) ?? _receipt;
                Refresh();
                if (!_finalized && _receipt?.Paid == true && !_receipt.ServerConfirmed) _ = ConfirmAsync();
            }).ConfigureAwait(false); }
        }

        public void ExecuteAcceptAgreement()
        {
            if (!CanAccept || _finalized) return;
            if (_recruitmentAgreement != null)
            {
                Hero candidate = _staff.FirstOrDefault(h => h.StringId == _recruitmentAgreement.Value<string>("heroId"));
                if (!_house.TryRecruit(candidate, _recruitmentAgreement.Value<int>("agreedGold"),
                    _recruitmentAgreement.Value<string>("agreementId"), _recruitmentAgreement.Value<bool?>("consentConfirmed") == true, out string reason))
                { _statusText = reason; Refresh(); return; }
                _recruitmentAgreement = null;
                _close?.Invoke();
                return;
            }
            if (_receipt?.Paid == true) _ = ConfirmAsync();
        }

        internal void ExecuteDeveloperVisit(ActionAgreement prepared)
        {
            if (ActionBusy || TavernActionContext == null || prepared?.Origin != ActionOrigin.Developer)
                throw new InvalidOperationException("Dev Mode requires the current Tavern House negotiation.");
            var quote = TavernHouseVisitAction.Quote(prepared, TavernActionContext, allowDeveloper: true);
            if (Hero.MainHero.Gold < quote.TotalGold)
                throw new InvalidOperationException("You do not have the booking payment.");
            _ = ExecuteDeveloperVisitAsync(prepared);
        }

        private async Task ExecuteDeveloperVisitAsync(ActionAgreement prepared)
        {
            bool confirm = false;
            _busy = true;
            _statusText = "Preparing the Dev Mode booking…";
            Refresh();
            try
            {
                var fence = ReignServerClient.RequestFence.Capture();
                JObject request = ReignTavernHouseClient.BuildTavernHousePayload(Town, _conversationId);
                request["agreement"] = JObject.FromObject(prepared);
                JObject response = await ReignTavernHouseClient.PostTavernHouseAsync("prepare-developer-visit", request)
                    .ConfigureAwait(false);
                confirm = await ReignMainThread.InvokeAsync(() =>
                {
                    if (_finalized || !fence.IsCurrent() || TavernActionContext == null) return false;
                    if (response.Value<bool?>("ok") != true) { _statusText = Error(response); return false; }
                    ReignTavernHouseAction.RegisterPrepared(response);
                    var agreements = ReignServices.Agreement ?? throw new InvalidOperationException("Agreement execution is unavailable.");
                    ActionReceipt result = agreements.Commit(prepared, true);
                    _receipt = _house.GetOpenVisit(Town);
                    if (_receipt?.Paid == true) return true;
                    _statusText = result.Message;
                    return false;
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SetErrorAsync(ex.Message).ConfigureAwait(false); }
            finally
            {
                await ReignMainThread.InvokeAsync(() =>
                {
                    _busy = false;
                    Refresh();
                    if (confirm && !_finalized) _ = ConfirmAsync();
                }).ConfigureAwait(false);
            }
        }

        private async Task ConfirmAsync()
        {
            bool resumePending = false;
            _busy = true; _statusText = "Confirming your visit…"; Refresh();
            try
            {
                JObject request = ReignTavernHouseClient.BuildTavernHousePayload(Town, _conversationId);
                var serializer = JsonSerializer.Create(new JsonSerializerSettings { ContractResolver = new CamelCasePropertyNamesContractResolver() });
                JObject receipt = JObject.FromObject(_receipt, serializer);
                receipt["nativePaymentConfirmed"] = _receipt.Paid;
                request["receipt"] = receipt;
                JObject response = await ReignTavernHouseClient.PostTavernHouseAsync("confirm", request).ConfigureAwait(false);
                bool developer = response["receipt"]?.Value<bool?>("developer") == true;
                bool confirmed = await ReignMainThread.InvokeAsync(() =>
                {
                    if (_finalized) return false;
                    if (response.Value<bool?>("ok") != true) { _statusText = Error(response); return false; }
                    _house.MarkServerConfirmed(_receipt.VisitId, _conversationId);
                    _statusText = developer ? "Dev Mode booking confirmed." : "";
                    if (ChatLines.Count == 0 && response["transcript"] is JArray transcript)
                        foreach (JObject line in transcript.OfType<JObject>())
                            AddLine(line.Value<string>("name") ?? "", line.Value<string>("text") ?? "", line.Value<string>("role") ?? "system");
                    if (!developer)
                        AddLine("Visit", "Your agreed company joins you. Payment: " + _receipt.PaidGold + " denars.", "system");
                    _transcriptRevision = response.Value<int?>("transcriptRevision") ?? _transcriptRevision;
                    resumePending = RestorePendingTurn(response["pendingTurn"] as JObject);
                    return true;
                }).ConfigureAwait(false);
                if (confirmed && !developer)
                    await ReignMainThread.InvokeAsync(() => { if (ImagesEnabled) _ = GenerateSceneAsync("arrival"); }).ConfigureAwait(false);
            }
            catch (Exception ex) { await SetErrorAsync(ex.Message).ConfigureAwait(false); }
            finally
            {
                await ReignMainThread.InvokeAsync(() =>
                {
                    _busy = false; Refresh();
                    if (resumePending && !_finalized) _ = ContinueTurnAsync();
                }).ConfigureAwait(false);
            }
        }

        private bool RestorePendingTurn(JObject pending)
        {
            if (pending == null) return false;
            string turnId = pending.Value<string>("playerTurnId"), requestId = pending.Value<string>("requestId");
            string speakerId = pending.Value<string>("speakerHeroStringId"), text = pending.Value<string>("playerText") ?? "";
            var speakers = _receipt.ParticipantHeroIds.Select(id => _staff.FirstOrDefault(h => h.StringId == id)).ToList();
            int index = speakers.FindIndex(h => h?.StringId == speakerId);
            if (string.IsNullOrWhiteSpace(turnId) || string.IsNullOrWhiteSpace(requestId) || index < 0 || speakers.Any(h => h == null))
                throw new InvalidOperationException("The saved reply cannot be resumed with the current visit participants.");
            _pendingTurn = ReignTavernHouseClient.BuildTavernHousePayload(Town, _conversationId);
            _pendingTurn["playerText"] = text; _pendingTurn["playerTurnId"] = turnId;
            _pendingTurn["localSightingRestoredRetry"] = true;
            _pendingSightingSubjectId = null;
            _pendingRequestId = requestId; _pendingSpeakers = speakers; _pendingSpeakerIndex = index;
            if (text.Length > 0 && pending.Value<bool?>("playerRecordedInTranscript") != true)
                AddLine(Hero.MainHero.Name.ToString(), text, "player");
            return true;
        }

        public void ExecuteContinueNegotiating()
        {
            if (!CanNegotiate) return;
            _recruitmentAgreement = null; _statusText = "Continue the conversation to discuss different terms."; Refresh();
        }

        public void ExecuteToggleImages()
        {
            if (_fixture || ReignSettings.Instance == null) return;
            ReignSettings.Instance.TavernHouseImageGeneration = !ImagesEnabled;
            Refresh();
        }

        public void ExecuteLookAgain()
        {
            if (!CanLookAgain) return;
            _ = GenerateSceneAsync("look_again");
        }

        private async Task GenerateSceneAsync(string kind)
        {
            if (_imageBusy || _finalized || !ImagesEnabled || !IsVisiting) return;
            _imageBusy = true; _imageStatus = "Picturing your company…"; Refresh();
            try
            {
                JObject request = ReignTavernHouseClient.BuildTavernHousePayload(Town, _conversationId);
                request["visitId"] = _receipt.VisitId; request["kind"] = kind;
                request["imagesEnabled"] = ImagesEnabled; request["expectedTranscriptRevision"] = _transcriptRevision;
                JObject response = await ReignTavernHouseClient.PostTavernHouseAsync("scene", request).ConfigureAwait(false);
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (_finalized) return;
                    if (response.Value<bool?>("ok") != true) { _imageStatus = Error(response); return; }
                    if (kind == "look_again" && response.Value<int?>("transcriptRevision") != _transcriptRevision)
                    { _imageStatus = "The conversation moved on while this image arrived. Look Again for the current scene."; return; }
                    if (!ImagesEnabled) { _imageStatus = "Scene images are off."; return; }
                    string imageId = ReignEventArtTextureFactory.StoreTavernHouseScene(response.Value<string>("cacheKey"),
                        Convert.FromBase64String(response.Value<string>("imageBase64") ?? ""));
                    if (ReignEventArtTextureFactory.GetOrBuild(imageId) == null) { _imageStatus = "The image could not be displayed. Look Again to retry."; return; }
                    _sceneImageId = imageId; _imageStatus = "";
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { await ReignMainThread.InvokeAsync(() => _imageStatus = ex.Message).ConfigureAwait(false); }
            finally { await ReignMainThread.InvokeAsync(() => { _imageBusy = false; Refresh(); }).ConfigureAwait(false); }
        }

        private void PreviewPortrait(ReignPartyChatMemberVM member) { _preview = member; Refresh(); }
        private void GeneratePortrait(ReignPartyChatMemberVM member)
        {
            if (_fixture || _finalized || member?.Hero == null) return;
            ReignPortraitBridge.TryRequestPortrait(member.Hero, out string message, out uint color);
            _statusText = message; Refresh();
        }
        public void ExecuteClosePortraitPreview() { _preview = null; Refresh(); }
        public void ExecuteNoOp() { }
        public void ExecuteClose()
        {
            // Late callbacks are ignored; a paid receipt awaiting confirmation remains recoverable.
            _close?.Invoke();
        }
        public override void OnFinalize()
        {
            if (!_fixture) _receipt = _house?.GetOpenVisit(Town) ?? _receipt;
            ReignActionBuilder.CloseFor(this); _composer?.Dispose();
            Reign.Client.Characters.Actions.ReignTavernHouseAction.Close(this);
            if (_finalized) return;
            _finalized = true;
            // A debit awaiting server confirmation stays open and resumes with the original receipt.
            if (!_fixture && (_receipt == null || _receipt.ServerConfirmed))
            {
                JObject request = ReignTavernHouseClient.BuildTavernHousePayload(Town, _conversationId);
                if (_receipt != null) { request["visitId"] = _receipt.VisitId; _house.EndVisit(_receipt.VisitId); }
                _ = CloseServerAsync(request);
            }
            foreach (var member in Madam.Concat(Workers)) member.OnFinalize();
            base.OnFinalize();
        }
        private static async Task CloseServerAsync(JObject request)
        {
            try { await ReignTavernHouseClient.PostTavernHouseAsync("close", request).ConfigureAwait(false); }
            catch (Exception ex) { ReignLog.Warn("Tavern visit close: " + ex.Message); }
        }
        private Task SetErrorAsync(string error) => ReignMainThread.InvokeAsync(() => _statusText = error);
        private static string Error(JObject response) => response?.Value<string>("error") ?? "The server did not complete this request. Retry when it is available.";
        private void AddLine(string speaker, string text, string role)
        {
            ChatLines.Add(new ReignChatLineVM(speaker, text, role)); _chatScrollVersion++;
            OnPropertyChanged(nameof(ChatScrollVersion));
        }
        private void Refresh()
        {
            if (_finalized) return;
            foreach (string property in new[] { "IsBusy", "IsVisiting", "HasQuote", "CanAccept", "CanNegotiate", "InputEnabled", "CanSend",
                "CanLookAgain", "HasSceneImage", "ShowScenePlaceholder", "SceneImageId", "ImageStatus", "StatusText", "SendText", "AcceptText",
                "QuoteText", "VisitSummary", "ImagesEnabled", "ImageToggleText", "HasImageStatus", "PaymentConfirmationPending", "IsPortraitPreviewVisible", "PortraitPreviewName",
                "PortraitPreviewId", "PortraitPreviewAdditionalArgs", "PortraitPreviewTextureProviderName", "PortraitPreviewCacheKey" })
                OnPropertyChanged(property);
        }
    }
}
