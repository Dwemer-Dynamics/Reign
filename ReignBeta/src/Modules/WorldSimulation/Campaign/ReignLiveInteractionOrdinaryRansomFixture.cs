using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ReignBeta.Diplomacy.World;
using ReignBeta.Persistence.Campaign;
using ReignBeta.Persistence.Integration;
using ReignBeta.Platform.Runtime;
using ReignBeta.Shared.Dialogue;
using ReignBeta.World;
using ReignBeta.WorldSimulation.World;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace ReignBeta.WorldSimulation.Campaign
{
    public static partial class ReignLiveInteractionTestHost
    {
        private static LiveCommandResult ExerciseOrdinaryRansomFixture(JObject command, JObject test, JObject scope, string operation)
        {
            JObject args = test["arguments"] as JObject;
            string stage = args?["stage"]?.Type == JTokenType.String ? args.Value<string>("stage") : "";
            string scenario = args?["scenario"]?.Type == JTokenType.String ? args.Value<string>("scenario") : "";
            bool bulk = scenario == "bulk_paid";
            if (test.Count != 6 || test.Value<string>("phase") != "fixture" || test.Value<string>("kind") != "fixture"
                || args == null || stage is not ("discover" or "run" or "replay")
                || (stage == "discover" ? args.Count != 1 : args.Count != 5
                    || scenario is not ("named_paid" or "bulk_paid" or "named_free")
                    || !OrdinaryRansomFixtureId(args["actorKingdomId"]) || !OrdinaryRansomFixtureId(args["targetKingdomId"])
                    || !(args["captiveIds"] is JArray ids) || ids.Count != (bulk ? 3 : 1)
                    || !ids.All(OrdinaryRansomFixtureId) || ids.Values<string>().Distinct(StringComparer.Ordinal).Count() != ids.Count))
                return LiveCommandResult.Failed("Supply one fixed ordinary ransom fixture and its exact scenario identities.");

            var native = new ReignNativeRansom();
            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
            string save = ActiveSaveName(), point = scope.Value<string>("checkpointSavePointId");
            var owner = ObservePassiveWorldCurrentLoad(command, campaign, native.CampaignId, native.TimelineId, save, point);
            if (!native.OwnsLoadedWorld() || scope.Value<bool?>("recoveryCheckpointVerified") != true
                || owner == null || !JToken.DeepEquals(owner, scope["checkpointLoadOwner"])
                || !NativeSaveHasPoint(save, native.CampaignId, point)
                || !string.Equals(NativeCheckpointHash(save), scope.Value<string>("checkpointSha256"), StringComparison.OrdinalIgnoreCase))
                return LiveCommandResult.Failed("The fixture requires the exact aligned, reloaded recovery point on the enrolled Current.");

            bool EligibleRuler(Kingdom kingdom) => kingdom != null && !kingdom.IsEliminated
                && kingdom != Clan.PlayerClan?.Kingdom && kingdom.Leader?.IsAlive == true && !kingdom.Leader.IsPrisoner;
            bool EligibleHolder(Kingdom kingdom) => EligibleRuler(kingdom) && kingdom.Leader.PartyBelongedTo is { } party
                && party.LeaderHero == kingdom.Leader && party.Party.MapFaction == kingdom && party.MapEvent == null && party.SiegeEvent == null;
            bool EligibleCaptive(Hero hero, Kingdom kingdom) => hero?.IsAlive == true && !hero.IsChild && hero.IsLord
                && hero.Clan?.Kingdom == kingdom && hero != kingdom.Leader && hero != hero.Clan.Leader
                && hero.PartyBelongedTo == null && !hero.IsPrisoner && hero.GovernorOf == null;
            bool HeldFrom(Hero hero, Kingdom origin, Kingdom holder) => hero.IsPrisoner && hero.Clan?.Kingdom == origin
                && hero.PartyBelongedToAsPrisoner?.MapFaction == holder;
            if (stage == "discover")
            {
                var kingdoms = Kingdom.All.Where(EligibleRuler).OrderBy(k => k.StringId, StringComparer.Ordinal).Take(16).ToArray();
                return LiveCommandResult.Completed("Read eligible independent fixture participants.", new JObject
                {
                    ["kingdoms"] = new JArray(kingdoms.Select(k => new JObject
                    {
                        ["kingdomId"] = k.StringId, ["canHold"] = EligibleHolder(k), ["rulerGold"] = k.Leader.Gold,
                        ["captiveIds"] = new JArray(Hero.AllAliveHeroes.Where(h => EligibleCaptive(h, k))
                            .OrderBy(h => h.StringId, StringComparer.Ordinal).Take(12).Select(h => h.StringId))
                    })),
                    ["pairsWithExistingCustody"] = new JArray(kingdoms.Where(EligibleHolder)
                        .SelectMany(holder => kingdoms.Where(origin => origin != holder
                            && Hero.AllAliveHeroes.Any(h => HeldFrom(h, origin, holder)))
                            .Select(origin => new JObject { ["actorKingdomId"] = holder.StringId, ["targetKingdomId"] = origin.StringId })))
                });
            }

            var actor = Kingdom.All.SingleOrDefault(k => k.StringId == args.Value<string>("actorKingdomId"));
            var target = Kingdom.All.SingleOrDefault(k => k.StringId == args.Value<string>("targetKingdomId"));
            if (!EligibleHolder(actor) || !EligibleRuler(target) || actor == target)
                return LiveCommandResult.Failed("The exact two non-player rulers and safe original captor party must be available.");
            var holder = actor.Leader.PartyBelongedTo;
            var holderParty = holder.Party;
            var testCaptives = ((JArray)args["captiveIds"]).Values<string>()
                .Select(id => Hero.FindFirst(h => h.StringId == id)).ToArray();
            if (testCaptives.Any(h => h?.IsAlive != true || h.Clan?.Kingdom != target))
                return LiveCommandResult.Failed("Every requested captive must still be the exact living noble of the target kingdom.");

            var behavior = ReignServices.AI;
            var operations = ReignServices.Agreement;
            string actionId = "d44_" + ReignNativeRansom.Key("ordinary-ransom-fixture", native.CampaignId, native.TimelineId,
                scope.Value<string>("campaignTestRunId") + ":" + operation);
            string binding = new JArray(scenario, actor.StringId, target.StringId, actor.Leader.StringId, target.Leader.StringId,
                holder.StringId, args["captiveIds"].DeepClone()).ToString(Formatting.None);
            string receipt = "ransom_" + NativeRansomWorldAction.Key(native.CampaignId, native.TimelineId, actionId);
            int gold = scenario == "named_free" ? 0 : 11;
            var terms = new JObject { ["gold"] = gold, ["maxPrisoners"] = bulk ? 2 : 1 };
            if (!bulk) terms["prisonerHeroStringId"] = testCaptives[0].StringId;
            var action = new ReignWorldActionRecord
            {
                ActionId = actionId, Type = ReignWorldActionType.DiplomacyRansomPackage, Source = "gauntlet:" + actionId,
                ActorKingdomStringId = actor.StringId, TargetKingdomStringId = target.StringId,
                ActorHeroStringId = "", TargetHeroStringId = bulk ? "" : testCaptives[0].StringId,
                ActorClanStringId = "", TargetClanStringId = "", TargetSettlementStringId = "",
                TermsJson = terms.ToString(Formatting.None), MaxAttempts = 1
            };
            JObject Observe() => new JObject
            {
                ["payerGold"] = target.Leader.Gold, ["recipientGold"] = actor.Leader.Gold,
                ["agreementCount"] = behavior.Agreements.Count(a => a.AgreementId == receipt),
                ["actionCount"] = behavior.Actions.Count(a => a.ActionId == actionId),
                ["captives"] = new JArray(testCaptives.Select(h => new JObject
                {
                    ["heroId"] = h.StringId, ["alive"] = h.IsAlive, ["isPrisoner"] = h.IsPrisoner,
                    ["hasCaptor"] = h.PartyBelongedToAsPrisoner != null,
                    ["sameCaptor"] = h.PartyBelongedToAsPrisoner == holderParty,
                    ["originalRosterCount"] = holderParty.PrisonRoster.GetTroopCount(h.CharacterObject)
                }))
            };
            if (behavior == null || operations == null)
                return LiveCommandResult.Failed("The production action and native operation ledgers must both be available.");
            var saved = operations.NativeOperation(actionId);
            bool replay = stage == "replay";
            if (replay)
            {
                if (saved?.Value<string>("binding") != binding || saved.Value<string>("status") != "completed"
                    || saved.Value<string>("gameInstanceId") == _gameInstanceId || saved.Value<string>("savePointId") == point
                    || ReignDiplomacyExecutor.ReadOrdinaryRansom(action, publish: false)?.ResultCode != "completed")
                    return LiveCommandResult.Failed("Replay requires the exact completed fixture on a freshly reloaded checkpoint containing its original ransom receipt.");
            }
            else
            {
                if (saved != null || behavior.Actions.Any(a => a.ActionId == actionId)
                    || testCaptives.Any(h => !EligibleCaptive(h, target)) || target.Leader.Gold < gold
                    || actor.Leader.Gold > int.MaxValue - gold
                    || (bulk && Hero.AllAliveHeroes.Any(h => HeldFrom(h, target, actor))))
                    return LiveCommandResult.Failed("Use an unused operation, eligible free captives, sufficient gold and an empty matching bulk custody pool.");
                saved = new JObject { ["status"] = "started", ["binding"] = binding, ["gameInstanceId"] = _gameInstanceId, ["savePointId"] = point };
                operations.SaveNativeOperation(actionId, saved);
                foreach (Hero captive in testCaptives) TakePrisonerAction.Apply(holderParty, captive);
                if (testCaptives.Any(h => !h.IsPrisoner || h.PartyBelongedToAsPrisoner != holderParty
                    || holderParty.PrisonRoster.GetTroopCount(h.CharacterObject) != 1))
                    return LiveCommandResult.Failed("Native capture was incomplete. Restore the retained checkpoint before retrying.");
            }

            JObject before = Observe();
            // The scenario verifies the ordinary native settlement step after approval.
            // The fixture does not create a Government decision or enlist the action queue.
            var result = replay ? ReignDiplomacyExecutor.Execute(action)
                : ReignActionValidator.Validate(action, out string invalid)
                    ? ReignDiplomacyExecutor.RansomPackage(actor, target, action)
                    : ReignActionResult.ValidationFailed(invalid);
            JObject after = Observe();
            bool hasAttempt = native.Journal.TryFindWorldAction(native.CampaignId, native.TimelineId, actionId, out var attempt);
            var captivesAfter = (JArray)after["captives"];
            string[] released = captivesAfter.Where(row => row.Value<bool>("alive") && !row.Value<bool>("isPrisoner")
                && !row.Value<bool>("hasCaptor") && row.Value<int>("originalRosterCount") == 0)
                .Select(row => row.Value<string>("heroId")).ToArray();
            bool correctCustody = released.Length == (bulk ? 2 : 1) && captivesAfter.Where(row => !released.Contains(row.Value<string>("heroId")))
                .All(row => row.Value<bool>("alive") && row.Value<bool>("isPrisoner")
                    && row.Value<bool>("sameCaptor") && row.Value<int>("originalRosterCount") == 1);
            bool verified = result?.Success == true && result.Completed && result.ResultCode == "completed"
                && hasAttempt && attempt.IsVerified() && attempt.WorldAction?.ActionId == actionId
                && attempt.PublicationId == receipt && after.Value<int>("agreementCount") == 1
                && attempt.Releases.Select(r => r.HeroId).OrderBy(id => id).SequenceEqual(released.OrderBy(id => id))
                && attempt.Payment?.Amount == gold && attempt.Payment.Invoked == (gold > 0) && correctCustody
                && after.Value<int>("actionCount") == 0
                && (replay ? JToken.DeepEquals(before, after) && JToken.DeepEquals(saved["after"], after)
                    && saved.Value<string>("executionSnapshot") == action.ExecutionSnapshotJson
                    : before.Value<int>("agreementCount") == 0
                        && before.Value<int>("payerGold") - after.Value<int>("payerGold") == gold
                        && after.Value<int>("recipientGold") - before.Value<int>("recipientGold") == gold);
            if (verified && !replay)
            {
                saved["status"] = "completed";
                saved["after"] = after.DeepClone();
                saved["executionSnapshot"] = action.ExecutionSnapshotJson;
                operations.SaveNativeOperation(actionId, saved);
            }
            var evidence = new JObject
            {
                ["schema"] = "reign-native-ordinary-ransom-fixture-v1", ["stage"] = stage, ["scenario"] = scenario,
                ["gameInstanceId"] = _gameInstanceId, ["savePointId"] = point, ["actionId"] = actionId,
                ["receiptId"] = receipt, ["expectedGold"] = gold, ["releasedHeroIds"] = new JArray(released),
                ["before"] = before, ["after"] = after, ["verified"] = verified, ["result"] = result?.ResultCode,
                ["journal"] = hasAttempt ? JObject.FromObject(attempt) : null
            };
            return verified ? LiveCommandResult.Completed("Verified the ordinary ransom's exact native effects.", evidence)
                : LiveCommandResult.Failed("The exact custody, gold or publication did not verify. Restore the retained checkpoint before retrying.", evidence);
        }

        private static bool OrdinaryRansomFixtureId(JToken token) => token?.Type == JTokenType.String
            && token.Value<string>() is { Length: >= 1 and <= 128 } id
            && id.All(ch => char.IsLetterOrDigit(ch) && ch <= 127 || ch is '_' or '-');
    }
}
