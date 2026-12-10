using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Client.Actions;
using Reign.Client.Events;
using Reign.Shared.Characters;
using Reign.Client.UI;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Reign.Client.Dialogue.UI;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.WorldSimulation.Runtime;
using Reign.Client.WorldSimulation.UI;

namespace Reign.Client.Characters.Campaign
{
    public sealed partial class ReignNpcLivesBehavior
    {
        private void AddLifeMenus(CampaignGameStarter starter)
        {
            foreach (string menu in new[] { "town", "castle", "village", "hideout_place" })
                starter.AddGameMenuOption(menu, "reign_story_locations_" + menu, "Story Locations",
                    args => { args.optionLeaveType = GameMenuOption.LeaveType.Submenu;
                        return StoryLocationsAvailable(); },
                    args =>
                    {
                        string storyId = StoriesAtCurrentPlace().LastOrDefault()?.Id;
                        if (storyId == null) return;
                        args.MapState?.ExitMenuMode();
                        OpenPersonalStoryQuests(storyId);
                    }, false, 6);
        }
        private bool StoryLocationsAvailable() => _initialized && StoriesAtCurrentPlace().Any();
        private void RefreshStoryLocationMenu(bool wasAvailable)
        {
            if (wasAvailable == StoryLocationsAvailable()) return;
            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
            var context = campaign?.CurrentMenuContext;
            string menu = context?.GameMenu?.StringId ?? "";
            if (!new[] { "town", "castle", "village", "hideout_place" }.Contains(menu)) return;
            // Repaint the existing menu after asynchronous state initialization or
            // a new/completed story; re-entering it would disturb native context.
            campaign.GameMenuManager.RefreshMenuOptions(context);
        }
        internal bool WithPlayer(string id)
        {
            Hero hero = ReignActionService.HeroById(id);
            MobileParty party = MobileParty.MainParty;
            return party != null && Free(hero) && hero.PartyBelongedTo == party
                && party.MemberRoster.Contains(hero.CharacterObject);
        }
        private IEnumerable<NpcStoryInstance> StoriesAtCurrentPlace() => State.Stories.Where(s =>
            s.Status == "active" && s.PhaseIndex < s.Definition.Phases.Count && WithPlayer(s.HeroId)
            && (s.LocationId.Length == 0 || s.LocationId == PlayerStoryLocationId));
        internal bool HasPartyRecords => _initialized && (_failedOperations.Count > 0
            || State.Leaves.Any(l => l.Status != "cancelled")
            || State.Announcements.Any(a => a.PlayerId == Hero.MainHero?.StringId)
            || _meetingTravel.Values.Any(j => j.ControlAgreementId.Length == 0));

        internal void OpenPartyRecords()
        {
            if (!HasPartyRecords) return;
            var entries = new List<InquiryElement>();
            foreach (var failure in _failedOperations)
                entries.Add(LifeJournalEntry("failure:" + failure.Key, "Needs review — " + failure.Value));
            foreach (var leave in State.Leaves.Where(l => l.Status != "cancelled").Reverse())
                entries.Add(LifeJournalEntry("leave:" + leave.Id,
                    (ReignActionService.HeroById(leave.HeroId)?.Name?.ToString() ?? "Companion") + " — personal business (" + leave.Status + ")"
                    + (leave.ReturnDay.HasValue ? "\nExpected return: day " + leave.ReturnDay.Value.ToString("0.##", CultureInfo.InvariantCulture) : "")));
            foreach (var a in State.Announcements.Where(a => a.PlayerId == Hero.MainHero.StringId).Reverse())
                entries.Add(LifeJournalEntry("announcement:" + a.Id, "Party announcement — day " + a.WorldDay.ToString("0.##", CultureInfo.InvariantCulture)
                    + "\n" + a.Text));
            foreach (var journey in _meetingTravel.Values.Where(j => j.ControlAgreementId.Length == 0).Reverse())
            {
                var m = journey.Meeting;
                entries.Add(LifeJournalEntry("meeting:" + m.Id, "Meeting — " + m.Purpose + " (" + m.Status + ")\n"
                    + MeetingPlaceName(m.DestinationId)));
            }
            if (entries.Count == 0) { InformationManager.DisplayMessage(new InformationMessage("There are no party records to review yet.")); return; }
            MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
                "Party records", "Choose a party record to review.",
                entries, true, 1, 1, "Open", "Close", selected => {
                    string key = selected?.FirstOrDefault()?.Identifier as string;
                    if (key == null) return;
                    if (key.StartsWith("failure:", StringComparison.Ordinal))
                    {
                        if (_failedOperations.TryGetValue(key.Substring(8), out string detail))
                            ShowLifeNote("Personal matter needs review", detail);
                        return;
                    }
                    if (key.StartsWith("announcement:", StringComparison.Ordinal))
                    {
                        var announcement = State.Announcements.FirstOrDefault(a => "announcement:" + a.Id == key);
                        if (announcement != null) ShowLifeNote("Party announcement", announcement.Text + "\n\nHeard by: "
                            + string.Join(", ", announcement.RecipientIds.Select(id => ReignActionService.HeroById(id)?.Name?.ToString() ?? id)));
                        return;
                    }
                    if (key.StartsWith("leave:", StringComparison.Ordinal))
                    {
                        var leave = State.Leaves.FirstOrDefault(l => "leave:" + l.Id == key);
                        Hero hero = ReignActionService.HeroById(leave?.HeroId);
                        if (leave != null && WithPlayer(leave.HeroId))
                            ReignIndividualChatScreenManager.OpenForHero(hero, new JObject {
                                ["npcLifeRequestId"] = leave.Id, ["npcLivesRevision"] = leave.Revision,
                                ["npcLifeInvitationEntry"] = leave.Status == "discussing"
                            }, null);
                        else if (leave != null) ShowLifeNote("Personal leave", "Status: " + leave.Status
                            + ". Time away: " + leave.AbsenceDays.ToString("0.##", CultureInfo.InvariantCulture) + " days after departure.");
                    }
                    else
                    {
                        var journey = _meetingTravel.Values.FirstOrDefault(m => "meeting:" + m.Meeting.Id == key && m.ControlAgreementId.Length == 0);
                        if (journey == null) return;
                        var m = journey.Meeting;
                        ShowLifeNote("Summoned meeting", m.Purpose + "\n" + (m.ScheduledArrivalDay.HasValue
                            ? "Agreed arrival: day " + m.ScheduledArrivalDay.Value.ToString("0.##", CultureInfo.InvariantCulture)
                                + " (" + m.ArrivalDelayDays.Value.ToString("0.##", CultureInfo.InvariantCulture) + " days from agreement).\n" : "") + (m.ArrivalDay.HasValue
                            ? "Arrival: day " + m.ArrivalDay.Value.ToString("0.##", CultureInfo.InvariantCulture)
                                + ". Both remain until day " + m.ReleaseDay.Value.ToString("0.##", CultureInfo.InvariantCulture) + "."
                            : "The leader waits for the summoned person. Both will then stay " + m.StayDays.ToString("0.##", CultureInfo.InvariantCulture)
                                + " days from actual arrival. A battle or unsafe relocation can postpone arrival.")
                            + (m.Interruption.Length > 0 ? "\n" + m.Interruption : "")
                            + (!journey.Terminal ? "\nTo change the place or duration, or cancel, approach the leader and use the corresponding meeting action. Both sides must accept the new terms." : ""));
                    }
                }, null, "", false), true, false);
        }
        private static InquiryElement LifeJournalEntry(string id, string details)
        {
            // Native inquiry rows have a fixed height. Keep their label compact;
            // the full title, status and location remain available in the hint.
            string label = details.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            int[] characters = StringInfo.ParseCombiningCharacters(label);
            if (characters.Length > 32) label = label.Substring(0, characters[31]).TrimEnd() + "…";
            return new InquiryElement(id, label, null, true, details);
        }
        private static void ShowLifeNote(string title, string text) =>
            InformationManager.ShowInquiry(new InquiryData(title, text, true, false, "Close", "", null, null), true);
        private void OpenStory(NpcStoryInstance story)
        {
            if (story == null || !CanContinueQuestStory(story.Id, story.Revision)) return;
            Hero hero = ReignActionService.HeroById(story.HeroId);
            var phase = CurrentStoryPhase(story);
            var native = PendingStoryEncounter(story, phase);
            if (native != null)
            {
                InformationManager.ShowInquiry(new InquiryData("Story Encounter — " + phase.Title,
                    native.Kind == "duel" ? "Begin your agreed practice duel with " + hero.Name + "?" : "Enter the agreed bandit hideout with " + hero.Name + "?",
                    true, true, "Begin", "Later", () =>
                    {
                        if (CanContinueQuestStory(story.Id, story.Revision)) StartStoryEncounter(story.Id, native.Id);
                    }, null), true);
                return;
            }
            Settlement place = PlayerStorySettlement;
            string terrain = "";
            string location = place?.Name?.ToString() ?? "Your current surroundings";
            if (place == null && ReignSocialEventsCampaignBehavior.TryGetGeneratedWildernessTerrain(out string key, out string mapLocation))
            {
                terrain = key;
                location = mapLocation;
            }
            int minute = (int)(CampaignTime.Now.CurrentHourInDay * 60) % (24 * 60);
            string time = (minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" +
                (minute % 60).ToString("00", CultureInfo.InvariantCulture);
            var record = new SocialEventRecord {
                EventId = "npc_story_scene_" + story.Id + "_" + story.Revision, TemplateId = "generated_wilderness",
                DisplayName = "Story Encounter — " + phase.Title, IsGeneratedWildernessEvent = true,
                HostHeroStringId = hero.StringId, AttendeeHeroStringIds = new List<string> { hero.StringId },
                SettlementStringId = place?.StringId ?? "", GeneratedTerrainKey = terrain,
                GeneratedLocationText = location, GeneratedTimeOfDayText = time,
                GeneratedPlayerHook = NextStoryJournalStep(story, hero.Name.ToString())
            };
            var session = new ReignSocialEventSession(record) { PersonalStory = story };
            ReignSocialEventScreenManager.Open(session, null);
        }
    }
}
