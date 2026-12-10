using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Campaign;
using TaleWorlds.CampaignSystem;
using static Reign.Client.Platform.Integration.ReignServerClient;
using Reign.Client.Characters.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.WorldSimulation.Runtime;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Characters.Integration
{
    internal static class ReignNpcStoryClient
    {
        internal static string StorySceneSessionId(ReignSocialEventSession session) =>
            "npc_story_scene_" + session.PersonalStory.Id + "_" + session.PersonalStory.Revision;
        internal static async Task<JObject> StartNpcStorySceneAsync(ReignSocialEventSession session)
        {
            var story = session.PersonalStory;
            Hero hero = null;
            JObject context = await ReignMainThread.InvokeAsync(() => {
                var owner = ReignServices.NpcLives;
                var current = owner?.State.Stories.FirstOrDefault(s => s.Id == story.Id);
                if (current == null || current.Status != "active" || current.Revision != story.Revision
                    || !owner.WithPlayer(story.HeroId))
                    throw new InvalidOperationException("This chapter has changed. Check its next step in Quests.");
                hero = WorldSimulation.World.ReignObjectResolver.FindHero(story.HeroId);
                string place = ReignNpcLivesBehavior.PlayerStoryLocationId;
                if (story.LocationId.Length > 0 && story.LocationId != place)
                    throw new InvalidOperationException("The story location has changed. Check its next step in Quests.");
                var p = ReignNpcLivesClient.CaptureNpcLivesContext(owner.Generation);
                p["locationId"] = place;
                p["heroName"] = hero?.Name?.ToString() ?? story.HeroId;
                p["npcLifeAudienceIds"] = new JArray(Hero.MainHero.StringId, story.HeroId);
                p["sessionId"] = StorySceneSessionId(session); p["heroId"] = story.HeroId;
                p["npcStoryId"] = story.Id; p["npcLivesRevision"] = story.Revision;
                p["conversationMode"] = "npc_story"; p["suppressRelationshipAssessment"] = true;
                return p;
            }).ConfigureAwait(false);
            var opened = await StartConversationSessionWithIdentityAsync(hero, context).ConfigureAwait(false);
            if (!opened.Ok || opened.SessionId != context.Value<string>("sessionId")) throw new InvalidOperationException("The story conversation could not be opened.");
            session.PersonalStoryContext = context;
            var history = await ReignNpcLivesClient.NpcLivesRequestAsync("scene-open", context).ConfigureAwait(false);
            if (history.Value<bool?>("ok") != true) throw new InvalidOperationException(history.Value<string>("error") ?? "The story transcript could not be restored.");
            return history;
        }
        internal static async Task<ReignSocialEventTurnReply> RequestNpcStoryTurnAsync(ReignSocialEventSession session, string text,
            string turnId, Reign.Core.Contracts.Actions.ActionAgreement actionDraft, Func<bool> requestOwner = null)
        {
            await session.PersonalStoryReady.ConfigureAwait(false);
            var story = session.PersonalStory;
            var owner = await ReignMainThread.InvokeAsync(() => ReignServices.NpcLives).ConfigureAwait(false);
            await owner.RefreshLifeSnapshotAsync().ConfigureAwait(false);
            Hero hero = await ReignMainThread.InvokeAsync(() => {
                EnsureRequestOwner(requestOwner, "story turn capture");
                var current = owner.State.Stories.FirstOrDefault(s => s.Id == story.Id);
                if (current == null || current.Status != "active" || current.Revision != story.Revision)
                    throw new InvalidOperationException("This chapter has ended or changed. Reopen Quests to continue.");
                string place = ReignNpcLivesBehavior.PlayerStoryLocationId;
                var npc = WorldSimulation.World.ReignObjectResolver.FindHero(story.HeroId);
                if (npc == null || !owner.WithPlayer(story.HeroId)
                    || story.LocationId.Length > 0 && story.LocationId != place)
                    throw new InvalidOperationException("The required companion or story location is no longer available.");
                return npc;
            }).ConfigureAwait(false);
            var reply = await RequestDialogueResponseAsync(hero, text, StorySceneSessionId(session),
                correlationId: turnId, conversationContext: session.PersonalStoryContext, actionDraft: actionDraft,
                requestOwner: requestOwner).ConfigureAwait(false);
            var result = new ReignSocialEventTurnReply { Ok = reply.Ok, Error = reply.Error, TurnId = turnId, RawResponse = reply.RawResponse };
            if (reply.Ok)
            {
                result.ParticipantResults.Add(new ReignEventReply { Ok = true, HeroStringId = story.HeroId, Text = reply.Text,
                    Emotion = reply.Emotion, Intent = reply.Intent, RawResponse = reply.RawResponse });
                result.AddressedHeroStringIds.Add(story.HeroId);
                await owner.RefreshLifeSnapshotAsync().ConfigureAwait(false);
            }
            return result;
        }
    }
}
