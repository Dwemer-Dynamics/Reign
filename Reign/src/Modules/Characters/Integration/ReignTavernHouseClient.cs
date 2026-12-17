using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Campaign;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using static Reign.Client.Platform.Integration.ReignServerClient;
using Reign.Client.Characters.Campaign;
using Reign.Client.Characters.UI;
using Reign.Client.Dialogue.Integration;
using Reign.Client.Dialogue.Runtime;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Settings;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Characters.Integration
{
    internal static class ReignTavernHouseClient
    {
        private static readonly ConditionalWeakTable<ReignTavernHouseScreenVM, Dictionary<string, string>> SightingAttempts =
            new ConditionalWeakTable<ReignTavernHouseScreenVM, Dictionary<string, string>>();

        /// <summary>Call on the native main thread, before starting asynchronous work.</summary>
        public static JObject BuildTavernHousePayload(Settlement town, string conversationId)
        {
            var behavior = ReignServices.TavernHouse;
            if (town?.IsTown != true || behavior == null || Hero.MainHero == null || string.IsNullOrWhiteSpace(conversationId))
                throw new InvalidOperationException("A live town, native player and tavern conversation identity are required.");
            var roster = new JArray();
            foreach (var hero in behavior.GetStaff(town))
            {
                JObject profile = BuildHeroProfile(hero);
                profile["isAvailable"] = behavior.IsAvailable(hero, town);
                profile["isMadam"] = behavior.GetMadam(town) == hero;
                profile["tavernHouse"] = behavior.Metadata(hero);
                roster.Add(profile);
            }
            return new JObject {
                ["campaignId"] = GetCampaignId(), ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
                ["conversationSessionId"] = conversationId, ["townId"] = town.StringId, ["townName"] = town.Name.ToString(), ["isTown"] = true,
                ["playerHeroStringId"] = Hero.MainHero.StringId, ["mainHeroStringId"] = Hero.MainHero.StringId, ["player"] = BuildHeroProfile(Hero.MainHero),
                ["playerIdentity"] = BuildPlayerIdentityContext(), ["playerName"] = Hero.MainHero.Name.ToString(),
                ["worldDay"] = CampaignTime.Now.ToDays, ["roster"] = roster,
                ["identityRoster"] = new JArray(behavior.GetStaff(town).Concat(new[] { Hero.MainHero }).Distinct().Select(BuildIdentityRosterEntry)),
                ["madamId"] = behavior.GetMadam(town)?.StringId ?? "", ["sceneInterface"] = "tavern_house",
                ["sceneContext"] = "A private tavern-house conversation in " + town.Name,
                ["sceneOpportunity"] = new JObject { ["private"] = true, ["exposure"] = 0.10d, ["witnessIds"] = new JArray() } };
        }

        public static async Task<JObject> PostTavernHouseAsync(string operation, JObject payload,
            Reign.Core.Contracts.Actions.ActionAgreement actionDraft = null, string pickedLocalSightingSubjectId = null)
        {
            try
            {
                if (!new[] { "respond", "confirm", "scene", "close", "prepare-developer-visit" }.Contains(operation, StringComparer.Ordinal))
                    throw new InvalidOperationException("Unknown tavern operation.");
                if (payload == null) throw new ArgumentNullException(nameof(payload));
                if (ReignSettings.Instance != null && !ReignSettings.Instance.UseLocalServer)
                    return new JObject { ["ok"] = false, ["error"] = "Local server is disabled." };
                var request = (JObject)payload.DeepClone();
                bool restoredRetry = request.Value<bool>("localSightingRestoredRetry");
                request.Remove("localSightingRestoredRetry");
                request.Remove(ReignLocalSightings.PickedSubjectField);
                request.Remove(ReignLocalSightings.Field);
                Hero speaker = null; var participants = new List<Hero>();
                RequestFence fence = null;
                Action<JObject> completeAction = null;
                Func<bool> sightingOwner = null;
                bool sighting = false;
                if (operation == "respond")
                {
                    await ReignMainThread.InvokeAsync(() => {
                        if (GetCampaignId() != request.Value<string>("campaignId") || (ReignServices.WorldHistory?.TimelineId ?? "main") != request.Value<string>("timelineId"))
                            throw new InvalidOperationException("The campaign changed before this conversation turn.");
                        fence = RequestFence.Capture();
                        var town = Settlement.Find(request.Value<string>("townId"));
                        var behavior = ReignServices.TavernHouse;
                        if (behavior == null || Hero.MainHero?.CurrentSettlement != town) throw new InvalidOperationException("The player is no longer at this town.");
                        speaker = Hero.Find(request.Value<string>("speakerHeroStringId"));
                        var receipt = behavior.GetOpenVisit(town);
                        participants = receipt?.ServerConfirmed == true
                            ? receipt.ParticipantHeroIds.Select(Hero.Find).Where(x => x != null).ToList()
                            : new[] { behavior.GetMadam(town) }.Where(x => x != null).ToList();
                        if (!participants.Contains(speaker)) throw new InvalidOperationException("This character is not in the current private conversation.");
                        var session = new ReignPartyChatSession(); session.RestoreIdentity(request.Value<string>("conversationSessionId"));
                        var native = BuildPartyChatPayload(session, speaker, participants, request.Value<string>("playerText") ?? "");
                        foreach (var property in native.Properties())
                            if (!new[] { "conversationSessionId", "sceneContext", "eventId", "turnId", "sceneTurnId", "groupTranscript", "transcript" }.Contains(property.Name, StringComparer.Ordinal))
                                request[property.Name] = property.Value.DeepClone();
                        request["sceneTurnId"] = request.Value<string>("playerTurnId") ?? request.Value<string>("requestId");
                        request["structuredActionRecipientId"] = payload.Value<string>("structuredActionRecipientId") ?? "";
                        request["turnId"] = request["sceneTurnId"]?.DeepClone();
                        var fresh = BuildTavernHousePayload(town, request.Value<string>("conversationSessionId"));
                        request["roster"] = fresh["roster"]; request["player"] = fresh["player"];
                        request["identityRoster"] = fresh["identityRoster"];
                        request["sceneOpportunity"] = fresh["sceneOpportunity"];
                        request["correlationId"] = request.Value<string>("correlationId") ?? NewCorrelationId("tavern_house", speaker.StringId);
                        completeAction = ReignStructuredActionClient.BeginStructuredActionExchange(request, speaker, actionDraft, receipt == null);
                        request["channel"] = "party_chat"; request["phaseId"] = "tavern_house";
                        request["locationId"] = town.StringId; request["sceneInterface"] = "tavern_house";
                        var view = ReignTavernHouseScreenManager.ActiveViewModel;
                        sightingOwner = () => view != null && view.Town == town && ReignTavernHouseScreenManager.IsOpen
                            && !ReignTavernHouseScreenManager.IsCalibrationFixture
                            && ReferenceEquals(view, ReignTavernHouseScreenManager.ActiveViewModel)
                            && fence.IsCurrent() && Hero.MainHero?.CurrentSettlement == town
                            && ReferenceEquals(behavior, ReignServices.TavernHouse)
                            && behavior.IsAvailable(speaker, town) && ReferenceEquals(receipt, behavior.GetOpenVisit(town))
                            && (receipt == null ? speaker == behavior.GetMadam(town)
                                : receipt.ServerConfirmed && receipt.ConversationId == request.Value<string>("conversationSessionId")
                                    && receipt.ParticipantHeroIds.Contains(speaker.StringId));
                        ReignLocalSightings.BindFollowUp(request, speaker);
                        sighting = ReignLocalSightings.IsInquiry(request);
                        if (!sighting) ReignLocalSightings.ObserveOtherContribution(request);
                    }).ConfigureAwait(false);
                    JObject floor = await PostJsonAsync("/tavern-house/turn-plan", request).ConfigureAwait(false);
                    if (floor.Value<bool?>("ok") != true)
                        return floor;
                    // Respond replay uses the same contribution hash, including
                    // the immutable picker attachment. Planning never gets it.
                    if (!string.IsNullOrEmpty(pickedLocalSightingSubjectId))
                        request[ReignLocalSightings.PickedSubjectField] = pickedLocalSightingSubjectId;
                    if (floor.Value<bool?>("completedReplay") != true)
                    {
                        if (!(floor["responseOrder"] is JArray planned))
                            throw new InvalidOperationException("The private conversation speaking plan is unavailable.");
                        if (planned.Values<string>().Contains(speaker.StringId, StringComparer.OrdinalIgnoreCase))
                        {
                            if (sighting)
                            {
                                if (!TryGetLocalSightingDistance(out _))
                                    throw new InvalidOperationException("Local sightings are temporarily unavailable.");
                                await ReignMainThread.InvokeAsync(() =>
                                {
                                    EnsureRequestOwner(sightingOwner, "tavern house sighting capture");
                                    var view = ReignTavernHouseScreenManager.ActiveViewModel;
                                    var attempts = SightingAttempts.GetValue(view,
                                        _ => new Dictionary<string, string>(StringComparer.Ordinal));
                                    string requestId = request.Value<string>("requestId");
                                    if (restoredRetry || string.IsNullOrEmpty(requestId)
                                        || attempts.TryGetValue(speaker.StringId, out string previous) && previous == requestId)
                                        return;
                                    attempts[speaker.StringId] = requestId;
                                    ReignLocalSightings.Capture(request, speaker, sightingOwner);
                                }).ConfigureAwait(false);
                            }
                            else await AttachContextBundlesAsync(request, "party_chat", speaker, participants).ConfigureAwait(false);
                        }
                    }
                }
                JObject response = sighting
                    ? await PostOwnedJsonAsync("/tavern-house/" + operation, request,
                        () => sightingOwner() && ReignLocalSightings.IsCurrentSample(request)).ConfigureAwait(false)
                    : await PostJsonAsync("/tavern-house/" + operation, request).ConfigureAwait(false);
                if (completeAction != null && !ReignLocalSightings.TranscriptOnly(response)) await ReignMainThread.InvokeAsync(() => {
                    Reign.Client.Characters.Actions.ReignTavernHouseAction.RegisterPrepared(response);
                    completeAction(response);
                }).ConfigureAwait(false);
                if (operation == "respond" && response?.Value<bool?>("ok") == true)
                    await ReignMainThread.InvokeAsync(() => {
                        bool CurrentTurn() => fence?.IsCurrent() == true
                            && Hero.MainHero?.CurrentSettlement?.StringId == request.Value<string>("townId");
                        if (!CurrentTurn()) return;
                        if (ReignLocalSightings.TranscriptOnly(response))
                        {
                            if (sightingOwner?.Invoke() == true) ReignLocalSightings.Accepted(request, speaker.StringId, response);
                            return;
                        }
                        ApplyHeroEncyclopediaText(speaker, response.Value<string>("encyclopediaText") ?? "");
                        _ = ObservePlayerHistoricalClaimForListenersSafelyAsync(speaker, Array.Empty<Hero>(),
                            request.Value<string>("playerText"), "party_chat", response, CurrentTurn);
                    }).ConfigureAwait(false);
                return response;
            }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["error"] = ex.Message }; }
        }
    }
}
