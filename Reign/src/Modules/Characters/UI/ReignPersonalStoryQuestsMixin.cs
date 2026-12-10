using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;
using Bannerlord.UIExtenderEx.ViewModels;
using Newtonsoft.Json.Linq;
using Reign.Client.Actions;
using Reign.Client.Characters.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Shared.Characters;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.ViewModelCollection.Quests;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.Characters.UI
{
    [ViewModelMixin("RefreshValues")]
    internal sealed class ReignPersonalStoryQuestsMixin : BaseViewModelMixin<QuestsVM>
    {
        private static WeakReference<ReignPersonalStoryQuestsMixin> _open;
        private static WeakReference<ReignNpcLivesBehavior> _selectionOwner;
        private static string _preferredStoryId;
        private readonly List<QuestItemVM> _rows = new List<QuestItemVM>();
        private ReignNpcLivesBehavior _owner;
        private string[] _signature = Array.Empty<string>();
        private bool _rebuilding;

        private sealed class StoryLog : JournalLogEntry
        {
            internal readonly NpcStoryInstance Story;
            internal readonly string Next;

            internal StoryLog(NpcStoryInstance story, Hero hero, string name, string opening, string next)
                : base(LiteralText(name + " — " + story.Definition.Title), hero, null, false)
            {
                Story = story;
                Next = next;
                var entries = new MBList<JournalLog> {
                    new JournalLog(Day(story.StartedDay), LiteralText(opening))
                };
                var recorded = new HashSet<string>(StringComparer.Ordinal);
                foreach (var recap in story.ChapterRecaps ?? new List<NpcStoryChapterRecap>())
                {
                    if (recap == null || string.IsNullOrWhiteSpace(recap.Text)) continue;
                    entries.Add(new JournalLog(Day(recap.WorldDay), LiteralText(recap.Text)));
                    recorded.Add(recap.PhaseId);
                }
                foreach (string id in story.CompletedPhaseIds.Where(id => !recorded.Contains(id)))
                {
                    string title = story.Definition.Phases.FirstOrDefault(phase => phase.Id == id)?.Title;
                    if (!string.IsNullOrWhiteSpace(title))
                        entries.Add(new JournalLog(Day(story.CompletedDay ?? story.StartedDay), LiteralText("Completed chapter — " + title + ".")));
                }
                entries.Add(new JournalLog(CampaignTime.Now, LiteralText(next)));
                Update(entries);
            }

            private static CampaignTime Day(double day) =>
                double.IsNaN(day) || double.IsInfinity(day) || day <= 0 || day > CampaignTime.Now.ToDays
                    ? CampaignTime.Now : CampaignTime.Days((float)day);

            private static TextObject LiteralText(string value) =>
                new TextObject("{=!}{STORY_TEXT}").SetTextVariable("STORY_TEXT", value.Replace('<', '‹').Replace('>', '›'));
        }

        public ReignPersonalStoryQuestsMixin(QuestsVM vm) : base(vm)
        {
            _open = new WeakReference<ReignPersonalStoryQuestsMixin>(this);
            vm.PropertyChangedWithValue += (_, args) =>
            {
                if (args.PropertyName == nameof(QuestsVM.SelectedQuest)) RefreshControls();
            };
        }

        private StoryLog SelectedStory => ViewModel?.SelectedQuest?.QuestLogEntry as StoryLog;

        [DataSourceProperty]
        public bool ReignCanContinueStory => SelectedStory is StoryLog row &&
            _owner?.CanContinueQuestStory(row.Story.Id, row.Story.Revision) == true;

        [DataSourceProperty]
        public bool ReignCanTrackStory => SelectedStory is StoryLog row && _owner?.IsQuestStoryTrackable(row.Story) == true;

        [DataSourceProperty]
        public bool ReignHasStoryActions => ReignCanContinueStory || ReignCanTrackStory;

        [DataSourceProperty]
        public string ReignTrackStoryText => SelectedStory is StoryLog row && _owner?.IsQuestStoryTracked(row.Story.Id) == true
            ? "Untrack destination" : "Track destination";

        [DataSourceMethod]
        public void ExecuteReignContinueStory()
        {
            if (!ReignCanContinueStory || !(SelectedStory is StoryLog row)) return;
            ReignNpcLivesBehavior owner = _owner;
            var campaign = NativeCampaign.Current;
            int epoch = owner._epoch;
            var admission = ReignMainThread.TryInvokeScoped(ReignMainThread.CurrentGameScope,
                () => owner.Current(campaign, epoch), () => owner.ContinueQuestStory(row.Story.Id, row.Story.Revision), out _);
            if (admission == ReignMainThread.ScopedAdmission.Accepted) ViewModel?.ExecuteClose();
            else InformationManager.DisplayMessage(new InformationMessage("The chapter cannot open yet. Try again in a moment."));
        }

        [DataSourceMethod]
        public void ExecuteReignToggleStoryTracker()
        {
            if (!(SelectedStory is StoryLog row) || !ReignCanTrackStory) return;
            _owner.ToggleQuestStoryMarker(row.Story.Id, row.Story.Revision);
            RefreshControls();
        }

        internal static void Preselect(ReignNpcLivesBehavior owner, string storyId)
        {
            _selectionOwner = new WeakReference<ReignNpcLivesBehavior>(owner);
            _preferredStoryId = storyId;
        }

        internal static void StoryStateChanged(ReignNpcLivesBehavior owner)
        {
            if (!(Game.Current?.GameStateManager?.ActiveState is QuestsState) || _open?.TryGetTarget(out var view) != true) return;
            if (ReignServices.NpcLives == owner) view.RebuildStoryRows();
        }

        public override void OnRefresh() => RebuildStoryRows();

        private void RebuildStoryRows()
        {
            var vm = ViewModel;
            var owner = ReignServices.NpcLives;
            if (_rebuilding || vm?.ActiveQuestsList == null || vm.OldQuestsList == null) return;
            var stories = owner?.QuestJournalStories().Select(story => {
                Hero hero = ReignActionService.HeroById(story.HeroId);
                string name = hero?.Name?.ToString() ?? "Companion";
                return (Story: story, Hero: hero, Name: name, Next: owner.NextStoryJournalStep(story, name));
            }).ToArray();
            string[] signature = stories?.Select(item => string.Join("\n", item.Story.Id, item.Story.Revision, item.Story.Status,
                item.Name, item.Next, item.Story.EntryRecap, item.Story.ChapterRecaps?.LastOrDefault()?.Text)).ToArray()
                ?? Array.Empty<string>();
            _rebuilding = true;
            try
            {
                string selectedId = SelectedStory?.Story.Id;
                if (_owner != owner || !_signature.SequenceEqual(signature))
                {
                    foreach (var row in _rows) { vm.ActiveQuestsList.Remove(row); vm.OldQuestsList.Remove(row); }
                    _rows.Clear();
                    _owner = owner;
                    _signature = signature;
                    if (stories != null)
                        foreach (var item in stories)
                        {
                            var story = item.Story;
                            bool ended = ReignNpcLivesBehavior.IsFinishedStory(story);
                            var completion = story.Status == "completed" ? QuestsVM.QuestCompletionType.Successful
                                : ended ? QuestsVM.QuestCompletionType.UnSuccessful : QuestsVM.QuestCompletionType.Active;
                            var log = new StoryLog(story, item.Hero, item.Name,
                                ReignNpcLivesBehavior.StoryEntryRecap(story, item.Name), item.Next);
                            var row = new QuestItemVM(log, SelectStory, completion) {
                                IsRemainingDaysHidden = true, IsQuestGiverHeroHidden = item.Hero == null
                            };
                            _rows.Add(row);
                            (ended ? vm.OldQuestsList : vm.ActiveQuestsList).Add(row);
                        }
                    vm.IsThereAnyQuest = vm.ActiveQuestsList.Count + vm.OldQuestsList.Count > 0;
                    vm.RefreshValues();
                }
                if (_selectionOwner?.TryGetTarget(out var selectionOwner) == true && selectionOwner == owner)
                    selectedId = _preferredStoryId ?? selectedId;
                if (selectedId != null)
                {
                    var chosen = _rows.FirstOrDefault(r => (r.QuestLogEntry as StoryLog)?.Story.Id == selectedId);
                    if (chosen != null)
                    {
                        _preferredStoryId = null; _selectionOwner = null;
                        if (chosen != vm.SelectedQuest) SelectStory(chosen);
                    }
                    else if (SelectedStory != null)
                    {
                        var replacement = vm.ActiveQuestsList.FirstOrDefault() ?? vm.OldQuestsList.FirstOrDefault();
                        if (replacement != null) replacement.ExecuteSelection();
                        else ClearStorySelection();
                    }
                }
                else if (vm.SelectedQuest == null && _rows.Count > 0) SelectStory(_rows[0]);
                RefreshControls();
            }
            finally { _rebuilding = false; }
        }

        private void SelectStory(QuestItemVM row)
        {
            var vm = ViewModel;
            if (vm == null) return;
            if (vm.SelectedQuest != null) vm.SelectedQuest.IsSelected = false;
            vm.CurrentQuestStages.Clear();
            vm.SelectedQuest = row;
            vm.CurrentQuestTitle = row.Name;
            vm.CurrentQuestGiverHero = row.QuestGiverHero;
            vm.IsCurrentQuestGiverHeroHidden = row.IsQuestGiverHeroHidden;
            row.IsSelected = true;
            foreach (var stage in row.Stages) vm.CurrentQuestStages.Add(stage);
            RefreshControls();
        }

        private void ClearStorySelection()
        {
            var vm = ViewModel;
            if (vm == null) return;
            if (vm.SelectedQuest != null) vm.SelectedQuest.IsSelected = false;
            vm.CurrentQuestStages.Clear();
            vm.SelectedQuest = null;
            vm.CurrentQuestTitle = string.Empty;
            vm.CurrentQuestGiverHero = null;
            vm.IsCurrentQuestGiverHeroHidden = true;
        }

        private void RefreshControls()
        {
            ViewModel?.OnPropertyChanged(nameof(ReignHasStoryActions));
            ViewModel?.OnPropertyChanged(nameof(ReignCanContinueStory));
            ViewModel?.OnPropertyChanged(nameof(ReignCanTrackStory));
            ViewModel?.OnPropertyChanged(nameof(ReignTrackStoryText));
        }

        internal static JObject Observe(ReignNpcLivesBehavior owner, string storyId)
        {
            if (!(Game.Current?.GameStateManager?.ActiveState is QuestsState) || _open?.TryGetTarget(out var view) != true
                || view._owner != owner) return new JObject {
                    ["open"] = false, ["markerCount"] = owner.QuestStoryNativeMarkerCount(),
                    ["tracked"] = owner.IsQuestStoryTracked(storyId)
                };
            var rows = view._rows.Where(r => r.QuestLogEntry is StoryLog log && log.Story.Id == storyId).ToList();
            var row = rows.FirstOrDefault()?.QuestLogEntry as StoryLog;
            return new JObject {
                ["open"] = true, ["rows"] = rows.Count, ["selected"] = view.SelectedStory == row && row != null,
                ["title"] = rows.FirstOrDefault()?.Name ?? "", ["next"] = row?.Next ?? "",
                ["revision"] = row?.Story.Revision ?? 0, ["markerCount"] = owner.QuestStoryNativeMarkerCount(),
                ["tracked"] = owner.IsQuestStoryTracked(storyId)
            };
        }
    }

    [PrefabExtension("QuestsScreen", "descendant::ListPanel[@Id='ParentList']/Children")]
    internal sealed class ReignPersonalStoryQuestActions : PrefabExtensionInsertPatch
    {
        private readonly XmlDocument _document = new XmlDocument();
        public override InsertType Type => InsertType.Child;
        public override int Index => 0;

        public ReignPersonalStoryQuestActions()
        {
            const string buttonFrame =
                "<Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Sprite='BlankWhiteSquare' Color='#171717FF' DoNotAcceptEvents='true'/>" +
                "<Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Sprite='gold_frame_9' Color='#7E6A4DFF' DoNotAcceptEvents='true'/>";
            const string layout =
                "<ListPanel WidthSizePolicy='StretchToParent' HeightSizePolicy='CoverChildren' MarginBottom='12' IsVisible='@ReignHasStoryActions' StackLayout.LayoutMethod='HorizontalLeftToRight'><Children>" +
                "<ButtonWidget Id='ReignContinuePersonalStory' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='200' SuggestedHeight='40' IsVisible='@ReignCanContinueStory' Brush='ConversationItem.SoundBrush' Command.Click='ExecuteReignContinueStory' DoNotPassEventsToChildren='true' HoveredCursorState='RightClickLink'>" +
                "<Children>" + buttonFrame +
                "<TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Brush='Info.Text' Brush.Font='ReignSerifDynamic' Brush.FontSize='15' Brush.FontColor='#C5BDAFFF' Brush.TextHorizontalAlignment='Center' Brush.TextVerticalAlignment='Center' Text='Continue story' DoNotAcceptEvents='true'/></Children></ButtonWidget>" +
                "<ButtonWidget Id='ReignTrackPersonalStory' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='220' SuggestedHeight='40' MarginLeft='8' IsVisible='@ReignCanTrackStory' Brush='ConversationItem.SoundBrush' Command.Click='ExecuteReignToggleStoryTracker' DoNotPassEventsToChildren='true' HoveredCursorState='RightClickLink'>" +
                "<Children>" + buttonFrame +
                "<TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Brush='Info.Text' Brush.Font='ReignSerifDynamic' Brush.FontSize='15' Brush.FontColor='#C5BDAFFF' Brush.TextHorizontalAlignment='Center' Brush.TextVerticalAlignment='Center' Text='@ReignTrackStoryText' DoNotAcceptEvents='true'/></Children></ButtonWidget>" +
                "</Children></ListPanel>";
            _document.LoadXml(layout);
        }

        [PrefabExtensionXmlNode(false)]
        public XmlNode GetContent() => _document.DocumentElement;
    }
}
