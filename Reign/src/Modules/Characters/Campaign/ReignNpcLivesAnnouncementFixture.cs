using System;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json.Linq;
using Reign.Client.Actions;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.MountAndBlade;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;
using static Reign.Client.Characters.Campaign.ReignNpcLivesBehavior;
using Reign.Client.Characters.Campaign;
using Reign.Client.Characters.Integration;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.WorldSimulation.Actions;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.WorldSimulation.Campaign
{
    public static partial class ReignLiveInteractionTestHost
    {
        internal static bool NpcLivesFixtureBridgeArmed => _armed;
    }

    // Harness-owned announcement delivery control. The process-local hold stays on ReignNpcLivesBehavior.
    internal static partial class ReignNpcLivesTestControls
    {
        private const double NativeAnnouncementHoldMaximumSeconds = 180d;

        // Executed against the actual compiled client by the provider-free licensed probe.
        // The clock is process-local and monotonic; neither a save nor an HTTP request owns it.
        internal static bool AnnouncementTransportScopeAllows(bool sameCampaign, bool sameEpoch, bool sameTimeline,
            bool sameGeneration, bool sameSave, bool armed, bool paused, bool notSaving, double elapsedSeconds)
            => sameCampaign && sameEpoch && sameTimeline && sameGeneration && sameSave && armed && paused && notSaving
                && !double.IsNaN(elapsedSeconds) && !double.IsInfinity(elapsedSeconds)
                && elapsedSeconds >= 0 && elapsedSeconds < NativeAnnouncementHoldMaximumSeconds;

        private static bool AnnouncementHoldOwnsCurrent(ReignNpcLivesBehavior lives, NativeAnnouncementDeliveryHold hold) => hold != null
            && lives.Current(hold.Owner, hold.Epoch) && hold.Campaign == lives._campaign && hold.Timeline == lives._timeline
            && hold.Generation == lives.Generation && hold.SaveName == ReignServerClient.ActiveNativeSaveName();

        private static bool AnnouncementHoldActive(ReignNpcLivesBehavior lives, NativeAnnouncementDeliveryHold hold) => hold != null
            && AnnouncementTransportScopeAllows(ReferenceEquals(hold.Owner, NativeCampaign.Current), hold.Epoch == lives._epoch,
                hold.Campaign == lives._campaign && hold.Timeline == lives._timeline, hold.Generation == lives.Generation,
                hold.SaveName == ReignServerClient.ActiveNativeSaveName(), ReignLiveInteractionTestHost.NpcLivesFixtureBridgeArmed,
                NativeCampaign.Current?.TimeControlMode == CampaignTimeControlMode.Stop,
                !ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress, hold.Clock.Elapsed.TotalSeconds);

        private static void RetireAnnouncementHoldIfInvalid(ReignNpcLivesBehavior lives)
        {
            var hold = lives._nativeAnnouncementDeliveryHold;
            if (hold == null || AnnouncementHoldActive(lives, hold)) return;
            // A foreign/restored campaign must not receive a stale fixture journal write.
            if (AnnouncementHoldOwnsCurrent(lives, hold))
            {
                if (hold.Receipt.Value<string>("status") != "uncertain") hold.Receipt["status"] = "expired";
                hold.Receipt["expired"] = true;
                hold.Receipt["retiredUtc"] = DateTime.UtcNow.ToString("O");
                ReignServices.Agreement?.SaveNativeOperation(hold.Operation, hold.Receipt);
            }
            lives._nativeAnnouncementDeliveryHold = null;
        }

        private static JArray AnnouncementMemberIds(JObject payload) => new JArray((payload["members"] as JArray ?? new JArray())
            .OfType<JObject>().Where(m => m.Value<bool?>("alive") == true && m.Value<bool?>("free") == true
                && m.Value<bool?>("adult") == true && m.Value<bool?>("inMainParty") == true
                && m.Value<string>("partyId") == payload.Value<string>("partyId"))
            .Select(m => m.Value<string>("heroId")).Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal));

        private static JArray CurrentAnnouncementMemberIds(ReignNpcLivesBehavior lives) => AnnouncementMemberIds(ReignNpcLivesClient.CaptureNpcLivesContext(lives.Generation, true));

        private static bool CaptureHeldAnnouncement(ReignNpcLivesBehavior lives, NativeAnnouncementDeliveryHold hold, JObject row)
        {
            if (row == null) return true;
            var payload = row["payload"] as JObject;
            string operation = row.Value<string>("operationId") ?? "";
            string digest = PartyComposerDigest(payload);
            var captured = hold.Receipt["queuedAnnouncement"] as JObject;
            if (payload == null || operation.Length == 0 || captured != null
                && (captured.Value<string>("operationId") != operation || captured.Value<string>("payloadDigest") != digest))
            {
                hold.Receipt["status"] = "uncertain";
                hold.Receipt["error"] = "The original queued announcement identity or bytes changed; inspect or restore the enrolled Current.";
                ReignServices.Agreement.SaveNativeOperation(hold.Operation, hold.Receipt);
                return false;
            }
            if (captured == null)
            {
                hold.Receipt["queuedAnnouncement"] = new JObject {
                    ["operationId"] = operation, ["payloadDigest"] = digest,
                    ["textLength"] = payload.Value<string>("text")?.Length ?? 0,
                    ["sourceMemberIds"] = AnnouncementMemberIds(payload), ["worldDay"] = payload["worldDay"]?.DeepClone(),
                    ["capturedUtc"] = DateTime.UtcNow.ToString("O") };
                ReignServices.Agreement.SaveNativeOperation(hold.Operation, hold.Receipt);
            }
            return true;
        }

        // Called only at the ordinary outbox dispatch boundary. It never edits, removes,
        // acknowledges, retargets or sends a payload. Expiry resumes ordinary transport.
        internal static bool HoldAnnouncementDeliveryForNativeTest(ReignNpcLivesBehavior lives, JObject row)
        {
            if (row?.Value<string>("route") != "announcement") return false;
            RetireAnnouncementHoldIfInvalid(lives);
            var hold = lives._nativeAnnouncementDeliveryHold;
            if (hold == null) return false;
            CaptureHeldAnnouncement(lives, hold, row);
            return true;
        }

        private static JObject AnnouncementControlObservation(ReignNpcLivesBehavior lives, JObject retained, bool replayed)
        {
            var result = (JObject)retained.DeepClone();
            var hold = lives._nativeAnnouncementDeliveryHold;
            result["replayed"] = replayed;
            result["active"] = hold != null && hold.Operation == retained.Value<string>("operationId") && AnnouncementHoldActive(lives, hold);
            result["currentMemberIds"] = CurrentAnnouncementMemberIds(lives);
            result["outboxCount"] = lives._outbox.Count;
            result["worldDay"] = CampaignTime.Now.ToDays;
            return result;
        }

        internal static JObject ControlNativeAnnouncementDelivery(ReignNpcLivesBehavior lives, JObject test, JObject command)
        {
            string[] fields = { "caseId", "phase", "heroId", "otherHeroId", "operationId", "control" };
            if (test.Count != fields.Length || test.Properties().Any(p => !fields.Contains(p.Name)
                || p.Value.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)p.Value)
                || ((string)p.Value).Length > 128 || ((string)p.Value).Any(ch => !char.IsLetterOrDigit(ch) && ch != '_' && ch != '-' && ch != ':'))
                || test.Value<string>("phase") != "announcement_transport" || test.Value<string>("heroId") == test.Value<string>("otherHeroId")
                || !new[] { "arm", "observe", "release" }.Contains(test.Value<string>("control")))
                throw new InvalidOperationException("Supply only the exact bounded announcement control, case, operation and two distinct NPC identities.");
            var campaign = NativeCampaign.Current;
            if (!ReignLiveInteractionTestHost.OwnsNpcLivesSession || !lives._initialized || lives.Generation.Length == 0 || !lives.Current(campaign, lives._epoch)
                || campaign.TimeControlMode != CampaignTimeControlMode.Stop || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress)
                throw new InvalidOperationException("The announcement control requires its exact enrolled paused NPC Lives session.");
            string operation = "npc_announcement_hold:" + test.Value<string>("operationId");
            string save = command["enrollment"]?.Value<string>("disposableSaveName") ?? "";
            string hash = PartyComposerDigest(new { campaign = lives._campaign, timeline = lives._timeline, generation = lives.Generation, save,
                gameInstance = command.Value<string>("gameInstanceId"), caseId = test.Value<string>("caseId"),
                heroId = test.Value<string>("heroId"), otherHeroId = test.Value<string>("otherHeroId"), operationId = test.Value<string>("operationId") });
            var journal = ReignServices.Agreement ?? throw new InvalidOperationException("Native fixture journal is unavailable.");
            RetireAnnouncementHoldIfInvalid(lives);
            var retained = journal.NativeOperation(operation);
            string control = test.Value<string>("control");
            if (retained != null)
            {
                if (retained.Value<string>("requestHash") != hash)
                    throw new InvalidOperationException("This operation identity already belongs to another exact announcement control.");
                var hold = lives._nativeAnnouncementDeliveryHold;
                if (control == "arm" || hold == null || hold.Operation != operation)
                    return AnnouncementControlObservation(lives, retained, true); // Never rearm an old/expired/uncertain identity.
                if (!CaptureHeldAnnouncement(lives, hold, lives._outbox.FirstOrDefault(r => r.Value<string>("route") == "announcement")))
                    throw new InvalidOperationException(hold.Receipt.Value<string>("error"));
                if (control == "release")
                {
                    hold.Receipt["status"] = "released"; hold.Receipt["releaseCount"] = 1;
                    hold.Receipt["releasedUtc"] = DateTime.UtcNow.ToString("O");
                    hold.Receipt["releaseMemberIds"] = CurrentAnnouncementMemberIds(lives);
                    journal.SaveNativeOperation(operation, hold.Receipt);
                    lives._nativeAnnouncementDeliveryHold = null; lives._nextPoll = 0;
                }
                return AnnouncementControlObservation(lives, hold.Receipt, false);
            }
            if (control != "arm") throw new InvalidOperationException("Arm this exact announcement control before observing or releasing it.");
            var party = MobileParty.MainParty;
            if (lives._nativeAnnouncementDeliveryHold != null || lives._busy || lives._outbox.Count != 0 || lives._failedOperations.Count != 0
                || party == null || !party.IsActive || party.IsDisbanding || party.LeaderHero != Hero.MainHero
                || Hero.MainHero == null || Hero.MainHero.IsDead || Hero.MainHero.IsChild || Hero.MainHero.IsPrisoner
                || party.Army != null || party.MapEvent != null || party.SiegeEvent != null || party.IsCurrentlyAtSea
                || party.IsTransitionInProgress || Mission.Current != null || !QuietMap())
                throw new InvalidOperationException("Arm only an idle drained exact Current with a free independent land player and no conversation, inquiry or encounter.");
            foreach (string id in new[] { test.Value<string>("heroId"), test.Value<string>("otherHeroId") })
            {
                var hero = ReignActionService.HeroById(id);
                if (hero == null || hero == Hero.MainHero || !hero.IsAlive || !hero.IsActive || hero.IsChild || hero.IsPrisoner
                    || hero.PartyBelongedTo != party || party.MemberRoster.GetTroopCount(hero.CharacterObject) < 1)
                    throw new InvalidOperationException("Both announcement control identities must be actual living free adult main-party NPCs.");
            }
            var members = CurrentAnnouncementMemberIds(lives);
            if (members.Count > 64) throw new InvalidOperationException("This bounded announcement control observes at most 64 actual party NPCs.");
            var receipt = new JObject { ["schema"] = "reign-npc-announcement-transport-control-v1", ["origin"] = "operator_queued_delivery_control",
                ["caseId"] = test["caseId"], ["operationId"] = operation, ["requestHash"] = hash,
                ["status"] = "armed", ["armCount"] = 1, ["releaseCount"] = 0, ["maximumSeconds"] = NativeAnnouncementHoldMaximumSeconds,
                ["armedUtc"] = DateTime.UtcNow.ToString("O"), ["armMemberIds"] = members,
                ["before"] = ObservePartyComposerConservation(lives, test.Value<string>("heroId"), test.Value<string>("otherHeroId")),
                ["consentGranted"] = false, ["providerCalls"] = 0,
                ["cleanup"] = "Release or allow the 180-second monotonic expiry; prove the original outbox drained before time advance or saving. Restore only the enrolled Current for roster-fixture cleanup." };
            journal.SaveNativeOperation(operation, receipt);
            lives._nativeAnnouncementDeliveryHold = new NativeAnnouncementDeliveryHold { Owner = campaign, Epoch = lives._epoch,
                Campaign = lives._campaign, Timeline = lives._timeline, Generation = lives.Generation, SaveName = save, Operation = operation,
                Clock = Stopwatch.StartNew(), Receipt = receipt };
            return AnnouncementControlObservation(lives, receipt, false);
        }
    }
}
