using System;
using Reign.Core.Contracts.Dialogue;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using Reign.Client.Court;
using Reign.Client.CastleChat;
using Reign.Client.Campaign;
using Reign.Client.PartyAgency;
using Reign.Client.World;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.ImageIdentifiers;
using TaleWorlds.Library;
using static Reign.Client.Dialogue.UI.ReignChatText;
using Reign.Client.Characters.Campaign;
using Reign.Client.Characters.Integration;
using Reign.Client.Dialogue.Integration;
using Reign.Client.Dialogue.Runtime;
using Reign.Client.Platform.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Portraits.Integration;
using Reign.Client.UI.ViewModels;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.WorldSimulation.PartyAgency;
using Reign.Client.WorldSimulation.World;
#if !REIGN_EXCLUDE_COURT
using Reign.Client.Court.Campaign;
using Reign.Client.Court.UI;
#endif
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Dialogue.UI
{
    public sealed class ReignPartyChatBatchResult
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = string.Empty;
        public string SessionId { get; set; } = string.Empty;
        public string ExchangeId { get; set; } = string.Empty;
        public List<ReignPartyChatReply> Replies { get; } = new List<ReignPartyChatReply>();
    }

    public sealed partial class ReignPartyChatScreenVM : ViewModel, Reign.Client.Dialogue.UI.IReignActionHost
    {
        public IReadOnlyList<Hero> ActionParticipants => GetSelectedHeroes();
        public bool ActionBusy => IsBusy || !InputEnabled;
        [DataSourceProperty] public bool ShowLifeControls => !IsHomesMode && !_castleMode && !_targetedReviewMode && !_banterReadOnly;
        [DataSourceProperty] public bool ShowPartyRecords => ShowLifeControls && ReignServices.NpcLives?.HasPartyRecords == true;
        [DataSourceProperty] public bool ShowStandardComposer => !ShowLifeControls;
        [DataSourceProperty] public float ComposerWidth => ShowLifeControls ? 890f : 1192f;
        [DataSourceProperty] public float SendButtonLeft => ShowLifeControls ? 1084f : 1388f;
        [DataSourceProperty] public float SendButtonWidth => ShowLifeControls ? 240f : 202f;
        [DataSourceProperty] public bool CanAnnounce => ShowLifeControls && InputEnabled && !IsBusy && !_isFinalized
            && ReignNpcLivesClient.NpcLivesOptions.Allows("announcement") && !string.IsNullOrWhiteSpace(InputText);
        private bool HasSceneContribution => ChatLines.Any(line => line.IsPlayerLine || line.IsNpcLine);
        private bool CanApproach => !_targetedReviewMode && !_banterReadOnly && !HasSceneContribution
            && ReignNpcLivesClient.NpcLivesOptions.Allows("approach") && string.IsNullOrWhiteSpace(_session.ApproachRequestId);
        [DataSourceProperty] public string SendLabel => !string.IsNullOrWhiteSpace(InputText) ? "Send"
            : ShowLifeControls && HasSceneContribution ? "Wait" : CanApproach ? "Approach" : "Send";
        private ReignActionComposerVM _composer;
        public ReignActionComposerVM Composer => _composer ?? (_composer = new ReignActionComposerVM(() => { OnPropertyChanged(nameof(InputText)); OnPropertyChanged(nameof(SendLabel)); OnPropertyChanged(nameof(CanAnnounce)); }));
        [DataSourceProperty] public string ActionComposerId => Composer.Id;
        public Reign.Core.Contracts.Actions.ActionAgreement ActionDraft => Composer.State.HasValidAttachment ? Composer.State.Draft : null;
        internal bool CanPickSighting => InputEnabled && !_targetedReviewMode
            && !string.Equals(_castleSession?.InteractionMode, "family_chambers", StringComparison.OrdinalIgnoreCase);
        private readonly ReignPartyChatSession _session;
        private readonly Action _closeScreen;
        private readonly Action<Hero> _openEncyclopediaOverlay;
        private readonly Action<Hero> _requestPortraitOverlay;
        private readonly List<Hero> _conversationHeroes = new List<Hero>();
        private readonly List<string> _automationHeroOrder = new List<string>();
        private Task<string> _conversationSessionTask;
        private Task _activeBatchTask;
        private string _conversationSessionId = string.Empty;
        private bool _conversationFinishRequested;
        private bool _banterReadOnly;
        private volatile bool _isFinalized;
        private string _title;
        private string _locationText;
        private string _selectedSummary;
        private string _busyText;
        private bool _isBusy;
        private int _chatScrollVersion;
        private bool _isOverlayVisible = true;
        private bool _isPortraitPreviewVisible;
        private string _portraitPreviewName;
        private string _portraitPreviewId;
        private string _portraitPreviewAdditionalArgs;
        private string _portraitPreviewTextureProviderName;
        private string _portraitPreviewCacheKey;
        private string _backgroundImageId;
        private string _backgroundAdditionalArgs;
        private string _backgroundTextureProviderName;
        private string _playerPortraitId;
        private string _playerPortraitAdditionalArgs;
        private string _playerPortraitTextureProviderName;
        private float _portraitPreviewImageWidth = 690f;
        private float _portraitPreviewImageHeight = 920f;
        private float _portraitPreviewFrameWidth = 726f;
        private float _portraitPreviewFrameHeight = 956f;
        private readonly CastleRoomSessionRecord _castleSession;
        private readonly bool _castleMode;
        private string _castleRoomName = string.Empty;
        private string _castleArtImageId = string.Empty;
        private bool _inputEnabled = true;
        private readonly bool _targetedReviewMode;
        private readonly string _targetedReviewContext = string.Empty;
        private readonly ReignGuestReviewSession _guestReviewSession;
        private readonly HashSet<string> _shownReviewReceipts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Settlement _homesSettlement;
        private readonly Hero _homeResident;
        private readonly string _homeContext = string.Empty;

        [DataSourceProperty] public bool IsHomesMode => _homesSettlement != null;
        [DataSourceProperty] public bool AllowGroupSelection => !IsHomesMode;
        [DataSourceProperty] public bool IsHomeDirectory => IsHomesMode && _homeResident == null;
        [DataSourceProperty] public bool HasChatSession => !IsHomeDirectory;
        [DataSourceProperty] public string HomeDirectoryText => PartyMembers.Count == 0
            ? "You have not met anyone living here yet. Speak with people in the settlement to get to know them."
            : "Select a resident's card to chat at their home, or choose Visit in person to meet them in the settlement.";
        [DataSourceProperty] public string RosterTitle => IsHomesMode ? "Known residents" : "Available Characters";
        [DataSourceProperty] public string ClearSelectionText => IsHomesMode ? "Homes" : "Clear";
        [DataSourceProperty] public string SelectAllText => HasRegularPartyRoster ? "Fill" : "All";

        private bool HasRegularPartyRoster => !_castleMode && !IsHomesMode && !_targetedReviewMode
            && string.IsNullOrWhiteSpace(_session.ApproachRequestId);

        public bool TargetedReviewProviderFailed { get; private set; }

        public ReignPartyChatScreenVM(Action closeScreen, Action<Hero> openEncyclopediaOverlay = null, Action<Hero> requestPortraitOverlay = null)
        {
            _closeScreen = closeScreen;
            _openEncyclopediaOverlay = openEncyclopediaOverlay;
            _requestPortraitOverlay = requestPortraitOverlay;
            _session = new ReignPartyChatSession();
            PartyMembers = new MBBindingList<ReignPartyChatMemberVM>();
            ChatLines = new MBBindingList<ReignChatLineVM>();

            Title = "Reign Party Chat";
            SetBackgroundIdentifier();
            RefreshPartyMembers();
            RefreshLabels();
            AddSystemLine("Select characters above, then speak to them as a group.", false);
            ReignLog.Info("Party chat opened characters=" + PartyMembers.Count);
        }

        internal ReignPartyChatScreenVM(Action closeScreen, JObject banter,
            Action<Hero> openEncyclopediaOverlay = null, Action<Hero> requestPortraitOverlay = null)
            : this(closeScreen, openEncyclopediaOverlay, requestPortraitOverlay)
        {
            ChatLines.Clear();
            _banterHandoff = true;
            _banterReadOnly = banter.Value<bool?>("readOnly") == true;
            _conversationSessionId = _banterReadOnly ? "" : banter.Value<string>("handoffSessionId") ?? banter.Value<string>("sessionId") ?? "";
            _session.RestoreIdentity(_conversationSessionId.Length > 0 ? _conversationSessionId : banter.Value<string>("sessionId"));
            var ids = new HashSet<string>((banter["heroIds"] as JArray ?? new JArray()).Values<string>());
            foreach (var member in PartyMembers) member.IsActive = ids.Contains(member.Hero.StringId);
            var lines = (banter["transcript"] as JArray ?? new JArray()).OfType<JObject>().Select((x, i) => new ReignPartyChatTranscriptLine {
                Sequence = i + 1, SessionId = x.Value<string>("sessionId") ?? _session.SessionId,
                ExchangeId = x.Value<string>("exchangeId") ?? "", SpeakerHeroStringId = x.Value<string>("speakerHeroStringId") ?? "",
                Speaker = x.Value<string>("speaker") ?? "Traveler", Text = x.Value<string>("text") ?? "", Role = x.Value<string>("role") ?? "npc"
            }).ToList();
            _session.RestoreTranscript(lines);
            foreach (var line in lines) AddChatLine(line.Speaker, line.Text, line.Role, line.ExchangeId);
            RememberConversationHeroes(GetSelectedHeroes());
            InputEnabled = !_banterReadOnly && _conversationSessionId.Length > 0;
            if (!InputEnabled) AddSystemLine("This exchange can be read here. One or more original travelers are no longer available.", false);
            RefreshLabels();
        }

        public ReignPartyChatScreenVM(Action closeScreen, CastleRoomSessionRecord castleSession,
            Action<Hero> openEncyclopediaOverlay = null, Action<Hero> requestPortraitOverlay = null)
        {
            _closeScreen = closeScreen; _openEncyclopediaOverlay = openEncyclopediaOverlay;
            _requestPortraitOverlay = requestPortraitOverlay; _castleSession = castleSession; _castleMode = true;
            _session = new ReignPartyChatSession();
            _session.RestoreIdentity(castleSession?.ServerConversationSessionId);
            PartyMembers = new MBBindingList<ReignPartyChatMemberVM>();
            ChatLines = new MBBindingList<ReignChatLineVM>();
            CastleRoom room = castleSession == null ? CastleRoom.MainHall : (CastleRoom)castleSession.Room;
            _castleRoomName = string.IsNullOrWhiteSpace(castleSession?.DisplayName)
                ? ReignCastleLayoutScreenVM.RoomName(room) : castleSession.DisplayName;
            Title = _castleRoomName; LocationText = _castleRoomName;
            SetPlayerPortraitIdentifier();
            _castleArtImageId = castleSession?.ImageStatus != "ready" || string.IsNullOrWhiteSpace(castleSession?.ImageLocalPath)
                ? string.Empty : Reign.Client.Portraits.UI.ReignEventArtTextureFactory.BuildCastleSceneImageId(castleSession.SessionKey);
            RestoreCastleTranscript();
            RefreshCastleMembers();
            RefreshLabels();
            if (PartyMembers.Count == 0)
            {
                AddSystemLine("The " + _castleRoomName + " is quiet.", true);
                InputEnabled = false;
            }
            else if (ChatLines.Count == 0 || ReignNpcLivesClient.NpcLivesOptions.Allows("approach"))
            {
                _activeBatchTask = ReignNpcLivesClient.NpcLivesOptions.Allows("approach") ? RequestLifeOpening(GetSelectedHeroes()) : RequestLiveNpcTurns(GetSelectedHeroes(), string.Empty,
                    requireStillSelected: false, castleOpening: true,
                    suppressRelationshipAssessment: true);
            }
        }

        public ReignPartyChatScreenVM(Action closeScreen, Hero targetedHero, string reviewContext,
            Action<Hero> openEncyclopediaOverlay = null, Action<Hero> requestPortraitOverlay = null,
            ReignGuestReviewSession reviewSession = null)
        {
            _closeScreen = closeScreen;
            _openEncyclopediaOverlay = openEncyclopediaOverlay;
            _requestPortraitOverlay = requestPortraitOverlay;
            _targetedReviewMode = true;
            _guestReviewSession = reviewSession;
            _targetedReviewContext = reviewContext ?? string.Empty;
            TargetedReviewProviderFailed = true;
            _session = new ReignPartyChatSession();
            PartyMembers = new MBBindingList<ReignPartyChatMemberVM>();
            ChatLines = new MBBindingList<ReignChatLineVM>();
            Title = "Temporary Guest Review — " + (targetedHero?.Name?.ToString() ?? "Noble");
            SetBackgroundIdentifier();
            if (targetedHero != null)
                PartyMembers.Add(new ReignPartyChatMemberVM(targetedHero, true, _ => { },
                    PreviewPortrait, OpenEncyclopedia, GenerateAIPortrait));
            RefreshLabels();
            AddSystemLine(_targetedReviewContext, false);
            if (targetedHero == null)
            {
                AddSystemLine("The requested guest is no longer available.", false);
                InputEnabled = false;
                return;
            }
            _session.BeginOpeningTurn();
            Task<ReignPartyChatBatchResult> opening = RequestLiveNpcTurns(
                new List<Hero> { targetedHero }, string.Empty, requireStillSelected: false,
                openingTurn: true, suppressRelationshipAssessment: true);
            _activeBatchTask = opening;
            _ = TrackTargetedOpeningAsync(opening);
        }

        public ReignPartyChatScreenVM(Action closeScreen, List<Hero> heroes, JObject approach,
            Action<Hero> openEncyclopediaOverlay = null, Action<Hero> requestPortraitOverlay = null)
        {
            _closeScreen = closeScreen; _openEncyclopediaOverlay = openEncyclopediaOverlay;
            _requestPortraitOverlay = requestPortraitOverlay;
            _session = new ReignPartyChatSession { ApproachRequestId = approach.Value<string>("requestId") ?? "" };
            PartyMembers = new MBBindingList<ReignPartyChatMemberVM>(); ChatLines = new MBBindingList<ReignChatLineVM>();
            Title = "A conversation in the keep"; SetBackgroundIdentifier();
            foreach (Hero hero in heroes) PartyMembers.Add(new ReignPartyChatMemberVM(hero, true, _ => { }, PreviewPortrait, OpenEncyclopedia, GenerateAIPortrait));
            RefreshLabels(); _session.BeginOpeningTurn();
            _activeBatchTask = RequestLiveNpcTurns(heroes, string.Empty, requireStillSelected: false, openingTurn: true);
        }

        public ReignPartyChatScreenVM(Action closeScreen, Settlement settlement, Hero resident,
            Action<Hero> openEncyclopediaOverlay = null, Action<Hero> requestPortraitOverlay = null)
        {
            _closeScreen = closeScreen; _openEncyclopediaOverlay = openEncyclopediaOverlay;
            _requestPortraitOverlay = requestPortraitOverlay;
            _homesSettlement = settlement;
            _session = new ReignPartyChatSession();
            PartyMembers = new MBBindingList<ReignPartyChatMemberVM>();
            ChatLines = new MBBindingList<ReignChatLineVM>();
            var residents = ReignServices.EncounteredResidents?.ResidentsAt(settlement) ?? new List<Hero>();
            _homeResident = residents.Contains(resident) ? resident : null;
            _homeContext = _homeResident == null ? string.Empty
                : "This is a private visit to " + _homeResident.Name + "'s home in " + settlement.Name
                    + ". Only the player and this resident are present and can hear this conversation. "
                    + "The other residents in the Homes directory are not present and cannot witness it. "
                    + "The resident still has their usual work. An invitation or recruitment requires their explicit agreement.";
            Title = "Homes — " + settlement.Name;
            SetBackgroundIdentifier();
            RefreshPartyMembers(); RefreshLabels();
            InputEnabled = _homeResident != null;
            if (_homeResident == null)
            {
                AddSystemLine(residents.Count == 0
                    ? "You have not met anyone who is at home here yet. Speak with people in the settlement to get to know them."
                    : "Select a resident to chat privately at their home, or choose Visit in person to meet them at their usual place.", false);
            }
            else
            {
                AddSystemLine("You visit " + _homeResident.Name + " at home.", false);
                _session.BeginOpeningTurn();
                _activeBatchTask = ReignNpcLivesClient.NpcLivesOptions.Allows("approach") ? RequestLifeOpening(new List<Hero> { _homeResident }) : RequestLiveNpcTurns(new List<Hero> { _homeResident }, string.Empty,
                    requireStillSelected: true, openingTurn: true);
            }
        }

        public MBBindingList<ReignPartyChatMemberVM> PartyMembers { get; }
        public MBBindingList<ReignChatLineVM> ChatLines { get; }

        [DataSourceProperty] public string PlayerPortraitCacheKey => AIPortraits.CharacterCacheId.ForHero(Hero.MainHero) ?? string.Empty;
        [DataSourceProperty] public string PlayerDisplayName => (Hero.MainHero?.Name?.ToString() ?? "Player") + "\n" + (Hero.MainHero?.IsKingdomLeader == true ? "Ruler" : "Regent");
        [DataSourceProperty] public string PlayerPortraitId => _playerPortraitId ?? string.Empty;
        [DataSourceProperty] public string PlayerPortraitAdditionalArgs => _playerPortraitAdditionalArgs ?? string.Empty;
        [DataSourceProperty] public string PlayerPortraitTextureProviderName => _playerPortraitTextureProviderName ?? "CharacterImageTextureProvider";
        [DataSourceProperty] public string PortraitPreviewCacheKey => _portraitPreviewCacheKey ?? string.Empty;

        [DataSourceProperty] public bool IsCastleMode => _castleMode;
        [DataSourceProperty] public string CastleRoomName => _castleRoomName;
        [DataSourceProperty] public string CastleArtImageId => _castleArtImageId;
        internal void RefreshCastleArt()
        {
            if (_isFinalized || !_castleMode || _castleSession?.ImageStatus != "ready"
                || string.IsNullOrWhiteSpace(_castleSession.ImageLocalPath) || HasCastleArt) return;
            string imageId = Reign.Client.Portraits.UI.ReignEventArtTextureFactory.BuildCastleSceneImageId(_castleSession.SessionKey);
            if (Reign.Client.Portraits.UI.ReignEventArtTextureFactory.GetOrBuild(imageId) == null) { _castleSession.ImageStatus = "failed"; ReignLog.Warn("Castle scene could not be loaded; retaining the approved fallback."); return; }
            _castleArtImageId = imageId;
            OnPropertyChanged(nameof(CastleArtImageId));
            OnPropertyChanged(nameof(HasCastleArt));
            OnPropertyChanged(nameof(ShowCastleApprovedFallback));
        }
        [DataSourceProperty] public bool HasCastleArt => !string.IsNullOrWhiteSpace(_castleArtImageId);
        [DataSourceProperty] public bool ShowCastleApprovedFallback => !HasCastleArt;
        [DataSourceProperty] public bool InputEnabled { get => _inputEnabled; private set { if (_inputEnabled == value) return; _inputEnabled = value; OnPropertyChangedWithValue(value); OnPropertyChanged(nameof(CanAnnounce)); } }

        private void SetBackgroundIdentifier()
        {
            try
            {
                CharacterCode code = Hero.MainHero?.CharacterObject == null ? null : CharacterCode.CreateFrom(Hero.MainHero.CharacterObject);
                CharacterImageIdentifierVM identifier = string.IsNullOrWhiteSpace(code?.Code) ? null : new CharacterImageIdentifierVM(code);
                BackgroundImageId = identifier?.Id ?? string.Empty;
                BackgroundAdditionalArgs = identifier?.AdditionalArgs ?? string.Empty;
                BackgroundTextureProviderName = identifier?.TextureProviderName ?? "CharacterImageTextureProvider";
            }
            catch
            {
                BackgroundImageId = string.Empty;
                BackgroundAdditionalArgs = string.Empty;
                BackgroundTextureProviderName = "CharacterImageTextureProvider";
            }
        }

        private void SetPlayerPortraitIdentifier()
        {
            try
            {
                CharacterCode code = Hero.MainHero?.CharacterObject == null ? null : CharacterCode.CreateFrom(Hero.MainHero.CharacterObject);
                CharacterImageIdentifierVM identifier = string.IsNullOrWhiteSpace(code?.Code) ? null : new CharacterImageIdentifierVM(code);
                _playerPortraitId = identifier?.Id ?? string.Empty;
                _playerPortraitAdditionalArgs = identifier?.AdditionalArgs ?? string.Empty;
                _playerPortraitTextureProviderName = identifier?.TextureProviderName ?? "CharacterImageTextureProvider";
            }
            catch
            {
                _playerPortraitId = string.Empty;
                _playerPortraitAdditionalArgs = string.Empty;
                _playerPortraitTextureProviderName = "CharacterImageTextureProvider";
            }
        }

        [DataSourceProperty]
        public bool IsBusy
        {
            get { return _isBusy; }
            set
            {
                if (value != _isBusy)
                {
                    _isBusy = value;
                    _view?.RefreshAvailability();
                    RefreshContinueAvailability();
                    if (!value && _view != null) _ = _view.RestoreAsync();
                    OnPropertyChangedWithValue(value);
                    OnPropertyChanged(nameof(CanAnnounce));
                }
            }
        }

        public async void ExecuteAnnounce()
        {
            if (!ShowLifeControls || _isFinalized || IsBusy || !InputEnabled) return;
            if (!ReignNpcLivesClient.NpcLivesOptions.Allows("announcement"))
            { AddSystemLine("Party announcements are disabled in Options.", false); return; }
            string text = InputText ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text)) return;
            if (ActionDraft != null || !Composer.TryCaptureSighting(text, out string sighting) || sighting != null)
            { AddSystemLine("Remove the action before making an announcement.", false); return; }
            if (text.Length > 6000) { AddSystemLine("Keep the announcement within 6,000 characters.", false); return; }
            var party = TaleWorlds.CampaignSystem.Party.MobileParty.MainParty;
            if (party == null || !party.MemberRoster.GetTroopRoster().Any(r => r.Number > 0 && r.Character.IsHero
                && r.Character.HeroObject != Hero.MainHero && r.Character.HeroObject.IsAlive
                && !r.Character.HeroObject.IsPrisoner && r.Character.HeroObject.PartyBelongedTo == party))
            { AddSystemLine("No party members are gathered to hear this announcement.", false); return; }
            IsBusy = true;
            try
            {
                string id = "announcement_" + Guid.NewGuid().ToString("N");
                ReignConversationInputJournal.Save(ReignServerClient.GetCampaignId(), ReignServices.WorldHistory?.TimelineId ?? "main",
                    Hero.MainHero.StringId, id, text, session: id);
                var owner = ReignServices.NpcLives ?? throw new InvalidOperationException("Party information is unavailable.");
                // This captures the actual native party roster, never the location list or selected speakers.
                await owner.AnnounceAsync(text, id);
                InputText = "";
                AddSystemLine("Announcement queued for your party. Members may share their thoughts when you approach them later.", false);
            }
            catch (Exception ex) { AddSystemLine(ex.Message, false); }
            finally { IsBusy = false; }
        }
        public void ExecutePartyRecords()
        {
            if (IsBusy || !ShowPartyRecords) return;
            ExecuteClose();
            ReignServices.NpcLives?.OpenPartyRecords();
        }
        public async void ExecuteSend()
        {
            if (!CheckContinuedPartyPresence() || _isFinalized || IsBusy || !InputEnabled
                || _activeBatchTask?.IsCompleted == false) return;
            string text = InputText ?? string.Empty;
            bool empty = string.IsNullOrWhiteSpace(text);
            // Captured where the click is accepted; awaited continuations resume off-thread.
            ReignServerClient.RequestFence sendFence = ReignServerClient.RequestFence.Capture();
            Hero sendPlayer = Hero.MainHero;
            if (CanApproach && (empty || !ShowLifeControls && _lifeApproachedKey != LifeAudienceKey(GetSelectedHeroes())))
            {
                var opening = RequestLifeOpening(GetSelectedHeroes()); _activeBatchTask = opening;
                var opened = await opening;
                if (!opened.Ok || string.IsNullOrWhiteSpace(text)) return;
            }
            // The send itself is accepted on the game thread for the same screen, load and player.
            Task<ReignPartyChatBatchResult> batch = await ReignMainThread.InvokeAsync(() =>
                !_isFinalized && sendFence.IsCurrent() && ReferenceEquals(sendPlayer, Hero.MainHero)
                    ? (empty ? BeginNpcWait() : BeginPlayerSend(text)) : null);
            if (batch == null) return;
            await batch;
            await ReignMainThread.InvokeAsync(() =>
            {
                if (_isFinalized || !sendFence.IsCurrent()) return;
                if (ReferenceEquals(_activeBatchTask, batch))
                {
                    _activeBatchTask = null;
                }
                RefreshLabels();
                PersistCastleTranscript();
            });
        }

        // Game thread only. Waiting advances the NPC scene without adding a player contribution.
        private Task<ReignPartyChatBatchResult> BeginNpcWait()
        {
            if (!ShowLifeControls || !HasSceneContribution || _isFinalized || IsBusy || !InputEnabled
                || _activeBatchTask?.IsCompleted == false || ActionDraft != null) return null;
            List<Hero> activeHeroes = GetSelectedHeroes();
            if (activeHeroes.Count == 0) { AddSystemLine("Select one or more characters before waiting.", false); return null; }

            _session.BeginWaitTurn();
            RememberConversationHeroes(activeHeroes);
            Task<ReignPartyChatBatchResult> batch = RequestLiveNpcTurns(activeHeroes, string.Empty,
                suppressRelationshipAssessment: true, waitForNpcs: true);
            _activeBatchTask = batch;
            return batch;
        }

        // Game thread only. Returns null when the turn is not admitted.
        private Task<ReignPartyChatBatchResult> BeginPlayerSend(string text)
        {
            if (_isFinalized || string.IsNullOrWhiteSpace(text) || IsBusy || !InputEnabled)
            {
                return null;
            }

            if (!Composer.TryCaptureSighting(text, out string pickedLocalSightingSubjectId))
            {
                AddSystemLine("The campaign changed. Clear the question and choose the lord again.", false);
                return null;
            }
            var actionDraft = ActionDraft == null ? null : Reign.Client.Actions.ReignActionService.Copy(ActionDraft);
            List<Hero> activeHeroes = GetSelectedHeroes();
            if (actionDraft != null && !activeHeroes.Any(h => h.StringId == actionDraft.NpcId))
            { AddSystemLine("Select the character addressed by your action before sending it.", false); return null; }
            if (activeHeroes.Count == 0) { AddSystemLine("Select one or more characters before expecting a reply.", false); return null; }
            string playerName = Hero.MainHero?.Name?.ToString() ?? "Player";
            try { ReignConversationInputJournal.Save(ReignServerClient.GetCampaignId(),
                ReignServices.WorldHistory?.TimelineId ?? "main", Hero.MainHero?.StringId ?? "",
                _session.SessionId + "_turn_" + (_session.PlayerInputCount + 1), text, session: _session.SessionId); }
            catch (Exception ex) { AddSystemLine("Your message could not be saved locally: " + ex.Message, false); return null; }
            _session.RegisterPlayerInput();
            AddChatLine(playerName, text, "player");
            _session.RecordTranscriptLine(playerName, text, Hero.MainHero?.StringId ?? string.Empty, "player");
            InputText = string.Empty;

            if (activeHeroes.Count == 0)
            {
                AddSystemLine("Select one or more characters before expecting a reply.", false);
                RefreshLabels();
                return null;
            }

            RememberConversationHeroes(activeHeroes);
            Task<ReignPartyChatBatchResult> batch = RequestLiveNpcTurns(activeHeroes, text,
                suppressRelationshipAssessment: _targetedReviewMode, actionDraft: actionDraft,
                pickedLocalSightingSubjectId: pickedLocalSightingSubjectId);
            _activeBatchTask = batch;
            return batch;
        }

        public async Task<ReignPartyChatBatchResult> SendAutomationLineAsync(
            string text,
            string auditRunId,
            int sceneIndex,
            int turnIndex,
            string correlationBase = "")
        {
            text = text ?? string.Empty;
            ReignPartyChatBatchResult rejected = new ReignPartyChatBatchResult();
            if (!await WaitForAutomationReadyAsync().ConfigureAwait(false))
            {
                rejected.Error = "Timed out waiting for party chat to become ready.";
                return rejected;
            }

            List<Hero> activeHeroes = null;
            bool accepted = await ReignMainThread.InvokeAsync(() =>
            {
                if (_isFinalized || _banterReadOnly || !InputEnabled || !CheckContinuedPartyPresence())
                {
                    rejected.Error = "Party chat closed.";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(text))
                {
                    rejected.Error = "No text was supplied.";
                    return false;
                }
                if (IsBusy)
                {
                    rejected.Error = "Party chat is busy.";
                    return false;
                }

                activeHeroes = GetAutomationSelectedHeroes();
                if (activeHeroes.Count == 0)
                {
                    rejected.Error = "No party-chat participants are selected.";
                    return false;
                }

                string playerName = Hero.MainHero?.Name?.ToString() ?? "Player";
                try { ReignConversationInputJournal.Save(ReignServerClient.GetCampaignId(),
                    ReignServices.WorldHistory?.TimelineId ?? "main", Hero.MainHero?.StringId ?? "",
                    _session.SessionId + "_turn_" + (_session.PlayerInputCount + 1), text, session: _session.SessionId); }
                catch (Exception ex) { rejected.Error = "Your message could not be saved locally: " + ex.Message; return false; }
                _session.RegisterPlayerInput();
                AddChatLine(playerName, text, "player");
                _session.RecordTranscriptLine(playerName, text, Hero.MainHero?.StringId ?? string.Empty, "player");
                InputText = string.Empty;
                RememberConversationHeroes(activeHeroes);
                return true;
            }).ConfigureAwait(false);
            if (!accepted)
            {
                return rejected;
            }

            Task<ReignPartyChatBatchResult> batch = RequestLiveNpcTurns(
                activeHeroes,
                text,
                auditRunId,
                sceneIndex,
                turnIndex,
                false,
                correlationBase);
            _activeBatchTask = batch;
            ReignPartyChatBatchResult result = await batch.ConfigureAwait(false);
            if (ReferenceEquals(_activeBatchTask, batch))
            {
                _activeBatchTask = null;
            }
            await ReignMainThread.InvokeAsync(() => { if (!_isFinalized) RefreshLabels(); }).ConfigureAwait(false);
            return result;
        }

        private async Task<bool> WaitForAutomationReadyAsync()
        {
            Stopwatch timer = Stopwatch.StartNew();
            TimeSpan timeout = TimeSpan.FromMinutes(10);
            while (timer.Elapsed < timeout)
            {
                Task activeBatch = _activeBatchTask;
                bool busy = await ReignMainThread.InvokeAsync(() => IsBusy).ConfigureAwait(false);
                if (!busy && (activeBatch == null || activeBatch.IsCompleted))
                {
                    return true;
                }

                await Task.Delay(250).ConfigureAwait(false);
            }

            return false;
        }

        public bool SelectAutomationHeroes(IEnumerable<Hero> heroes)
        {
            List<string> orderedIds = (heroes ?? Enumerable.Empty<Hero>())
                .Where(hero => hero != null && !string.IsNullOrWhiteSpace(hero.StringId))
                .Select(hero => hero.StringId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (HasRegularPartyRoster && orderedIds.Count > PartyChatAudience.MaximumNpcSpeakers) return false;

            HashSet<string> ids = new HashSet<string>(orderedIds, StringComparer.OrdinalIgnoreCase);
            foreach (ReignPartyChatMemberVM member in PartyMembers)
            {
                member.IsActive = member.Hero != null && ids.Contains(member.Hero.StringId);
            }
            _automationHeroOrder.Clear();
            _automationHeroOrder.AddRange(orderedIds);
            RefreshLabels();
            return ids.Count >= 2 && GetSelectedHeroes().Count == ids.Count;
        }

        public async Task<ReignConversationFinishResult> FinishAutomationSceneAsync(string reason)
        {
            _conversationFinishRequested = true;
            Task batch = _activeBatchTask;
            if (batch != null)
            {
                try { await batch.ConfigureAwait(false); }
                catch { }
            }
            string sessionId = await EnsureConversationSessionAsync(_conversationHeroes).ConfigureAwait(false);
            return await ReignServerClient.FinishPartyChatConversationSessionAsync(
                _session,
                _conversationHeroes,
                reason ?? "party_dialogue_audit_scene").ConfigureAwait(false);
        }

        public void AddAutomationSystemLine(string text)
        {
            AddSystemLine(text, false);
        }

        public void ExecuteSelectAll()
        {
            if (IsHomesMode) return;
            if (HasRegularPartyRoster)
            {
                // Keep existing choices and fill remaining seats in roster order.
                var ids = new HashSet<string>(PartyChatAudience.SelectNpcIds(
                    GetSelectedHeroes().Select(hero => hero.StringId)
                        .Concat(PartyMembers.Select(member => member.Hero?.StringId)), Hero.MainHero?.StringId),
                    StringComparer.OrdinalIgnoreCase);
                foreach (ReignPartyChatMemberVM member in PartyMembers)
                    member.IsActive = ids.Contains(member.Hero?.StringId);
            }
            else
            {
                foreach (ReignPartyChatMemberVM member in PartyMembers)
                    member.IsActive = true;
            }

            RefreshLabels();
        }

        public void ExecuteClearSelection()
        {
            if (IsHomesMode)
            {
                if (IsBusy) return;
                ExecuteClose();
                ReignPartyChatScreenManager.OpenHomes(_homesSettlement);
                return;
            }
            if (_targetedReviewMode) return;
            foreach (ReignPartyChatMemberVM member in PartyMembers)
            {
                member.IsActive = false;
            }

            RefreshLabels();
        }

        public void ExecuteClose()
        {
            ReignLog.Info("Party chat close clicked.");
            PersistPartyChat();
            RequestConversationFinish("closed_by_player");
            _closeScreen?.Invoke();
        }

        public void ExecuteClosePortraitPreview()
        {
            IsPortraitPreviewVisible = false;
            _portraitPreviewCacheKey = string.Empty;
            OnPropertyChanged(nameof(PortraitPreviewCacheKey));
        }

        public void ExecutePreviewPlayerPortrait()
        {
            PortraitPreviewName = Hero.MainHero?.Name?.ToString() ?? "Player";
            PortraitPreviewId = PlayerPortraitId;
            PortraitPreviewAdditionalArgs = PlayerPortraitAdditionalArgs;
            PortraitPreviewTextureProviderName = PlayerPortraitTextureProviderName;
            _portraitPreviewCacheKey = PlayerPortraitCacheKey;
            OnPropertyChanged(nameof(PortraitPreviewCacheKey));
            IsPortraitPreviewVisible = !string.IsNullOrWhiteSpace(PortraitPreviewId)
                || !string.IsNullOrWhiteSpace(_portraitPreviewCacheKey);
        }

        public void ExecuteNoOp()
        {
        }

        public void SetOverlayVisible(bool isVisible)
        {
            IsOverlayVisible = isVisible;
        }

        internal readonly ReignSpeech Speech = new ReignSpeech();

        public override void OnFinalize()
        {
            Speech.Dispose();
            ReignActionBuilder.CloseFor(this);
            _composer?.Dispose();
            if (_isFinalized) return;
            PersistPartyChat();
            _isFinalized = true;
            _view?.Close();
            try { PersistCastleTranscript(); }
            finally
            {
                try { RequestConversationFinish("screen_finalized"); }
                finally { base.OnFinalize(); }
            }
            ReignLog.Info("Party chat finalized.");
        }

        private async Task<ReignPartyChatBatchResult> RequestLiveNpcTurns(
            List<Hero> activeHeroes, string playerText, string auditRunId = "",
            int auditSceneIndex = -1, int auditTurnIndex = -1, bool requireStillSelected = true,
            string correlationBase = "", bool castleOpening = false, bool openingTurn = false,
            bool suppressRelationshipAssessment = false,
            Reign.Core.Contracts.Actions.ActionAgreement actionDraft = null,
            bool waitForNpcs = false, string pickedLocalSightingSubjectId = null)
        {
            if (_isFinalized) return new ReignPartyChatBatchResult { Error = "Conversation closed." };
            // The batch owner is captured on the game thread where the turn is accepted:
            // this screen, the original load fence and the original player.
            PartyTurnOwner owner = null;
            if (!await ReignMainThread.InvokeAsync(() =>
                {
                    if (!CheckContinuedPartyPresence()) return false;
                    owner = new PartyTurnOwner(ReignServerClient.RequestFence.Capture(), Hero.MainHero);
                    return true;
                }).ConfigureAwait(false))
                return new ReignPartyChatBatchResult { Error = "The previous party chat is no longer available here." };
            Func<bool> turnCurrent = () => IsPartyTurnCurrent(owner);
            await ReignMainThread.InvokeAsync(() =>
            {
                _guestReviewSession?.BeginTurn();
                if (!_isFinalized && _targetedReviewMode) TargetedReviewProviderFailed = true;
            }).ConfigureAwait(false);
            ReignPartyChatBatchResult result = null;
            try
            {
                if (_isFinalized) return new ReignPartyChatBatchResult { Error = "Conversation closed." };
                result = await RequestLiveNpcTurnsCore(activeHeroes, playerText, turnCurrent, auditRunId, auditSceneIndex,
                    auditTurnIndex, requireStillSelected, correlationBase, castleOpening, openingTurn,
                    suppressRelationshipAssessment, actionDraft, waitForNpcs, pickedLocalSightingSubjectId).ConfigureAwait(false);
                return result;
            }
            finally
            {
                await ReignMainThread.InvokeAsync(() =>
                {
                    // Keep the receipt tracker alive after close, but never mutate the finalized view.
                    var ids = (result?.Replies ?? new List<ReignPartyChatReply>())
                        .SelectMany(reply => reply.QueuedActions.OfType<JObject>())
                        .Select(row => row["record"] as JObject ?? row)
                        .Where(row => (row.Value<string>("command") ?? row.Value<string>("type") ?? "")
                            .IndexOf("temporary", StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(row => row.Value<string>("actionId") ?? row.Value<string>("serverActionId"));
                    _guestReviewSession?.CompleteTurn(result?.Ok == true, ids);
                    if (!turnCurrent()) return;
                    if (_targetedReviewMode) TargetedReviewProviderFailed = result?.Ok != true;
                    RefreshTargetedReviewReceipt();
                    PersistPartyChat();
                    // The core owns ordinary chat's busy state. Only the review tracker defers its reset.
                    if (_guestReviewSession != null)
                    {
                        IsBusy = false;
                        BusyText = string.Empty;
                    }
                }).ConfigureAwait(false);
            }
        }

        // Game thread only. A closed screen, a changed load or a changed player owns no
        // later dispatch, presentation or native effect of this batch.
        private sealed class PartyTurnOwner
        {
            internal PartyTurnOwner(ReignServerClient.RequestFence fence, Hero player) { Fence = fence; Player = player; }
            internal ReignServerClient.RequestFence Fence { get; }
            internal Hero Player { get; }
        }

        private bool IsPartyTurnCurrent(PartyTurnOwner owner) => owner != null && !_isFinalized
            && owner.Fence.IsCurrent() && ReferenceEquals(owner.Player, Hero.MainHero);

        public void RefreshTargetedReviewReceipt()
        {
            if (_isFinalized || _guestReviewSession == null) return;
            foreach (string id in _guestReviewSession.ActionIds)
            {
                var action = ReignServices.AI?.Actions.FirstOrDefault(x => x.ActionId == id);
                string status = action?.Status.ToString() ?? "Pending";
                if (!_shownReviewReceipts.Add(id + ":" + status)) continue;
                string message = action?.Status == ReignWorldActionStatus.Completed
                    ? "Guest action applied. The native agreement has been updated."
                    : action?.IsTerminal == true
                        ? "Guest action was not applied: " + (action.FailureReason ?? status) + " Review again or explicitly let the guest depart."
                        : "Guest agreement accepted; waiting for native execution. The review is not resolved yet.";
                AddSystemLine(message, false);
            }
        }

        private async Task<ReignPartyChatBatchResult> RequestLiveNpcTurnsCore(
            List<Hero> activeHeroes,
            string playerText,
            Func<bool> turnCurrent,
            string auditRunId = "",
            int auditSceneIndex = -1,
            int auditTurnIndex = -1,
            bool requireStillSelected = true,
            string correlationBase = "",
            bool castleOpening = false,
            bool openingTurn = false,
            bool suppressRelationshipAssessment = false,
            Reign.Core.Contracts.Actions.ActionAgreement actionDraft = null,
            bool waitForNpcs = false, string pickedLocalSightingSubjectId = null)
        {
            ReignPartyChatBatchResult batchResult = new ReignPartyChatBatchResult();
            // Every view/native access after an await runs in a game-thread callback that
            // first tests this batch's owner (screen, original load and player).
            JObject historyRequest = !castleOpening ? null : await ReignMainThread.InvokeAsync(() =>
                !turnCurrent() || !_castleMode || ChatLines.Count != 0 || string.IsNullOrWhiteSpace(_session.SessionId) ? null
                    : new JObject
                    {
                        ["campaignId"] = ReignServerClient.GetCampaignId(),
                        ["conversationSessionId"] = _session.SessionId.Trim(),
                        ["playerHeroStringId"] = Hero.MainHero?.StringId ?? "",
                        ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
                        ["limit"] = 36
                    }).ConfigureAwait(false);
            if (historyRequest != null)
            {
                try
                {
                    JObject response = await ReignServerClient.PostJsonAsync(
                        "/party-chat/history",
                        historyRequest).ConfigureAwait(false);
                    JArray rows = response.Value<bool?>("ok") == true
                        ? response["lines"] as JArray
                        : null;
                    rows = rows ?? new JArray();
                    bool recovered = await ReignMainThread.InvokeAsync(() =>
                    {
                        if (!turnCurrent()) return false;
                        ReignConversationInputJournal.AppendPending(rows, historyRequest.Value<string>("campaignId"),
                            historyRequest.Value<string>("timelineId"), historyRequest.Value<string>("playerHeroStringId"), session: _session.SessionId);
                        _pendingRecoveredTranscript = new List<ReignPartyChatTranscriptLine>();
                        foreach (JObject row in rows.OfType<JObject>())
                        {
                            ReignPartyChatTranscriptLine line = row.ToObject<ReignPartyChatTranscriptLine>();
                            if (line != null && !string.IsNullOrWhiteSpace(line.Text))
                            {
                                _pendingRecoveredTranscript.Add(line);
                            }
                        }

                        return _pendingRecoveredTranscript.Count > 0 && ApplyPendingRecoveredTranscript();
                    }).ConfigureAwait(false);
                    if (recovered)
                    {
                        batchResult.SessionId = _session.SessionId;
                        batchResult.Ok = true;
                        return batchResult;
                    }
                }
                catch (Exception ex)
                {
                    _pendingRecoveredTranscript = null;
                    ReignLog.Warn("Party chat transcript recovery failed: " + ex.Message);
                }
            }

            bool admitted = await ReignMainThread.InvokeAsync(() =>
            {
                if (!turnCurrent()) return false;
                if (castleOpening)
                {
                    _session.BeginOpeningTurn();
                }
                IsBusy = true;
                if (string.IsNullOrWhiteSpace(auditRunId)) Speech.Prepare();
                BusyText = castleOpening
                    ? "Preparing the room conversation..."
                    : "Waiting for Bannerlord Reign...";
                return true;
            }).ConfigureAwait(false);
            if (!admitted)
            {
                batchResult.Error = "Conversation closed.";
                return batchResult;
            }
            Stopwatch timer = Stopwatch.StartNew();
            bool anyReply = false;
            bool anyStatusOnly = false;
            bool hadFailure = false;
            int expectedSpeakerCount = 0;
            ReignXpInteraction xp = waitForNpcs ? null : await ReignXpClient.BeginXpInteractionAsync().ConfigureAwait(false);
            string xpReceipt = "conversation:party:" + (string.IsNullOrWhiteSpace(correlationBase)
                ? _session.CurrentSceneTurnId : correlationBase);

            try
            {
                // The session start reads native party/location state in its synchronous
                // prefix, so it starts inside a guarded game-thread callback.
                Task<string> sessionTask = await ReignMainThread.InvokeAsync(() =>
                    turnCurrent() ? EnsureConversationSessionAsync(activeHeroes) : null).ConfigureAwait(false);
                if (sessionTask == null)
                {
                    hadFailure = true;
                    batchResult.Error = "Conversation closed.";
                    return batchResult;
                }
                string sessionId = await sessionTask.ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(sessionId))
                {
                    hadFailure = true;
                    batchResult.Error = "Bannerlord Reign could not start the party conversation session.";
                    await ReignMainThread.InvokeAsync(() => { if (turnCurrent()) AddSystemLine(batchResult.Error, false); }).ConfigureAwait(false);
                    return batchResult;
                }

                batchResult.SessionId = sessionId;
                batchResult.ExchangeId = _session.CurrentSceneTurnId;

                string sceneInterface = _castleMode ? "castle_keep_location" : IsHomesMode ? "settlement_home"
                    : _targetedReviewMode ? "temporary_guest_review" : "";
                JObject speakingFloor = await ReignServerClient.RequestPartyChatTurnPlanAsync(_session, activeHeroes, playerText, castleOpening || openingTurn, actionDraft?.NpcId ?? "",
                    turnCurrent, waitForNpcs, sceneInterface).ConfigureAwait(false);
                if (speakingFloor.Value<bool?>("ok") != true || !(speakingFloor["responseOrder"] is JArray plannedOrder)
                    || waitForNpcs && speakingFloor.Value<bool?>("partyChatWait") != true)
                {
                    hadFailure = true;
                    batchResult.Error = "Bannerlord Reign could not prepare the group turn: " + (speakingFloor.Value<string>("error")
                        ?? (waitForNpcs ? "the server did not acknowledge the Wait turn" : "missing speaking plan"));
                    await ReignMainThread.InvokeAsync(() => { if (turnCurrent()) AddSystemLine(batchResult.Error, false); }).ConfigureAwait(false);
                    return batchResult;
                }
                var plannedIds = plannedOrder.Values<string>().ToList();
                if (plannedIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != plannedIds.Count
                    || plannedIds.Any(id => !activeHeroes.Any(hero => hero.StringId.Equals(id, StringComparison.OrdinalIgnoreCase))))
                {
                    hadFailure = true;
                    batchResult.Error = "The group speaking plan contains an unavailable participant.";
                    await ReignMainThread.InvokeAsync(() => { if (turnCurrent()) AddSystemLine(batchResult.Error, false); }).ConfigureAwait(false);
                    return batchResult;
                }
                List<Hero> orderedSpeakers = plannedIds.Select(id => activeHeroes.First(hero => hero.StringId.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
                expectedSpeakerCount = orderedSpeakers.Count;
                for (int speakerIndex = 0; speakerIndex < orderedSpeakers.Count; speakerIndex++)
                {
                    if (_isFinalized) break;
                    Hero speaker = orderedSpeakers[speakerIndex];
                    int speakerPosition = speakerIndex + 1;
                    if (speaker == null) continue;
                    // One guarded game-thread capture per routed speaker, in the planned
                    // order: owner, selection and the native labels this request needs.
                    // A stale owner stops every later dispatch of this batch.
                    PartySpeakerCapture capture = await ReignMainThread.InvokeAsync(() =>
                    {
                        if (!turnCurrent()) return null;
                        var snapshot = new PartySpeakerCapture
                        {
                            Selected = !requireStillSelected || IsStillSelected(speaker),
                            Name = speaker.Name?.ToString(),
                            ScenePrompt = _castleMode ? (_castleSession?.DialoguePromptSnapshot ?? string.Empty) : IsHomesMode ? _homeContext : _targetedReviewContext,
                            FamilyChambers = string.Equals(_castleSession?.InteractionMode, "family_chambers", StringComparison.OrdinalIgnoreCase),
                            ChildHeroIdsCsv = _castleSession?.ChildHeroIdsCsv ?? string.Empty,
                            FamilyScenePlanJson = _castleSession?.ScenePlanJson ?? "{}",
                            HomeVenue = IsHomesMode ? "at " + _homeResident.Name + "'s home in " + _homesSettlement.Name : ""
                        };
                        if (snapshot.Selected && string.IsNullOrWhiteSpace(auditRunId))
                        {
                            Speech.Warm(speaker);
                            if (speakerPosition < orderedSpeakers.Count)
                                Speech.Warm(orderedSpeakers[speakerPosition]);
                        }
                        if (snapshot.Selected && castleOpening)
                            BusyText = CastleOpeningProgressText(snapshot.Name, speakerPosition, orderedSpeakers.Count);
                        else if (snapshot.Selected)
                            BusyText = "Waiting for " + snapshot.Name + " (" + speakerPosition + "/" + orderedSpeakers.Count + ")...";
                        return snapshot;
                    }).ConfigureAwait(false);
                    if (capture == null) break;
                    if (!capture.Selected)
                    {
                        continue;
                    }

                    string effectiveCorrelationBase = string.IsNullOrWhiteSpace(
                            correlationBase)
                        ? auditRunId
                        : correlationBase;
                    string correlationId = string.IsNullOrWhiteSpace(
                            effectiveCorrelationBase)
                        ? string.Empty
                        : effectiveCorrelationBase + "-s" + (auditSceneIndex + 1) + "-t" + (auditTurnIndex + 1) + "-npc-" + speaker.StringId;
                    ReignPartyChatReply reply = await ReignServerClient.RequestPartyChatResponseAsync(
                        _session,
                        speaker,
                        activeHeroes,
                        playerText,
                        correlationId,
                        auditRunId,
                        auditSceneIndex,
                        auditTurnIndex,
                        capture.ScenePrompt,
                        _castleRoomName,
                        castleOpening || openingTurn,
                        capture.FamilyChambers,
                        capture.ChildHeroIdsCsv,
                        capture.FamilyScenePlanJson,
                        capture.HomeVenue,
                        speakingFloor, speaker.StringId == actionDraft?.NpcId ? actionDraft : null,
                        turnCurrent, pickedLocalSightingSubjectId).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(reply.SpeakerName)) reply.SpeakerName = capture.Name ?? string.Empty;
                    batchResult.Replies.Add(reply);

                    // Presentation, sanitizing (it reads native names) and the transcript
                    // share one owner-checked callback. Existing action receipts follow the
                    // NPC line as separate system lines and never enter the NPC transcript.
                    string presented = await ReignMainThread.InvokeAsync(() =>
                    {
                        if (!turnCurrent()) return "stale";
                        if (!reply.Ok)
                        {
                            AddSystemLine("Bannerlord Reign failed for " + capture.Name + ": " + FriendlyServerError(reply.Error), false);
                            return "failed";
                        }
                        string clean = SanitizeReplyText(reply.Text, speaker, activeHeroes);
                        bool silent = string.IsNullOrWhiteSpace(clean) || IsSilence(clean);
                        if (!silent)
                        {
                            string speakerName = capture.Name ?? "NPC";
                            _session.RecordTranscriptLine(speakerName, clean, speaker.StringId, "npc",
                                reply.PrivateAudienceHeroStringId);
                            AddChatLine(speakerName, clean, "npc");
                            ReignLog.Info("Dialogue visible channel=party speaker=" + speakerPosition
                                + " elapsedMs=" + timer.ElapsedMilliseconds);
                            if (string.IsNullOrWhiteSpace(auditRunId) && reply.SpeakerHeroStringId == speaker.StringId)
                                Speech.Say(speaker, clean, string.IsNullOrEmpty(reply.ExchangeId)
                                    ? reply.CorrelationId : reply.ExchangeId, reply.PrivateAudienceHeroStringId, reply.Participation);
                        }
                        bool anyStatusLine = false;
                        foreach (string statusLine in ReignStructuredActionClient.NativeStatusLines(reply.RawResponse))
                        {
                            AddSystemLine(statusLine, false);
                            anyStatusLine = true;
                        }
                        // An accepted status-only reply was presented; it is not a silent turn.
                        return silent ? (anyStatusLine ? "status" : "silent") : "spoke";
                    }).ConfigureAwait(false);
                    if (presented == "stale") break;
                    if (presented == "failed")
                    {
                        hadFailure = true;
                        if (IsBatchFatalError(reply.Error))
                        {
                            break;
                        }
                        continue;
                    }
                    if (presented == "silent" || presented == "status")
                    {
                        if (presented == "status") anyStatusOnly = true;
                        ReignLog.Info("Party chat NPC " + (presented == "status" ? "returned only status lines" : "stayed silent") + " speaker=" + speaker.StringId);
                        continue;
                    }
                    anyReply = true;

                    if (!string.IsNullOrWhiteSpace(reply.TimingSummary))
                    {
                        ReignLog.Info("Party chat timing hero=" + speaker.StringId + " " + reply.TimingSummary + " clientMs=" + reply.ClientTotalMs);
                    }
                }

                if (!_isFinalized && !hadFailure && batchResult.Replies.Count > 0 && batchResult.Replies.Count == orderedSpeakers.Count && batchResult.Replies.All(x => x.Ok)
                    && !suppressRelationshipAssessment
                    && !string.Equals(_castleSession?.InteractionMode, "family_chambers", StringComparison.OrdinalIgnoreCase))
                {
                    if (castleOpening)
                    {
                        await ReignMainThread.InvokeAsync(() => { if (turnCurrent()) BusyText = "Reviewing the opening conversation..."; }).ConfigureAwait(false);
                    }
                    // The adjudication capture is owner-checked in its own game-thread callback.
                    JObject relationshipResult = await ReignCorrespondenceClient.ApplyConversationRelationshipAssessmentsAsync(
                        batchResult.ExchangeId,
                        "party_chat",
                        activeHeroes,
                        batchResult.Replies.Select(x => x.RawResponse),
                        batchResult.Replies.Select(x => x.CorrelationId).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty,
                        turnCurrent).ConfigureAwait(false);
                    if (relationshipResult.Value<bool?>("ok") != true)
                    {
                        hadFailure = true;
                        batchResult.Error = "Conversation relationship evaluation failed: " + (relationshipResult.Value<string>("error") ?? "unknown error");
                        await ReignMainThread.InvokeAsync(() => { if (turnCurrent()) AddSystemLine(batchResult.Error, false); }).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                timer.Stop();
                await ReignMainThread.InvokeAsync(() =>
                {
                    if (!turnCurrent() || _guestReviewSession != null) return;
                    IsBusy = false;
                    BusyText = string.Empty;
                }).ConfigureAwait(false);
                ReignLog.Info("Party chat batch clientMs=" + timer.ElapsedMilliseconds + " activeHeroes=" + activeHeroes.Count);
            }

            bool stillCurrent = await ReignMainThread.InvokeAsync(() =>
            {
                if (!turnCurrent()) return false;
                if (!anyReply && !anyStatusOnly && !hadFailure)
                    AddSystemLine(waitForNpcs ? "The scene stays quiet." : "No one answers just yet.", false);
                PersistCastleTranscript();
                return true;
            }).ConfigureAwait(false);
            batchResult.Ok = !hadFailure && batchResult.Replies.Count == expectedSpeakerCount && batchResult.Replies.All(reply => reply.Ok);
            if (!waitForNpcs && stillCurrent && batchResult.Ok && anyReply && !castleOpening && !openingTurn
                && !string.IsNullOrWhiteSpace(playerText) && string.IsNullOrWhiteSpace(auditRunId))
                await ReignMainThread.InvokeAsync(() => { if (turnCurrent()) xp.Award(xpReceipt, ReignXpSkill.Charm, ReignXpRules.ConversationXp, ReignXpReason.Conversation); }).ConfigureAwait(false);
            if (!batchResult.Ok && string.IsNullOrWhiteSpace(batchResult.Error))
            {
                batchResult.Error = string.Join("; ", batchResult.Replies.Where(reply => !reply.Ok)
                    .Select(reply => (reply.SpeakerName ?? reply.SpeakerHeroStringId) + ": " + reply.Error));
            }
            return batchResult;
        }

        private sealed class PartySpeakerCapture
        {
            internal bool Selected;
            internal string Name;
            internal string ScenePrompt;
            internal bool FamilyChambers;
            internal string ChildHeroIdsCsv;
            internal string FamilyScenePlanJson;
            internal string HomeVenue;
        }

        private void RestoreCastleTranscript()
        {
            if (_castleSession == null) return;
            try
            {
                List<ReignPartyChatTranscriptLine> lines = JsonConvert.DeserializeObject<List<ReignPartyChatTranscriptLine>>(
                    _castleSession.ReadTranscriptJson())
                    ?? new List<ReignPartyChatTranscriptLine>();
                _session.RestoreTranscript(lines);
                foreach (ReignPartyChatTranscriptLine line in lines) AddChatLine(line.Speaker, line.Text, line.Role, line.ExchangeId);
            }
            catch (Exception ex) { ReignLog.Warn("Castle Chat transcript restore failed: " + ex.Message); }
        }

        private void PersistCastleTranscript()
        {
            if (!_castleMode || _castleSession == null) return;
            _castleSession.WriteTranscriptJson(
                JsonConvert.SerializeObject(_session.RecentTranscriptEntries, Formatting.None));
            _castleSession.OpeningStatus = _session.RecentTranscriptEntries.Any(x => x.Role == "npc") ? "complete" : _castleSession.OpeningStatus;
            _castleSession.Revision++;
        }

        private List<ReignPartyChatTranscriptLine> _pendingRecoveredTranscript;

        private bool ApplyPendingRecoveredTranscript()
        {
            List<ReignPartyChatTranscriptLine> recovered = _pendingRecoveredTranscript;
            _pendingRecoveredTranscript = null;
            if (ChatLines.Count > 0 || recovered == null || recovered.Count == 0)
            {
                return ChatLines.Count > 0;
            }

            _session.RestoreTranscript(recovered);
            foreach (ReignPartyChatTranscriptLine line in recovered)
            {
                AddChatLine(line.Speaker, line.Text, line.Role, line.ExchangeId);
            }
            ScrollToRestoredTranscript();
            PersistCastleTranscript();
            ReignLog.Info("Castle Chat transcript recovered from server session="
                + _session.SessionId + " lines=" + recovered.Count);
            return true;
        }
    }
}
