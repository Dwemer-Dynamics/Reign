using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Characters.Integration;
using Reign.Client.Dialogue.UI;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Campaign
{
    public static partial class ReignLiveInteractionTestHost
    {
        private static bool ReleaseId(JToken id) => id?.Type == JTokenType.String && id.Value<string>() is { Length: > 0 and <= 80 } value
            && value.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-'));

        private static void RequireNegotiatedReleaseScope(JObject command, JObject enrollment, string source, bool checkFile)
        {
            string save = ActiveSaveName(), point = enrollment?.Value<string>("checkpointSavePointId");
            string campaign = ReignCampaignIdentity.CurrentCampaignId();
            string digest = enrollment?.Value<string>("checkpointSha256");
            if (!_armed || enrollment?.Value<string>("source") != source || string.IsNullOrWhiteSpace(enrollment.Value<string>("campaignTestRunId"))
                || string.IsNullOrWhiteSpace(save) || save != enrollment.Value<string>("disposableSaveName")
                || !save.StartsWith("ReignTest_", StringComparison.Ordinal) || !save.EndsWith("_Current", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(enrollment.Value<string>("protectedBaselineSaveName"))
                || string.Equals(save, enrollment.Value<string>("protectedBaselineSaveName"), StringComparison.OrdinalIgnoreCase)
                || command.Value<string>("campaignId") != campaign || enrollment.Value<string>("campaignId") != campaign
                || command.Value<string>("gameInstanceId") != _gameInstanceId || enrollment.Value<string>("timelineId") != ReignServices.WorldHistory?.TimelineId
                || NativeCampaign.Current?.TimeControlMode != CampaignTimeControlMode.Stop
                || !Guid.TryParseExact(point, "N", out _) || point != ReignServices.SaveSync?.CurrentSavePointId
                || digest == null || digest.Length != 64 || !digest.All(Uri.IsHexDigit)
                || (checkFile && (!NativeSaveHasPoint(save, campaign, point)
                    || !string.Equals(NativeCheckpointHash(save), digest, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("Negotiated release requires this exact paused, armed and checkpointed disposable campaign.");
        }

        private static LiveCommandResult ObserveNegotiatedRelease(JObject command, JObject test, JObject enrollment)
        {
            RequireNegotiatedReleaseScope(command, enrollment, "reign_mcp_structured_actions", true);
            var args = test["arguments"] as JObject;
            string stage = args?.Value<string>("stage");
            if (enrollment.Value<bool?>("recoveryCheckpointVerified") != true || test.Count != 6
                || test.Value<string>("phase") != "fixture" || test.Value<string>("kind") != "fixture"
                || args == null || stage is not ("discover" or "observe" or "leave")
                || (stage == "discover" ? args.Count != 1 : args.Count != 3 || !ReleaseId(args["prisonerId"]) || !ReleaseId(args["agreementId"])))
                throw new InvalidOperationException("Supply one exact release observation or native departure on the retained Current.");
            var behavior = ReignServices.RescueConversation ?? throw new InvalidOperationException("The release behavior is unavailable.");
            string agreement = args.Value<string>("agreementId"), prisoner = args.Value<string>("prisonerId");
            var evidence = stage == "discover" ? behavior.LocalReleaseCustody() : behavior.NegotiatedReleaseEvidence(agreement, prisoner);
            if (stage == "leave")
            {
                string result = ChooseNegotiatedReleaseLine(evidence, prisoner, speak: false);
                evidence = behavior.NegotiatedReleaseEvidence(agreement, prisoner);
                evidence["nativeSelection"] = result;
            }
            evidence["schema"] = "reign-native-negotiated-release-v1";
            evidence["stage"] = stage;
            evidence["campaignId"] = command.Value<string>("campaignId");
            evidence["timelineId"] = enrollment.Value<string>("timelineId");
            evidence["checkpointSavePointId"] = enrollment.Value<string>("checkpointSavePointId");
            evidence["gameInstanceId"] = _gameInstanceId;
            evidence["worldDay"] = CampaignTime.Now.ToDays;
            return LiveCommandResult.Completed("Read the stock custody and agreement evidence for the negotiated release.", evidence);
        }

        private static string ChooseNegotiatedReleaseLine(JObject release, string prisoner, bool speak)
        {
            var manager = NativeCampaign.Current?.ConversationManager;
            if (release.Value<bool?>("nativeMeeting") != true || release.Value<bool?>("freed") != true
                || release.Value<bool?>("isPrisoner") != false || manager == null || !manager.IsConversationInProgress
                || manager.OneToOneConversationHero?.StringId != prisoner)
                throw new InvalidOperationException("The freed NPC's native meeting is unavailable for this signed agreement.");
            const string listen = "reign_agreed_release_listen", leave = "reign_agreed_release_leave";
            var options = manager.CurOptions;
            if (options?.Count == 0 && manager.CurrentSentenceText == "I am told you spoke for my release.")
            {
                manager.DoOptionContinue();
                return "greeting_advanced";
            }
            if (options == null || options.Count != 2 || options.Count(o => o.Id == listen && o.IsClickable) != 1
                || options.Count(o => o.Id == leave && o.IsClickable) != 1)
                return "awaiting_native_choices";
            string line = speak ? listen : leave;
            manager.DoOption(line);
            return line;
        }

        private static async Task<LiveCommandResult> OpenNegotiatedReleaseChatAsync(JObject command)
        {
            var enrollment = command["enrollment"] as JObject;
            string prisoner = command.Value<string>("targetSearch"), agreement = command.Value<string>("negotiatedReleaseAgreementId");
            if (!ReleaseId(command["targetSearch"]) || !ReleaseId(command["negotiatedReleaseAgreementId"])
                || command.Value<string>("mode") != "individual_chat" || command.Value<string>("effects") != "full"
                || command.Value<string>("presentation") != "visible" || command.Value<string>("expectedSaveName") != enrollment?.Value<string>("disposableSaveName"))
                return LiveCommandResult.Failed("A visible, enrolled negotiated-release conversation and exact former prisoner are required.");
            bool selected = false, advancedGreeting = false;
            try
            {
                for (int poll = 0; poll < 180; poll++)
                {
                    var result = await ReignMainThread.InvokeAsync(() =>
                    {
                        RequireNegotiatedReleaseScope(command, enrollment, "reign_mcp_action_probe", poll == 0);
                        if (_individualVm != null || _partyVm != null || _eventVm != null || _courtMatter != null || _correspondenceHero != null)
                            throw new InvalidOperationException("Another live interaction owns a conversation.");
                        var evidence = ReignServices.RescueConversation?.NegotiatedReleaseEvidence(agreement, prisoner);
                        if (evidence?.Value<bool?>("signed") != true || evidence.Value<bool?>("freed") != true
                            || evidence.Value<string>("phase") is not ("freed" or "presenting" or "speak" or "speaking"))
                            throw new InvalidOperationException("The signed, completed release has no pending speak-or-leave meeting for this NPC.");
                        if (evidence.Value<bool?>("guestConversation") == true)
                        {
                            _individualVm = ReignIndividualChatScreenManager.ActiveViewModel;
                            _activeRunId = command.Value<string>("runId");
                            _activeMode = "individual_chat";
                            _presentation = "visible";
                            _lastNpcReplyText = string.Empty;
                            return LiveCommandResult.Completed("Attached to the freed NPC's original production conversation.",
                                new JObject { ["negotiatedReleaseAgreementId"] = agreement, ["prisonerId"] = prisoner,
                                    ["nativeListenSelected"] = selected, ["attachedOriginalConversation"] = true });
                        }
                        if (!selected && evidence.Value<bool?>("nativeMeeting") == true
                            && (!advancedGreeting || NativeCampaign.Current.ConversationManager.CurOptions?.Count > 0))
                        {
                            string choice = ChooseNegotiatedReleaseLine(evidence, prisoner, speak: true);
                            selected = choice == "reign_agreed_release_listen";
                            advancedGreeting |= choice == "greeting_advanced";
                        }
                        return null;
                    }).ConfigureAwait(false);
                    if (result != null) return result;
                    await Task.Delay(250).ConfigureAwait(false);
                }
            }
            catch (Exception error) { return LiveCommandResult.Failed(error.Message); }
            return LiveCommandResult.Failed("The freed NPC's original production conversation did not open within 45 seconds.");
        }
    }
}
