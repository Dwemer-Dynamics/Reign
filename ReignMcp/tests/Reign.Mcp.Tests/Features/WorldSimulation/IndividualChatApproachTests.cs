using System.Diagnostics;

namespace Reign.Mcp.Tests.Features.WorldSimulation;

public sealed class IndividualChatApproachTests
{
    [Fact]
    public async Task ActualCommandsRespectWhoInitiatedTheScene()
    {
        if (!OperatingSystem.IsWindows()) return;

        string workspace = TestOptions.FindWorkspace();
        string viewModels = Path.Combine(workspace, "Reign/src/Modules/Dialogue/UI/ViewModels");
        string screen = File.ReadAllText(Path.Combine(viewModels, "ReignIndividualChatScreenVM.cs"));
        string retry = File.ReadAllText(Path.Combine(viewModels, "ReignIndividualChatRetry.cs"));
        string socialEvents = File.ReadAllText(Path.Combine(workspace,
            "Reign/src/Modules/WorldSimulation/UI/ViewModels/ReignSocialEventScreenVM.cs"));
        string eventSessions = File.ReadAllText(Path.Combine(workspace,
            "Reign/src/Modules/WorldSimulation/Runtime/ReignSocialEventSession.cs"));
        string eventRecords = File.ReadAllText(Path.Combine(workspace,
            "Reign/src/Modules/WorldSimulation/Events/SocialEventRecord.cs"));
        string houseRules = File.ReadAllText(Path.Combine(workspace,
            "ReignServer/shared/Reign.Core.Contracts/Characters/TavernHouseRules.cs"));
        string groupTurn = Slice(socialEvents, "private async Task<ReignSocialEventTurnReply> RequestGroupTurnAsync(",
            "private void ToggleAttendee(");
        Assert.Contains("bool progressed = phaseAdvanced || !string.IsNullOrWhiteSpace(playerText);", groupTurn);
        Assert.Single(groupTurn.Split("_session.RegisterTavernInvitationProgress()", StringSplitOptions.None).Skip(1));
        Assert.Contains("return progressed ? ReserveTavernInvitation(owner, ownsInput: true) : null;", groupTurn);
        Assert.Contains("ReleaseTavernInvitation();", Slice(socialEvents, "public override void OnFinalize()", "public string ActionComposerId"));
        Assert.Contains("[SaveableField(33)]", eventRecords);
        Assert.Contains("[SaveableField(34)]", eventRecords);
        Assert.Contains("[SaveableField(35)]", eventRecords);
        const string sendSignature = "public async void ExecuteSend()";
        string methods = Slice(screen, sendSignature, "public Task<ReignDialogueReply> SendAutomationLineAsync(")
                .Replace(sendSignature, "public async Task ExecuteSend()", StringComparison.Ordinal)
            + Slice(screen, "private async Task<bool> InitializePresentationAsync()", "private async Task PrepareLifeOpeningAsync(")
            + Slice(retry, "public string SendButtonText", "private bool TryRecoverSavedInput()")
            + Slice(screen, "private const string PullOutPromptLabel", "public async void ExecutePullOut()");
        string evidence = Path.Combine(new DirectoryInfo(AppContext.BaseDirectory).Parent!.FullName,
            "individual-chat-opening-probe", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(evidence);
        File.WriteAllText(Path.Combine(evidence, "probe.cs"), Probe.Replace("/* PRODUCTION */", methods, StringComparison.Ordinal)
            .Replace("/* EVENT INITIALIZATION */", Slice(socialEvents, "private async Task InitializeSocialEventAsync()",
                "public MBBindingList<ReignSocialEventAttendeeVM> Attendees"), StringComparison.Ordinal)
            .Replace("/* EVENT INVITATION ADMISSION */", Slice(socialEvents, "private Hero ReserveTavernInvitation(",
                "private async Task<ReignSocialEventTurnReply> RequestGroupTurnAsync("), StringComparison.Ordinal)
            .Replace("/* EVENT WAIT */", Slice(socialEvents, "public async void ExecuteWaitApproach()", "public async void ExecuteNextPhase()")
                .Replace("public async void ExecuteWaitApproach()", "public async Task ExecuteWaitApproach()", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("/* EVENT PHASE */", Slice(socialEvents, "private async Task<bool> AdvanceSocialPhaseAsync(",
                "public async void ExecuteEndEvent()"), StringComparison.Ordinal)
            .Replace("/* EVENT INVITATION STATE */", Slice(eventSessions, "private bool SupportsTavernInvitations",
                "public List<Hero> GetApproachCandidates()"), StringComparison.Ordinal)
            .Replace("/* EVENT LOADED STATE */", Slice(eventRecords, "internal void NormalizeLoadedCollections()",
                "public SocialEventStatus Status"), StringComparison.Ordinal)
            .Replace("/* INVITATION CHANCE */", Slice(houseRules, "public static int SocialInvitationChance(",
                "public static bool IsActive("), StringComparison.Ordinal));
        string script = Path.Combine(evidence, "probe.ps1");
        File.WriteAllText(script, """
            $ErrorActionPreference = 'Stop'
            Add-Type -Path (Join-Path $PSScriptRoot 'probe.cs') -WarningAction SilentlyContinue
            [IndividualOpeningProbe]::Run()
            [EventOpeningProbe]::Run()
            [EventOpeningProbe]::RunWorkerPacing()
            """);
        var startInfo = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = evidence,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-File", script })
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the Individual Chat opening probe.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            await process.WaitForExitAsync();
            throw new TimeoutException("Individual Chat opening probe timed out: " + evidence);
        }
        Assert.True(process.ExitCode == 0, (await output) + (await error) + " Evidence: " + evidence);
        string receipt = await output;
        Assert.Contains("Individual Chat opening routes passed.", receipt);
        Assert.Contains("Social event opening routes passed.", receipt);
        Assert.Contains("Social event worker pacing passed.", receipt);
    }

    private static string Slice(string source, string first, string next)
    {
        int start = source.IndexOf(first, StringComparison.Ordinal);
        Assert.True(start >= 0, first);
        int end = source.IndexOf(next, start, StringComparison.Ordinal);
        Assert.True(end > start, next);
        return source[start..end];
    }

    private const string Probe = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Diagnostics;
        using System.Threading.Tasks;
        public sealed class Draft { }
        namespace Reign.Client.Actions { public static class ReignActionService { public static Draft Copy(Draft draft) => new Draft(); } }
        public static class ReignLog { public static void Warn(string text) { } public static void Info(string text) { } }
        public static class ReignMainThread {
            public static Task InvokeAsync(Action run) { run(); return Task.CompletedTask; }
            public static Task<T> InvokeAsync<T>(Func<T> run) => Task.FromResult(run());
        }
        public static class ReignNpcLivesClient { public static Options NpcLivesOptions = new Options(); }
        public sealed class Options { public bool Enabled = true; public bool Allows(string option) => option == "approach" && Enabled; }
        public sealed class StoryInvitation { public string Id = "story-one"; public int Revision = 7; }
        public sealed class NpcLives {
            public Hero EligibleHero;
            public bool TryGetStoryInvitation(Hero hero, out StoryInvitation invitation) {
                invitation = hero == EligibleHero ? new StoryInvitation() : null;
                return invitation != null;
            }
        }
        public static class ReignServices {
            public static NpcLives NpcLives;
            public static TownHouse TavernHouse = new TownHouse();
        }
        public sealed class Context : Dictionary<string, object> {
            private object _scalar;
            public static implicit operator Context(string value) => new Context { _scalar = value };
            public static implicit operator Context(bool value) => new Context { _scalar = value };
            public static implicit operator Context(int value) => new Context { _scalar = value };
            public new Context this[string key] {
                get => TryGetValue(key, out object value) ? value as Context : null;
                set => base[key] = value?._scalar ?? value;
            }
            public T Value<T>(string key) => TryGetValue(key, out object value) ? (T)value : default(T);
            public void Set(string key, object value) => base[key] = value;
        }
        public sealed class LoadFence { public bool Current = true; public bool IsCurrent() => Current; }
        public sealed class ReignRecoveredDraftReview {
            public bool Blocked;
            public string SelectedDraft;
            public bool CanSubmit(DateTime now) => !Blocked;
            public static bool HasPendingInSession(List<string> drafts, string session) => session != null && drafts.Contains(session);
        }
        public sealed class FailedTurn {
            public bool HasPending;
            public string Text = "saved failed message", CorrelationId = "original", SceneTurnId = "original-turn";
        }
        public sealed class SightingComposer {
            public string SubjectId;
            public bool Current = true;
            public bool TryCaptureSighting(string text, out string subjectId) {
                subjectId = Current ? SubjectId : null;
                return Current;
            }
        }
        public sealed class IndividualOpeningProbe {
            public bool _isFinalized, _calibrationMode, _isOfficialAmbassadorMode, _firstMoveChosen;
            public bool _presentationInitializing = true, _initializePresentation = true, _conversationFinishRequested;
            public bool OpeningSucceeds = true;
            public LoadFence _loadFence = new LoadFence();
            public bool IsOutfitVisible, IsOutfitInputVisible, IsBusy, IsPregnancyWarningVisible;
            public bool InputEnabled => !_presentationInitializing && !_isFinalized && !IsBusy && !IsOutfitVisible && !IsPregnancyWarningVisible;
            public string InputText = "", BusyText, SentText, SentId, SentSceneTurnId, SentRecover;
            public Draft ActionDraft, _failedActionDraft, SentAction;
            public string _failedRecoveredInput, _failedSightingSubjectId, SentSightingSubjectId;
            public string _failedPlayerPromptLabel = "", SentPromptLabel;
            public bool SentEndsOnClose;
            public readonly SightingComposer Composer = new SightingComposer();
            public ReignRecoveredDraftReview _recoveredDraftReview = new ReignRecoveredDraftReview();
            public Context _conversationContext = new Context();
            public Hero _hero = new Hero();
            public List<string> _recoverableInputs = new List<string>();
            public FailedTurn _failedTurn = new FailedTurn();
            public int Sessions, History, Openings, Sends, Outfit, Recoveries;
            public bool SentLivePreview;
            public void ExecuteSubmitOutfit() { Outfit++; }
            public void RefreshInputAvailability() { }
            public Task<string> EnsureConversationSessionAsync() { Sessions++; return Task.FromResult("session"); }
            public Task LoadHistoryAsync(bool opening) {
                Check(Sessions == 1, "history loaded before session confirmation");
                Check(opening, "initial history did not request the opening scroll position");
                History++; return Task.CompletedTask;
            }
            public Task RequestLifeOpeningAsync() {
                Openings++;
                if (OpeningSucceeds) _firstMoveChosen = true;
                return Task.CompletedTask;
            }
            public FailedTurn BeginFailedConversationRetry() {
                if (!_failedTurn.HasPending) return null;
                _failedTurn.HasPending = false;
                return _failedTurn;
            }
            public bool TryRecoverSavedInput() {
                if (_failedTurn.HasPending || _recoverableInputs.Count == 0 || !string.IsNullOrWhiteSpace(InputText)
                    || IsBusy || IsPregnancyWarningVisible) return false;
                Recoveries++; InputText = "saved draft"; return true;
            }
            public Task SendTextAsync(string text, bool clear, string playerPromptLabel = "", string correlationId = null,
                Draft actionDraft = null, string retrySceneTurnId = null, bool retrySavedTurn = false, string recoveredInput = null,
                bool endsOnCloseRequest = false, bool allowLivePreview = false, string pickedLocalSightingSubjectId = null) {
                SentPromptLabel = playerPromptLabel; SentEndsOnClose = endsOnCloseRequest;
                Sends++; SentText = text; SentId = correlationId; SentSceneTurnId = retrySceneTurnId;
                SentLivePreview = allowLivePreview;
                SentSightingSubjectId = pickedLocalSightingSubjectId;
                SentAction = actionDraft; SentRecover = recoveredInput; _firstMoveChosen = true;
                if (OpeningSucceeds && IsNpcInvitationOpening(text)) {
                    _conversationContext.Set("approachOpening", false);
                    _conversationContext.Set("rescueOpening", false);
                }
                if (clear) InputText = "";
                return Task.CompletedTask;
            }
            /* PRODUCTION */
            private static void Check(bool condition, string failure) { if (!condition) throw new InvalidOperationException(failure); }
            private void Send() => ExecuteSend().GetAwaiter().GetResult();
            private static IndividualOpeningProbe Open(string mode = null) {
                var screen = new IndividualOpeningProbe();
                if (mode != null) screen._conversationContext.Set("conversationMode", mode);
                Check(screen.InitializePresentationAsync().GetAwaiter().GetResult(), "presentation failed");
                Check(screen.History == 1 && screen.Sends == 0 && screen.Openings == 0, "ordinary open generated dialogue");
                return screen;
            }
            public static string Run() {
                foreach (string mode in new[] { null, "in_person", "npc_story" }) {
                    var screen = Open(mode);
                    Check(screen.SendButtonText == "Approach", "missing initial Approach");
                    screen.InputText = "  I will speak first.  ";
                    screen.ActionDraft = new Draft();
                    Check(screen.SendButtonText == "Send", "typing did not change the label");
                    screen.Send();
                    Check(screen.Sends == 1 && screen.Openings == 0 && screen.SentText == "  I will speak first.  "
                        && screen.SentAction != null && screen.SentAction != screen.ActionDraft, "typed Send changed the turn");
                    screen.Send();
                    Check(screen.SendButtonText == "Send" && screen.Sends == 1 && screen.Openings == 0, "empty follow-up did not stay idle");
                }
                foreach (string blank in new[] { "", "  ", "\u2003" }) {
                    var screen = Open();
                    screen.InputText = blank; screen.Send(); screen.Send();
                    Check(screen.Openings == 1 && screen.Sends == 0 && screen.SendButtonText == "Send", "empty Approach sent text or ran twice");
                }
                var ordinary = Open();
                ordinary.InputText = "Pull Out";
                ordinary.Send();
                Check(ordinary.Sends == 1 && ordinary.SentText == "Pull Out" && ordinary.SentPromptLabel == ""
                    && !ordinary.SentEndsOnClose && ordinary.SentLivePreview && ordinary.SentSightingSubjectId == null,
                    "ordinary typed Send changed text or acquired a command label");
                var sighting = Open();
                sighting.InputText = "Have you seen Lena lately?";
                sighting.Composer.SubjectId = "selected_lord";
                sighting.Send();
                Check(sighting.Sends == 1 && !sighting.SentLivePreview && sighting.SentSightingSubjectId == "selected_lord"
                    && sighting.SentAction == null, "picked inquiry lost its separate buffered identity");
                var staleSighting = Open();
                staleSighting.InputText = "Have you seen Lena lately?";
                staleSighting.Composer.Current = false;
                staleSighting.Send();
                Check(staleSighting.Sends == 0 && staleSighting.InputText == "Have you seen Lena lately?", "stale picker dispatched or discarded input");
                var retry = Open();
                retry._failedTurn.HasPending = true; retry._recoverableInputs.Add("old draft");
                retry._failedSightingSubjectId = "saved_lord"; retry.Send();
                Check(retry.SendButtonText == "Recover" && retry.SentPromptLabel == "" && !retry.SentEndsOnClose
                    && retry.SentId == "original" && retry.SentSceneTurnId == "original-turn"
                    && retry.SentText == "saved failed message" && retry.Openings == 0 && retry.Recoveries == 0
                    && !retry.SentLivePreview && retry.SentSightingSubjectId == "saved_lord",
                    "Retry lost its priority, contribution, picked identity or buffered delivery");
                var pullOut = Open();
                pullOut._failedTurn.HasPending = true;
                pullOut._failedTurn.Text = PullOutActionText;
                pullOut._failedPlayerPromptLabel = PullOutPromptLabel;
                pullOut.Send();
                pullOut.Send();
                Check(pullOut.Sends == 1 && pullOut.SentText == PullOutActionText && pullOut.SentPromptLabel == "pull_out"
                    && pullOut.SentEndsOnClose && !pullOut.SentLivePreview
                    && pullOut.SentId == "original" && pullOut.SentSceneTurnId == "original-turn",
                    "Pull Out retry changed the action, lost required controls or sent twice");
                var recover = Open();
                recover._recoverableInputs.Add("old draft");
                Check(recover.SendButtonText == "Recover", "Recover was hidden");
                recover.Send();
                Check(recover.Recoveries == 1 && recover.Sends == 0 && recover.Openings == 0 && recover.SendButtonText == "Send", "Recover dispatched dialogue");
                var invitation = new IndividualOpeningProbe { OpeningSucceeds = false };
                invitation._conversationContext.Set("approachOpening", true);
                invitation._conversationContext.Set("approachRequestId", "accepted-jealousy-request");
                Check(invitation.InitializePresentationAsync().GetAwaiter().GetResult() && invitation.History == 1
                    && invitation.Sends == 1 && invitation.SentText == "" && invitation.Openings == 0
                    && !invitation.SentLivePreview, "accepted jealousy invitation lost its buffered opening");
                invitation.InputText = "a later player message";
                invitation._failedTurn.HasPending = true;
                Check(invitation.SendButtonText == "Retry", "player text preempted the NPC's retry");
                invitation.OpeningSucceeds = true;
                invitation.Send();
                Check(invitation.Sends == 2 && invitation.SentText == "" && invitation.SentId == "original"
                    && invitation.SentSceneTurnId == "original-turn" && invitation.InputText == "a later player message" && !invitation.SentLivePreview,
                    "jealousy retry changed the original turn or swallowed the draft");
                invitation._failedTurn.HasPending = false;
                invitation.Send();
                Check(invitation.Sends == 3 && invitation.SentText == "a later player message",
                    "accepted opening prevented ordinary follow-up");

                var rescue = new IndividualOpeningProbe();
                var evidence = new Context(); evidence.Set("eventId", "accepted-rescue");
                rescue._conversationContext.Set("rescueOpening", true);
                rescue._conversationContext["rescueContext"] = evidence;
                Check(rescue.InitializePresentationAsync().GetAwaiter().GetResult() && rescue.Sends == 1
                    && rescue.SentText == "" && rescue.Openings == 0 && !rescue.SentLivePreview, "rescue invitation lost its buffered opening");

                foreach (string request in new[] { "npc-story-invitation", "npc-leave-request" }) {
                    ReignNpcLivesClient.NpcLivesOptions.Enabled = false;
                    var life = new IndividualOpeningProbe { OpeningSucceeds = false };
                    life._conversationContext.Set("npcLifeInvitationEntry", true);
                    life._conversationContext.Set("npcLifeRequestId", request);
                    Check(life.InitializePresentationAsync().GetAwaiter().GetResult() && life.Openings == 1
                        && life.Sends == 0 && life.SendButtonText == "Retry", "accepted personal invitation depends on optional Approach");
                    life.InputText = "my reply after listening";
                    life.OpeningSucceeds = true;
                    life.Send();
                    Check(life.Openings == 2 && life.Sends == 0 && life.InputText == "my reply after listening",
                        "a pending personal invitation consumed the draft");
                    life.Send();
                    Check(life.Sends == 1 && life.Openings == 2 && life.SentText == "my reply after listening",
                        "personal invitation ran again on the first follow-up");
                    ReignNpcLivesClient.NpcLivesOptions.Enabled = true;
                }

                var ordinaryOffer = new IndividualOpeningProbe();
                ordinaryOffer._conversationContext.Set("npcLifeRequestId", "context-only");
                Check(ordinaryOffer.InitializePresentationAsync().GetAwaiter().GetResult() && ordinaryOffer.Openings == 0,
                    "context-only life offer changed an ordinary chat's first move");
                var missingAuthority = new IndividualOpeningProbe();
                missingAuthority._conversationContext.Set("approachOpening", true);
                Check(missingAuthority.InitializePresentationAsync().GetAwaiter().GetResult()
                    && missingAuthority.Sends == 0 && missingAuthority.Openings == 0, "an opening flag alone generated dialogue");
                var stale = new IndividualOpeningProbe();
                stale._conversationContext.Set("npcLifeInvitationEntry", true);
                stale._conversationContext.Set("npcLifeRequestId", "previous-campaign");
                stale._loadFence.Current = false;
                Check(stale.InitializePresentationAsync().GetAwaiter().GetResult() && stale.Openings == 0,
                    "a stale campaign dispatched its opening");
                var busy = Open();
                busy.IsBusy = true; busy.Send();
                Check(busy.Sends == 0 && busy.Openings == 0 && busy.SendButtonText == "Send", "busy composer dispatched");
                var continued = Open();
                continued._conversationContext.Set("continuationReason", "resume");
                continued.Send();
                Check(continued.Sends == 0 && continued.Openings == 0, "a continuation requested a new opening");
                ReignNpcLivesClient.NpcLivesOptions.Enabled = false;
                var disabled = Open(); disabled.Send();
                Check(disabled.Sends == 0 && disabled.Openings == 0 && disabled.SendButtonText == "Send", "disabled Approach dispatched");
                var story = Open();
                var other = Open();
                ReignServices.NpcLives = new NpcLives { EligibleHero = story._hero };
                Check(story.SendButtonText == "Approach" && other.SendButtonText == "Send",
                    "An outstanding invitation must be available only from the matching companion");
                story.Send();
                Check(story.Openings == 1 && story.Sends == 0
                    && story._conversationContext.Value<string>("npcStoryId") == "story-one"
                    && story._conversationContext.Value<string>("npcLifeRequestId") == "story-one"
                    && story._conversationContext.Value<int>("npcLivesRevision") == 7
                    && story._conversationContext.Value<bool>("npcLifeInvitationEntry"),
                    "Revisiting must carry the exact current invitation identity");
                return "Individual Chat opening routes passed.";
            }
        }
        public sealed class Hero {
            public static Hero MainHero = new Hero();
            public string StringId, Name;
            public bool IsChild;
            public int Age = 28;
            public bool IsLocalWorker;
        }
        public sealed class Clan { public static Clan PlayerClan = new Clan(); public float Renown; }
        public static class MBRandom {
            public static int Value, Rolls;
            public static int RandomInt(int max) { if (max != 100) return 0; Rolls++; return Value; }
        }
        public sealed class Town { public bool IsTown = true; }
        public sealed class TownHouse {
            public bool CanInviteAtSocialEvent(Hero worker, Town town) => town.IsTown && worker.IsLocalWorker && worker.Age >= 18;
        }
        public static class TavernHouseRules {
            public const int MinimumInvitationAge = 18;
            /* INVITATION CHANCE */
        }
        public static class ReignHeroKnowledge { public static int Met; public static void MarkMet(Hero worker) => Met++; }
        public static class ReignStructuredActionClient { public static bool HasNativeStatus(object response) => false; }
        public static class ScreenManager { public static object TopScreen; }
        public static class ReignActionBuilder { public static void RequestOpenForHost(object screen, object view) { } }
        public sealed class JObject : Dictionary<string, object> {
            public T Value<T>(string key) => TryGetValue(key, out var value) ? (T)value : default;
        }
        public sealed class JArray : List<object> { public IEnumerable<T> Values<T>() => this.Cast<T>(); }
        public enum SocialEventStatus { Attended, Resolved }
        public sealed class EventRecord {
            public string GeneratedInitiatorHeroStringId;
            public bool IsGeneratedWildernessEvent, IsWedding, TavernInvitationAdmitted;
            public SocialEventStatus Status;
            public int TavernInvitationProgress, TavernInvitationRolledProgress;
            public List<string> TavernInvitationDeliveredHeroStringIds, AttendeeHeroStringIds, MovedHeroStringIds, TournamentParticipantHeroStringIds;
            public List<Hero> Present = new List<Hero>();
            public Town GetSettlement() => new Town();
            public List<Hero> GetPresentAttendees() => Present;
            /* EVENT LOADED STATE */
        }
        public sealed class ReignEventReply {
            public bool Ok;
            public string Text, Error, Participation, TimingSummary;
            public int ClientTotalMs;
            public object RawResponse;
        }
        public sealed class EventPhase { public string Title = "Supper"; }
        public sealed class EventSession {
            public EventSession(EventRecord record = null) {
                Record = record ?? new EventRecord();
                Record.NormalizeLoadedCollections();
            }
            public EventRecord Record;
            public Task<ReignEventReply> InitiatorOpening;
            public List<Hero> Heroes = new List<Hero>();
            public TaskCompletionSource<bool> StartResult = new TaskCompletionSource<bool>();
            public TaskCompletionSource<ReignEventReply> Response = new TaskCompletionSource<ReignEventReply>();
            public object PersonalStory;
            public int Requests, Transcripts, Invitations, OrdinaryRolls, Phase = 0;
            public EventPhase CurrentPhase = new EventPhase();
            private readonly List<string> _activeHeroStringIds = new List<string>();
            private readonly List<string> _approachedHeroStringIds = new List<string>();
            private readonly List<string> _wanderedHeroStringIds = new List<string>();
            public IReadOnlyList<string> ActiveHeroStringIds => _activeHeroStringIds;
            public int RemainingActiveSlots => 5 - _activeHeroStringIds.Count;
            public bool AdvancePhase() {
                if (Phase >= 4) return false;
                Phase++;
                _approachedHeroStringIds.Clear();
                _wanderedHeroStringIds.Clear();
                return true;
            }
            public bool ActivateHero(Hero hero) {
                if (RemainingActiveSlots == 0 || _activeHeroStringIds.Contains(hero.StringId)) return false;
                _activeHeroStringIds.Add(hero.StringId);
                return true;
            }
            public void DeactivateHero(Hero hero) => _activeHeroStringIds.Remove(hero.StringId);
            public List<Hero> GetApproachCandidates() => Heroes;
            public List<Hero> ActivateApproachHeroes(IEnumerable<Hero> candidates) => candidates.Where(ActivateHero).ToList();
            public IEnumerable<Hero> ActiveHeroes() => Heroes;
            public void RecordTranscriptLine(string speaker, string text) { Transcripts++; }
            /* EVENT INVITATION STATE */
        }
        public static class ReignServerClient {
            public static Task<bool> StartSocialEventAsync(EventSession session) => session.StartResult.Task;
            public static Task<bool> FinishSocialEventPhaseAsync(EventSession session) => Task.FromResult(true);
            public static Task<JObject> RollSocialEventApproachesAsync(EventSession session, List<Hero> candidates) {
                session.OrdinaryRolls++;
                return Task.FromResult(new JObject { ["ok"] = true, ["approachHeroStringIds"] = new JArray() });
            }
            public static Task<ReignEventReply> RequestSocialEventResponseAsync(EventSession session, Hero speaker,
                string text, bool approach, Func<bool> current, bool tavernInvitation = false) {
                if (!current() || !approach || text != "")
                    throw new InvalidOperationException("invalid automatic event request");
                if (tavernInvitation) {
                    if (!session.ActiveHeroStringIds.Contains(speaker.StringId))
                        throw new InvalidOperationException("worker invitation did not reserve the actor");
                    session.Invitations++;
                }
                else {
                    if (speaker.StringId != session.Record.GeneratedInitiatorHeroStringId)
                        throw new InvalidOperationException("unexpected automatic event speaker");
                    session.Requests++;
                }
                return session.Response.Task;
            }
        }
        public sealed class ReignSettings {
            public static ReignSettings Instance { get; } = new ReignSettings();
            public bool UseLocalServer = true;
        }
        public sealed class EventOpeningProbe {
            private sealed class SocialTurnOwner {
                internal LoadFence Fence = new LoadFence();
                internal Hero Player = Hero.MainHero;
            }
            private readonly EventSession _session;
            private EventOpeningProbe(EventSession session) { _session = session; }
            private bool IsBusy, _personalSceneClosed, _calibrationMode;
            private string BusyText, PresentedLine, InputText = "";
            private Draft ActionDraft;
            private void AddChatLine(string speaker, string text, string kind) { PresentedLine = text; }
            private void AddNativeStatusLines(object response) { }
            private void RefreshAttendees() { }
            private void RefreshFromSession() { }
            private void ExecuteEndEvent() { }
            private Task<object> RequestGroupTurnAsync(List<Hero> speakers, string text, SocialTurnOwner owner) => Task.FromResult<object>(null);
            private SocialTurnOwner CaptureSocialOwner() => new SocialTurnOwner();
            private bool IsSocialTurnCurrent(SocialTurnOwner owner) => !_personalSceneClosed;
            private void AddSystemLine(string text) { }
            /* EVENT INITIALIZATION */
            /* EVENT INVITATION ADMISSION */
            /* EVENT WAIT */
            /* EVENT PHASE */
            public static string Run() {
                var scene = new EventSession();
                scene.Record.IsGeneratedWildernessEvent = true;
                scene.Record.GeneratedInitiatorHeroStringId = "initiator";
                scene.Heroes.Add(new Hero { StringId = "bystander" });
                scene.Heroes.Add(new Hero { StringId = "initiator", Name = "Initiator" });
                var view = new EventOpeningProbe(scene);
                Task startup = view.InitializeSocialEventAsync();
                if (!view.IsBusy || scene.Requests != 0) throw new InvalidOperationException("event did not wait for its start receipt");
                scene.StartResult.SetResult(true);
                if (scene.Requests != 1) throw new InvalidOperationException("the initiating NPC did not open automatically");

                view._personalSceneClosed = true;
                var reopened = new EventOpeningProbe(scene);
                Task replacement = reopened.InitializeSocialEventAsync();
                if (scene.Requests != 1 || !reopened.IsBusy)
                    throw new InvalidOperationException("reopening did not join the original opening");
                scene.Response.SetResult(new ReignEventReply { Ok = true, Text = "the opening" });
                Task.WhenAll(startup, replacement).GetAwaiter().GetResult();
                if (scene.Requests != 1 || scene.Transcripts != 1 || view.PresentedLine != null || reopened.PresentedLine != "the opening")
                    throw new InvalidOperationException("reopening regenerated, exposed to the stale view, or dropped the accepted opening");

                foreach (bool generated in new[] { false, true }) {
                    var manual = new EventSession();
                    manual.Record.IsGeneratedWildernessEvent = generated;
                    manual.Record.GeneratedInitiatorHeroStringId = generated ? "absent" : "initiator";
                    manual.Heroes.Add(scene.Heroes[1]);
                    manual.StartResult.SetResult(true);
                    var idle = new EventOpeningProbe(manual);
                    idle.InitializeSocialEventAsync().GetAwaiter().GetResult();
                    if (manual.Requests != 0 || idle.IsBusy) throw new InvalidOperationException("an event without its initiator opened");
                }
                var closedScene = new EventSession();
                closedScene.Record.IsGeneratedWildernessEvent = true;
                closedScene.Record.GeneratedInitiatorHeroStringId = "initiator";
                closedScene.Heroes.Add(scene.Heroes[1]);
                var closed = new EventOpeningProbe(closedScene);
                Task pending = closed.InitializeSocialEventAsync();
                closed._personalSceneClosed = true;
                closedScene.StartResult.SetResult(true);
                pending.GetAwaiter().GetResult();
                if (closedScene.Requests != 0 || closedScene.InitiatorOpening != null)
                    throw new InvalidOperationException("a closed view dispatched or consumed the opening");
                return "Social event opening routes passed.";
            }

            public static string RunWorkerPacing() {
                var first = new Hero { StringId = "worker-a", IsLocalWorker = true };
                var second = new Hero { StringId = "worker-b", IsLocalWorker = true };
                var ordinary = new Hero { StringId = "noble" };
                var minor = new Hero { StringId = "excluded", IsLocalWorker = true, Age = 17 };
                var eventSession = new EventSession();
                eventSession.Record.Present.AddRange(new[] { ordinary, minor, first, second });
                eventSession.Heroes.Add(ordinary);
                var view = new EventOpeningProbe(eventSession);
                void Check(bool condition, string message) {
                    if (!condition) throw new InvalidOperationException(message);
                }
                void Wait() => view.ExecuteWaitApproach().GetAwaiter().GetResult();
                MBRandom.Rolls = 0;
                MBRandom.Value = 0;

                Task startup = view.InitializeSocialEventAsync();
                eventSession.StartResult.SetResult(true);
                startup.GetAwaiter().GetResult();
                Wait();
                Check(MBRandom.Rolls == 0 && eventSession.Invitations == 0 && eventSession.OrdinaryRolls == 1,
                    "Opening and an immediate blank wait must leave worker offers untouched and allow ordinary approaches.");

                var fillers = Enumerable.Range(0, 5).Select(i => new Hero { StringId = "seat-" + i }).ToList();
                fillers.ForEach(hero => eventSession.ActivateHero(hero));
                Check(view.AdvanceSocialPhaseAsync(false).GetAwaiter().GetResult(), "Expected a playable phase transition.");
                Check(eventSession.Record.TavernInvitationProgress == 1 && MBRandom.Rolls == 0,
                    "A full conversation must leave its completed phase opportunity unrolled.");
                eventSession.DeactivateHero(fillers[0]);
                eventSession.Response.SetResult(new ReignEventReply { Ok = true, Participation = "quiet", Text = "not heard" });
                Wait();
                Check(eventSession.Invitations == 1 && MBRandom.Rolls == 1
                    && eventSession.RemainingActiveSlots == 1 && eventSession.Transcripts == 0 && ReignHeroKnowledge.Met == 0
                    && eventSession.Record.TavernInvitationDeliveredHeroStringIds.Count == 0,
                    "A quiet invitation must consume the pending roll, restore the seat, and leave the worker eligible.");
                Wait();
                Check(eventSession.Invitations == 1 && MBRandom.Rolls == 1 && eventSession.OrdinaryRolls == 2,
                    "Repeated waits must preserve ordinary approaches without rerolling the worker opportunity.");

                eventSession.Response = new TaskCompletionSource<ReignEventReply>();
                eventSession.Response.SetResult(new ReignEventReply { Ok = true, Text = "Come by later." });
                Check(view.AdvanceSocialPhaseAsync(false).GetAwaiter().GetResult()
                    && eventSession.Record.TavernInvitationDeliveredHeroStringIds.SequenceEqual(new[] { first.StringId }),
                    "The first worker must be able to speak on a new opening after a quiet request.");
                Check(eventSession.RemainingActiveSlots == 0 && eventSession.Transcripts == 1 && ReignHeroKnowledge.Met == 1,
                    "A heard invitation should be logged once and keep the speaker in the conversation.");

                // Rebuild a session from serialized invitation state, with clean active seats.
                var loaded = new EventSession(new EventRecord {
                    TavernInvitationProgress = eventSession.Record.TavernInvitationProgress,
                    TavernInvitationRolledProgress = eventSession.Record.TavernInvitationRolledProgress,
                    TavernInvitationDeliveredHeroStringIds =
                        new List<string>(eventSession.Record.TavernInvitationDeliveredHeroStringIds)
                });
                loaded.Record.Present.AddRange(eventSession.Record.Present);
                loaded.StartResult.SetResult(true);
                loaded.Response.SetResult(new ReignEventReply { Ok = true, Text = "Visit after supper." });
                var reopened = new EventOpeningProbe(loaded);
                reopened.InitializeSocialEventAsync().GetAwaiter().GetResult();
                reopened.ExecuteWaitApproach().GetAwaiter().GetResult();
                Check(loaded.Invitations == 0 && MBRandom.Rolls == 2, "Reloading a consumed opportunity must never replay it.");
                Check(reopened.AdvanceSocialPhaseAsync(false).GetAwaiter().GetResult()
                    && loaded.Record.TavernInvitationDeliveredHeroStringIds.SequenceEqual(new[] { first.StringId, second.StringId }),
                    "The next phase after reload should deliver from a different worker.");
                loaded.DeactivateHero(second);
                Check(reopened.AdvanceSocialPhaseAsync(false).GetAwaiter().GetResult()
                    && loaded.Invitations == 1 && MBRandom.Rolls == 3,
                    "A pair of already heard workers and ineligible attendees must result in no roll.");

                foreach (var exclusion in new[] { "wedding", "wilderness", "personal story", "legacy admission", "resolved" }) {
                    var excluded = new EventSession();
                    excluded.Record.IsWedding = exclusion == "wedding";
                    excluded.Record.IsGeneratedWildernessEvent = exclusion == "wilderness";
                    excluded.PersonalStory = exclusion == "personal story" ? new object() : null;
                    excluded.Record.TavernInvitationAdmitted = exclusion == "legacy admission";
                    if (exclusion == "resolved") excluded.Record.Status = SocialEventStatus.Resolved;
                    excluded.Record.Present.Add(first);
                    excluded.RegisterTavernInvitationProgress();
                    Check(excluded.ReserveTavernInvitation() == null && MBRandom.Rolls == 3,
                        "An excluded event attempted a worker roll: " + exclusion);
                }

                foreach (var mode in new[] { "closed", "typing", "action draft", "busy", "calibration", "server disabled" }) {
                    var blocked = new EventOpeningProbe(new EventSession()) {
                        _personalSceneClosed = mode == "closed", InputText = mode == "typing" ? "my draft" : "",
                        ActionDraft = mode == "action draft" ? new Draft() : null, IsBusy = mode == "busy",
                        _calibrationMode = mode == "calibration"
                    };
                    blocked._session.Record.Present.Add(first);
                    blocked._session.RegisterTavernInvitationProgress();
                    ReignSettings.Instance.UseLocalServer = mode != "server disabled";
                    Check(blocked.ReserveTavernInvitation(blocked.CaptureSocialOwner(), false) == null && MBRandom.Rolls == 3,
                        "An unavailable event view attempted an invitation: " + mode);
                }
                ReignSettings.Instance.UseLocalServer = true;

                var stale = new EventOpeningProbe(new EventSession());
                stale._session.Record.Present.Add(first);
                stale._session.RegisterTavernInvitationProgress();
                Task pending = stale.ExecuteWaitApproach();
                Check(stale.IsBusy && stale._session.Invitations == 1, "The outstanding request did not reserve a worker.");
                stale._personalSceneClosed = true;
                stale.ReleaseTavernInvitation();
                stale._session.Response.SetResult(new ReignEventReply { Ok = true, Text = "Stale invitation." });
                pending.GetAwaiter().GetResult();
                Check(stale.PresentedLine == null && stale._session.Transcripts == 0
                    && stale._session.RemainingActiveSlots == 5 && stale._session.Record.TavernInvitationDeliveredHeroStringIds.Count == 0,
                    "A stale reply must not display or retain its reservation.");

                var failed = new EventOpeningProbe(new EventSession());
                failed._session.Record.Present.Add(first);
                failed._session.Record.TavernInvitationProgress = 1;
                failed._session.Response.SetResult(new ReignEventReply { Ok = false, Error = "Provider unavailable." });
                failed.ExecuteWaitApproach().GetAwaiter().GetResult();
                failed.ExecuteWaitApproach().GetAwaiter().GetResult();
                Check(!failed.IsBusy && failed._session.Invitations == 1 && failed._session.RemainingActiveSlots == 5
                    && failed._session.Record.TavernInvitationDeliveredHeroStringIds.Count == 0,
                    "A provider failure must restore the seat without retrying or recording a delivered invitation.");

                var odds = new EventSession();
                odds.Record.Present.Add(first);
                MBRandom.Value = 25;
                odds.RegisterTavernInvitationProgress();
                Check(odds.ReserveTavernInvitation() == null && odds.Record.TavernInvitationRolledProgress == 1,
                    "The first unsuccessful roll must still consume that opportunity.");
                Clan.PlayerClan.Renown = 100;
                Check(odds.ReserveTavernInvitation() == null, "A renown change must not reroll an already used opportunity.");
                odds.RegisterTavernInvitationProgress();
                Check(odds.ReserveTavernInvitation() == first, "The next roll should use the higher renown chance.");

                return "Social event worker pacing passed.";
            }
        }
        """;
}
