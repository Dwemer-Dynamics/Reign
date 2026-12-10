using System;
using System.Collections.Generic;
using System.Linq;
using Reign.Client.Actions;
using Reign.Client.Characters.UI;
using Reign.Client.Dialogue.UI;
using Reign.Client.Relationships.UI;
using Reign.Shared.Characters;
using Reign.Client.UI;
using Reign.Client.WorldSimulation.UI;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.Characters.Campaign
{
    public sealed partial class ReignNpcLivesBehavior
    {
        private const string StoryMarkerOwner = "reign_personal_story_destination";
        private string _trackedStoryId = "";

        internal static Settlement PlayerStorySettlement =>
            Settlement.CurrentSettlement ?? MobileParty.MainParty?.CurrentSettlement;

        internal static string PlayerStoryLocationId =>
            PlayerStorySettlement?.StringId ?? MobileParty.MainParty?.StringId ?? "";

        internal IEnumerable<NpcStoryInstance> QuestJournalStories() =>
            !_initialized || !Current(NativeCampaign.Current, _epoch)
                ? Enumerable.Empty<NpcStoryInstance>()
                : State.Stories.Where(HasAcceptedStory);

        private static bool HasAcceptedStory(NpcStoryInstance story) =>
            story?.Definition != null && (story.Accepted || story.Status is "active" or "completed" || story.CompletedPhaseIds.Count > 0);

        internal static bool IsFinishedStory(NpcStoryInstance story) =>
            story.Status is "completed" or "failed" or "cancelled" or "abandoned" or "declined";

        internal static NpcStoryPhase CurrentStoryPhase(NpcStoryInstance story) =>
            story.PhaseIndex >= 0 && story.PhaseIndex < story.Definition.Phases.Count
                ? story.Definition.Phases[story.PhaseIndex] : null;

        internal static string StoryEntryRecap(NpcStoryInstance story, string name) =>
            string.IsNullOrWhiteSpace(story.EntryRecap)
                ? "You accepted " + name + "’s invitation." : story.EntryRecap;

        internal string NextStoryJournalStep(NpcStoryInstance story, string name)
        {
            if (story.Status == "completed") return "This story is complete.";
            if (IsFinishedStory(story)) return "This story has ended.";
            var phase = CurrentStoryPhase(story);
            if (story.Status != "active" || phase == null) return "Wait for " + name + " to bring up the next chapter.";
            if (!WithPlayer(story.HeroId)) return "Continue when " + name + " is back with your party.";
            if (story.LocationId.Length != 0 && story.LocationId != PlayerStoryLocationId)
                return "Go to " + StoryDestinationName(story) + " with " + name + ".";
            var native = PendingStoryEncounter(story, phase);
            if (native?.Kind == "duel") return "Begin the agreed practice duel with " + name + ".";
            if (native?.Kind == "hideout") return "Enter the agreed hideout with " + name + ".";
            return NpcStoryCatalog.DiscussionGuidance(story.Definition, phase, name);
        }

        private static string StoryDestinationName(NpcStoryInstance story)
        {
            string name = Settlement.Find(story.LocationId)?.Name?.ToString() ?? story.LocationName;
            return string.IsNullOrWhiteSpace(name) ? "the agreed place" : name;
        }

        private static NpcStoryObjective PendingStoryEncounter(NpcStoryInstance story, NpcStoryPhase phase) =>
            phase.Objectives.FirstOrDefault(o => (o.Kind == "duel" || o.Kind == "hideout")
                && !story.Evidence.Any(e => e.ObjectiveId == o.Id));

        internal bool CanContinueQuestStory(string id, int revision)
        {
            var story = QuestJournalStories().FirstOrDefault(s => s.Id == id && s.Revision == revision);
            if (story == null || story.Status != "active" || CurrentStoryPhase(story) == null || !WithPlayer(story.HeroId)
                || (story.LocationId.Length != 0 && story.LocationId != PlayerStoryLocationId)) return false;
            var activeState = Game.Current?.GameStateManager?.ActiveState;
            return (activeState is MapState || activeState is QuestsState) && Hero.MainHero?.IsPrisoner == false
                && MobileParty.MainParty?.MapEvent == null && Mission.Current == null
                && NativeCampaign.Current?.ConversationManager?.IsConversationInProgress != true
                && !ReignPartyChatScreenManager.IsOpenOrPending && !ReignIndividualChatScreenManager.IsOpen
                && !ReignSocialEventScreenManager.IsOpen && !ReignPlayerApproachPopup.IsOpen;
        }

        internal void ContinueQuestStory(string id, int revision)
        {
            if (Game.Current?.GameStateManager?.ActiveState is MapState && CanContinueQuestStory(id, revision))
                OpenStory(State.Stories.First(s => s.Id == id && s.Revision == revision));
            else
                InformationManager.DisplayMessage(new InformationMessage("This chapter is unavailable here. Check its next step in Quests."));
        }

        internal bool OpenPersonalStoryQuests(string preferred)
        {
            var manager = Game.Current?.GameStateManager;
            if (!(manager?.ActiveState is MapState)) return false;
            ReignPersonalStoryQuestsMixin.Preselect(this, preferred);
            manager.PushState(manager.CreateState<QuestsState>());
            return true;
        }

        internal bool TryGetStoryInvitation(Hero hero, out NpcStoryInstance invitation)
        {
            invitation = null;
            if (!_initialized || hero == null || !WithPlayer(hero.StringId) || !Current(NativeCampaign.Current, _epoch))
                return false;
            invitation = State.Stories.FirstOrDefault(s => s.HeroId == hero.StringId && s.Status == "invited");
            return invitation != null;
        }

        private static Settlement TrackedStoryDestination(NpcStoryInstance story)
        {
            if (story == null || story.Status != "active" || story.Definition.Category == "brief"
                || string.IsNullOrEmpty(story.LocationId) || CurrentStoryPhase(story) == null) return null;
            return Settlement.Find(story.LocationId);
        }

        internal bool IsQuestStoryTrackable(NpcStoryInstance story) => TrackedStoryDestination(story) != null;

        internal bool IsQuestStoryTracked(string storyId) =>
            !string.IsNullOrEmpty(storyId) && storyId == _trackedStoryId;

        internal bool ToggleQuestStoryMarker(string storyId, int revision)
        {
            var story = QuestJournalStories().FirstOrDefault(s => s.Id == storyId && s.Revision == revision);
            if (TrackedStoryDestination(story) == null || NativeCampaign.Current?.MapTrackerManager == null) return false;
            _trackedStoryId = _trackedStoryId == storyId ? "" : storyId;
            ReconcileQuestStoryMarker();
            return IsQuestStoryTracked(storyId);
        }

        private void ReconcileQuestStoryMarker()
        {
            var trackers = NativeCampaign.Current?.MapTrackerManager;
            if (trackers == null) return;
            var story = QuestJournalStories().FirstOrDefault(s => s.Id == _trackedStoryId);
            var destination = TrackedStoryDestination(story);
            var existing = trackers.GetMapMarkersByQuestId(StoryMarkerOwner).ToList();
            if (destination == null)
            {
                if (story == null || IsFinishedStory(story)) _trackedStoryId = "";
                if (existing.Count > 0) trackers.RemoveAllMapMarkersByQuestId(StoryMarkerOwner);
                return;
            }
            var position = destination.GetPosition();
            string label = story.Definition.Title + " — " + StoryDestinationName(story);
            if (existing.Count == 1 && existing[0].Position.DistanceSquared(position) < 0.01f
                && existing[0].Name.ToString() == label) return;
            trackers.RemoveAllMapMarkersByQuestId(StoryMarkerOwner);
            trackers.CreateMapMarker(Clan.PlayerClan.Banner, new TextObject(label), position, true, StoryMarkerOwner);
        }

        internal int QuestStoryNativeMarkerCount() =>
            NativeCampaign.Current?.MapTrackerManager?.GetMapMarkersByQuestId(StoryMarkerOwner).Count() ?? 0;
    }
}
