using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ArenaOverhaul.TeamTournament;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using Reign.Client.Persistence.Save;
using Reign.Client.Platform.Integration;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Reputation.Campaign
{
    public sealed class ReignCombatReputationCampaignBehavior : CampaignBehaviorBase
    {
        private sealed class SideCommandSnapshot
        {
            public string CommanderId = string.Empty;
            [JsonIgnore] public Hero Commander;
            public bool HasArmy;
            public List<string> WitnessIds = new List<string>();
            [JsonIgnore] public List<Hero> WitnessHeroes = new List<Hero>();
            public Dictionary<string, int> OpeningParties;
            public Dictionary<string, int> Reinforcements = new Dictionary<string, int>(StringComparer.Ordinal);
            public Dictionary<string, string> PartyRealms = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class BattleCommandSnapshot
        {
            public string SourceKey = string.Empty;
            public SideCommandSnapshot Attacker = new SideCommandSnapshot();
            public SideCommandSnapshot Defender = new SideCommandSnapshot();
            public string HostSettlement = string.Empty;
            public string HostKingdom = string.Empty;
            public string HostClan = string.Empty;
            public float X;
            public float Y;
        }

        private sealed class SiegeCommandSnapshot
        {
            public string SourceKey = string.Empty;
            public string SettlementId = string.Empty;
            public string OriginalOwnerKingdomId = string.Empty;
            public double? NativeStartDay;
            public List<string> ClosingDefenderIds;
            public string ClosingGovernorId;
            public ReignSiegeOutcomeReceipt Outcome = new ReignSiegeOutcomeReceipt();
            [JsonIgnore] public SiegeEvent NativeEvent;
            [JsonIgnore] public List<Hero> ClosingDefenders;
            [JsonIgnore] public Hero ClosingGovernor;
        }

        private readonly Dictionary<string, BattleCommandSnapshot> _battles = new Dictionary<string, BattleCommandSnapshot>(StringComparer.Ordinal);
        private readonly Dictionary<string, SiegeCommandSnapshot> _sieges =
            new Dictionary<string, SiegeCommandSnapshot>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _closedSieges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _persistedState = string.Empty;
        private List<string> _persistedStateChunks = new List<string>();
        private static bool _joinRecorded;
        private static readonly System.Reflection.FieldInfo NativeResultsApplied =
            AccessTools.Field(typeof(MapEvent), "_mapEventResultsApplied");

        public override void RegisterEvents()
        {
            if (!_joinRecorded)
            {
                try
                {
                    var addParty = AccessTools.Method(typeof(MapEventSide), "AddPartyInternal", new[] { typeof(PartyBase) })
                        ?? throw new MissingMethodException("MapEventSide.AddPartyInternal(PartyBase)");
                    new Harmony("com.bannerlordreign.battle-reputation").Patch(addParty,
                        postfix: new HarmonyMethod(typeof(ReignCombatReputationCampaignBehavior), nameof(OnPartyJoinedBattle)));
                    _joinRecorded = true;
                }
                catch (Exception error) { ReignLog.Exception("Field battle party enrollment binding", error); }
            }
            CampaignEvents.MapEventStarted.AddNonSerializedListener(this, OnMapEventStarted);
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this, OnMapEventEnded);
            CampaignEvents.TournamentFinished.AddNonSerializedListener(this, OnTournamentFinished);
            CampaignEvents.OnSiegeEventStartedEvent.AddNonSerializedListener(this, OnSiegeStarted);
            CampaignEvents.OnSiegeEventEndedEvent.AddNonSerializedListener(this, OnSiegeEnded);
            CampaignEvents.SiegeCompletedEvent.AddNonSerializedListener(this, OnSiegeCompleted);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, OnHourlyTick);
        }

        public override void SyncData(IDataStore dataStore)
        {
            if (dataStore.IsSaving)
            {
                _persistedState = JsonConvert.SerializeObject(new
                {
                    battles = _battles.Values,
                    sieges = _sieges.Values
                });
                _persistedStateChunks = ReignSavePayloadCodec.Encode(_persistedState);
                _persistedState = string.Empty;
            }
            dataStore.SyncData("_reign_combatReputationState", ref _persistedState);
            dataStore.SyncData("_reign_combatReputationStateChunks", ref _persistedStateChunks);
            if (dataStore.IsLoading)
            {
                try
                {
                    if (_persistedStateChunks != null && _persistedStateChunks.Count > 0)
                        _persistedState = ReignSavePayloadCodec.Decode(_persistedStateChunks);
                }
                catch
                {
                    _persistedState = string.Empty;
                }
                RestoreState();
            }
        }

        private void RestoreState()
        {
            _battles.Clear();
            _sieges.Clear();
            _closedSieges.Clear();
            if (string.IsNullOrWhiteSpace(_persistedState)) return;
            try
            {
                JObject root = JObject.Parse(_persistedState);
                foreach (var item in root["battles"]?.ToObject<List<BattleCommandSnapshot>>() ?? new List<BattleCommandSnapshot>())
                    if (item?.Attacker != null && item.Defender != null && !string.IsNullOrEmpty(item.SourceKey))
                        _battles[item.SourceKey] = item;
                foreach (SiegeCommandSnapshot item in root["sieges"]?.ToObject<List<SiegeCommandSnapshot>>() ?? new List<SiegeCommandSnapshot>())
                {
                    if (string.IsNullOrWhiteSpace(item?.SettlementId)) continue;
                    if (item.Outcome == null) item.Outcome = new ReignSiegeOutcomeReceipt();
                    _sieges[item.SettlementId] = item;
                    if (item.Outcome.ClosedAtDay.HasValue) _closedSieges.Add(item.SettlementId);
                }
            }
            catch
            {
                _persistedState = string.Empty;
            }
        }

        private void OnMapEventStarted(MapEvent mapEvent, PartyBase attacker, PartyBase defender)
        {
            if (mapEvent == null || !mapEvent.IsFieldBattle) return;
            var receipt = ReignServices.WorldHistory?.BattleReceiptFor(mapEvent);
            if (receipt == null || receipt.Id.Length == 0 || receipt.CommandsCompleted) return;
            string source = "combat_v2_" + receipt.Id;
            if (_battles.ContainsKey(source)) return;
            _battles[source] = new BattleCommandSnapshot
            {
                SourceKey = source,
                Attacker = CaptureCommand(mapEvent.AttackerSide, true),
                Defender = CaptureCommand(mapEvent.DefenderSide, true),
                HostSettlement = mapEvent.MapEventSettlement?.StringId ?? string.Empty,
                HostKingdom = mapEvent.MapEventSettlement?.OwnerClan?.Kingdom?.StringId ?? string.Empty,
                HostClan = mapEvent.MapEventSettlement?.OwnerClan?.StringId ?? string.Empty,
                X = mapEvent.Position.X,
                Y = mapEvent.Position.Y
            };
        }

        private static void OnPartyJoinedBattle(MapEventSide __instance, PartyBase __0)
        {
            try
            {
                var mapEvent = __instance?.MapEvent;
                var service = TaleWorlds.CampaignSystem.Campaign.Current?.GetCampaignBehavior<ReignCombatReputationCampaignBehavior>();
                if (service == null || mapEvent?.IsFieldBattle != true || __0 == null) return;
                var receipt = ReignServices.WorldHistory?.BattleReceiptFor(mapEvent);
                if (receipt == null || !service._battles.TryGetValue("combat_v2_" + receipt.Id, out var battle)) return;
                var side = __instance == mapEvent.AttackerSide ? battle.Attacker : battle.Defender;
                if (side.OpeningParties == null || side.OpeningParties.ContainsKey(__0.Id) || side.Reinforcements.ContainsKey(__0.Id)) return;
                var party = __instance.Parties.FirstOrDefault(entry => entry?.Party == __0);
                if (party != null)
                {
                    side.Reinforcements.Add(__0.Id, party.HealthyManCountAtStart);
                    side.PartyRealms[__0.Id] = PartyRealm(__0);
                }
            }
            catch (Exception error) { ReignLog.Exception("Reputation battle party enrollment", error); }
        }

        private static SideCommandSnapshot CaptureCommand(MapEventSide side, bool atStart = false)
        {
            SideCommandSnapshot result = new SideCommandSnapshot();
            if (side == null) return result;
            Army commandingArmy = side.LeaderParty?.MobileParty?.Army;
            result.HasArmy = commandingArmy != null;
            Hero commander = commandingArmy?.ArmyOwner ?? side.LeaderParty?.LeaderHero;
            result.CommanderId = commander?.StringId ?? string.Empty;
            result.Commander = commander;
            result.WitnessHeroes = SideWitnessHeroes(side).Take(25).ToList();
            result.WitnessIds = result.WitnessHeroes.Select(person => person.StringId).ToList();
            if (atStart)
            {
                result.OpeningParties = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var entry in side.Parties.Where(entry => entry?.Party != null))
                {
                    result.OpeningParties[entry.Party.Id] = entry.HealthyManCountAtStart;
                    result.PartyRealms[entry.Party.Id] = PartyRealm(entry.Party);
                }
            }
            return result;
        }

        private static int MeasureFieldSide(SideCommandSnapshot snapshot, MapEventSide side)
        {
            if (snapshot.OpeningParties == null || side == null || !_joinRecorded) return 0;
            if (snapshot.OpeningParties.Values.Any(count => count < 0)) return 0;
            long total = snapshot.OpeningParties.Values.Sum(count => (long)count);
            var observedReinforcements = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in side.Parties.Where(entry => entry?.Party != null)
                .GroupBy(entry => entry.Party.Id, StringComparer.Ordinal))
            {
                var entry = group.First();
                if (snapshot.OpeningParties.ContainsKey(group.Key)) continue;
                observedReinforcements.Add(group.Key);
                if (!ConfirmedBattleParticipant(entry)) continue;
                if (!snapshot.Reinforcements.TryGetValue(group.Key, out int count) || count < 0) return 0;
                total += count;
            }
            if (snapshot.Reinforcements.Keys.Any(id => !observedReinforcements.Contains(id))) return 0;
            return total > 0 && total <= int.MaxValue ? (int)total : 0;
        }

        private static bool ConfirmedBattleParticipant(MapEventParty entry) =>
            entry != null && (entry.ParticipatingTroopCount > 0 || entry.ContributionToBattle > 1);

        private static string PartyRealm(PartyBase party) =>
            (party.MapFaction as Kingdom ?? party.LeaderHero?.Clan?.Kingdom)?.StringId ?? string.Empty;

        private static IEnumerable<string> SurvivingSoldierGroups(MapEventSide side, SideCommandSnapshot snapshot, bool canReport)
        {
            if (side == null || !canReport) yield break;
            foreach (var entry in side.Parties)
            {
                var party = entry?.Party;
                if (party?.MobileParty?.IsActive != true || !ConfirmedBattleParticipant(entry)
                    || !party.MemberRoster.GetTroopRoster().Any(troop => troop.Character != null && !troop.Character.IsHero
                        && troop.Number > troop.WoundedNumber)) continue;
                if (snapshot.PartyRealms.TryGetValue(party.Id, out string realm)) yield return realm;
            }
        }

        private static IEnumerable<Hero> SideWitnessHeroes(MapEventSide side, SideCommandSnapshot entered = null)
        {
            if (side == null) return Enumerable.Empty<Hero>();
            var parties = entered == null ? side.Parties.AsEnumerable()
                : side.Parties.Where(entry => entry?.Party != null && entered.Reinforcements.ContainsKey(entry.Party.Id)
                    && ConfirmedBattleParticipant(entry));
            var leaders = parties.Select(entry => entry?.Party?.LeaderHero);
            var members = parties.Where(entry => entry?.Party?.MemberRoster != null)
                .SelectMany(entry => entry.Party.MemberRoster.GetTroopRoster()).Select(troop => troop.Character?.HeroObject);
            return leaders.Concat(members).Where(person => person?.IsAlive == true).Distinct();
        }

        private void OnMapEventEnded(MapEvent mapEvent)
        {
            if (mapEvent == null || !mapEvent.IsFieldBattle) return;
            var receipt = ReignServices.WorldHistory?.BattleReceiptFor(mapEvent);
            if (receipt == null || receipt.Id.Length == 0 || receipt.CommandsCompleted) return;
            string source = "combat_v2_" + receipt.Id;
            if (!_battles.TryGetValue(source, out BattleCommandSnapshot snapshot))
            {
                snapshot = new BattleCommandSnapshot
                {
                    SourceKey = source,
                    Attacker = CaptureCommand(mapEvent.AttackerSide),
                    Defender = CaptureCommand(mapEvent.DefenderSide)
                };
            }
            bool decided = mapEvent.AttackerSide != null && mapEvent.DefenderSide != null
                && (mapEvent.WinningSide == mapEvent.AttackerSide.MissionSide || mapEvent.WinningSide == mapEvent.DefenderSide.MissionSide);
            if (decided)
            {
                var admitted = new HashSet<string>(snapshot.Attacker.WitnessIds.Concat(snapshot.Defender.WitnessIds), StringComparer.Ordinal);
                foreach (Hero participant in SideWitnessHeroes(mapEvent.AttackerSide, snapshot.Attacker)
                    .Concat(SideWitnessHeroes(mapEvent.DefenderSide, snapshot.Defender)))
                    admitted.Add(participant.StringId);
                Hero[] audience = snapshot.Attacker.WitnessHeroes.Concat(snapshot.Defender.WitnessHeroes)
                    .Concat(SideWitnessHeroes(mapEvent.AttackerSide)).Concat(SideWitnessHeroes(mapEvent.DefenderSide))
                    .Where(hero => hero.IsAlive && admitted.Contains(hero.StringId)).Distinct().ToArray();
                int attacker = MeasureFieldSide(snapshot.Attacker, mapEvent.AttackerSide);
                int defender = MeasureFieldSide(snapshot.Defender, mapEvent.DefenderSide);
                bool attackerWon = mapEvent.WinningSide == mapEvent.AttackerSide.MissionSide;
                bool capturesSettled = NativeResultsApplied?.GetValue(mapEvent) is bool applied && applied;
                var soldierGroups = SurvivingSoldierGroups(mapEvent.AttackerSide, snapshot.Attacker, attackerWon || capturesSettled)
                    .Concat(SurvivingSoldierGroups(mapEvent.DefenderSide, snapshot.Defender, !attackerWon || capturesSettled))
                    .Distinct(StringComparer.Ordinal).ToArray();
                ProcessBattleSide(source, "attacker", snapshot.Attacker,
                    attackerWon, audience, BattleEvidence(snapshot, attacker, defender, attackerWon, soldierGroups));
                ProcessBattleSide(source, "defender", snapshot.Defender,
                    !attackerWon, audience, BattleEvidence(snapshot, defender, attacker, !attackerWon, soldierGroups));
            }
            receipt.CommandsCompleted = true;
            _battles.Remove(source);
        }

        private static JObject BattleEvidence(BattleCommandSnapshot battle, int own, int opposition, bool won, string[] soldierGroups) =>
            new JObject
            {
                ["nativeWitnessNews"] = new JObject
                {
                    ["schema"] = Reign.Core.Contracts.Relationships.ReignWitnessOutcomeRules.NativeNewsSchema,
                    ["kind"] = "field_battle", ["event"] = battle.SourceKey,
                    ["own"] = own, ["opposition"] = opposition, ["won"] = won,
                    ["settlement"] = battle.HostSettlement, ["realm"] = battle.HostKingdom,
                    ["clan"] = battle.HostClan, ["x"] = battle.X, ["y"] = battle.Y,
                    ["survivors"] = soldierGroups.Length > 0,
                    ["realms"] = new JArray(soldierGroups.Where(realm => realm.Length != 0).OrderBy(realm => realm, StringComparer.Ordinal).Take(8))
                }
            };

        private void ProcessBattleSide(string source, string side, SideCommandSnapshot command,
            bool won, Hero[] audience, JObject evidence)
        {
            if (command == null || string.IsNullOrWhiteSpace(command.CommanderId)) return;
            Hero hero = command.Commander ?? audience.FirstOrDefault(person => person.StringId == command.CommanderId)
                ?? FindHero(command.CommanderId);
            if (hero == null) return;
            source += "|" + side + "|" + hero.StringId;
            if (command.HasArmy)
            {
                Record(won ? "tactician" : "failed_tactician", hero, "commander",
                    source + "|army",
                    won ? hero.Name + " commanded an army to victory." : hero.Name + " commanded an army in defeat.", audience, evidence);
            }
            else
            {
                Record(won ? "strong_captain" : "weak_captain", hero, "commander",
                    source + "|captain",
                    won ? hero.Name + " led a war party to victory." : hero.Name + " led a war party in defeat.", audience, evidence);
            }
        }

        private void OnHourlyTick()
        {
            if (ReignCampaignInitializationGate.IsPending) return;
            if (_closedSieges.Count > 0)
            {
                double day = CampaignTime.Now.ToDays;
                foreach (string id in _closedSieges.ToArray())
                    if (_sieges.TryGetValue(id, out var completed) && completed.Outcome.Expired(day))
                    {
                        _sieges.Remove(id);
                        _closedSieges.Remove(id);
                    }
            }
        }

        private void OnTournamentFinished(CharacterObject winner,
            TaleWorlds.Library.MBReadOnlyList<CharacterObject> participants, Town town, ItemObject prize)
        {
            Hero winnerHero = winner?.HeroObject;
            TeamTournamentOutcome teamOutcome = TeamTournamentOutcome.ForFinishedEvent(participants);
            HashSet<Hero> winningHeroes = new HashSet<Hero>(teamOutcome?.WinningTeam.Where(x => x?.HeroObject != null).Select(x => x.HeroObject)
                ?? Enumerable.Empty<Hero>());
            if (winnerHero != null) winningHeroes.Add(winnerHero);
            string source = "tournament_" + (town?.StringId ?? "unknown") + "_" + CurrentDay().ToString("0.0000");
            string[] names = winningHeroes.OrderBy(hero => hero.StringId, StringComparer.Ordinal)
                .Select(hero => hero.Name.ToString()).ToArray();
            string result = teamOutcome != null && names.Length > 1
                ? string.Join(", ", names) + " won a tournament at " + town?.Name + " as teammates."
                : string.Empty;
            JObject news = town == null ? null : new JObject
            {
                ["nativeWitnessNews"] = new JObject
                {
                    ["schema"] = Reign.Core.Contracts.Relationships.ReignWitnessOutcomeRules.NativeNewsSchema,
                    ["kind"] = "tournament", ["event"] = source, ["settlement"] = town.StringId,
                    ["realm"] = town.Settlement.OwnerClan?.Kingdom?.StringId ?? string.Empty,
                    ["clan"] = town.Settlement.OwnerClan?.StringId ?? string.Empty,
                    ["summary"] = result
                }
            };
            foreach (Hero victor in winningHeroes)
                Record("champion_of_the_pit", victor, victor == winnerHero ? "winner" : "winning teammate", source + "|" + victor.StringId,
                    victor.Name + " won the tournament at " + (town?.Name?.ToString() ?? "an arena") + (teamOutcome == null ? "." : " with their team."),
                    participants?.Select(character => character?.HeroObject) ?? Enumerable.Empty<Hero>(), news);
            List<Hero> heroes = (participants ?? new TaleWorlds.Library.MBReadOnlyList<CharacterObject>(new List<CharacterObject>()))
                .Where(x => x?.HeroObject != null).Select(x => x.HeroObject).Distinct().ToList();
            if (!heroes.Contains(Hero.MainHero)) return;
            foreach (Hero loser in heroes.Where(x => !winningHeroes.Contains(x)))
                CounterOnly(loser, source + "|" + loser.StringId + "|loss",
                    loser.Name + " failed to win a tournament in which the player also competed.",
                    "champion_of_the_pit");
        }

        private void OnSiegeStarted(SiegeEvent siege)
        {
            Settlement settlement = siege?.BesiegedSettlement;
            if (settlement == null) return;
            if (_sieges.TryGetValue(settlement.StringId, out var existing)
                && (ReferenceEquals(existing.NativeEvent, siege) || (existing.NativeEvent == null
                    && !existing.Outcome.ClosedAtDay.HasValue && existing.NativeStartDay == siege.SiegeStartTime.ToDays)))
            {
                existing.NativeEvent = siege;
                return;
            }
            BeginSiege(settlement, siege);
        }

        private SiegeCommandSnapshot BeginSiege(Settlement settlement, SiegeEvent siege)
        {
            var snapshot = new SiegeCommandSnapshot
            {
                SourceKey = "siege_" + settlement.StringId + "_" + Guid.NewGuid().ToString("N"),
                SettlementId = settlement.StringId,
                NativeEvent = siege,
                NativeStartDay = siege?.SiegeStartTime.ToDays,
                OriginalOwnerKingdomId = settlement.MapFaction?.StringId ?? string.Empty
            };
            _closedSieges.Remove(settlement.StringId);
            _sieges[settlement.StringId] = snapshot;
            return snapshot;
        }

        private void OnSiegeEnded(SiegeEvent siege)
        {
            Settlement settlement = siege?.BesiegedSettlement;
            if (settlement == null || ReignCampaignInitializationGate.IsPending) return;
            if (!_sieges.TryGetValue(settlement.StringId, out var snapshot))
                snapshot = BeginSiege(settlement, siege);
            if (snapshot.NativeEvent != null && !ReferenceEquals(snapshot.NativeEvent, siege)) return;
            if (!snapshot.Outcome.Recorded) CaptureClosingDefenders(snapshot, settlement);
            snapshot.Outcome.Close(CampaignTime.Now.ToDays);
            _closedSieges.Add(settlement.StringId);
        }

        private static void CaptureClosingDefenders(SiegeCommandSnapshot snapshot, Settlement settlement)
        {
            if (snapshot.ClosingDefenderIds != null) return;
            string faction = snapshot.OriginalOwnerKingdomId;
            snapshot.ClosingDefenders = settlement.Parties
                .Where(party => !string.IsNullOrEmpty(faction) && party?.MapFaction?.StringId == faction
                    && party.LeaderHero?.IsLord == true)
                .Select(party => party.LeaderHero).Distinct().ToList();
            snapshot.ClosingDefenderIds = snapshot.ClosingDefenders.Select(hero => hero.StringId).ToList();
            Hero governor = settlement.Town?.Governor;
            snapshot.ClosingGovernor = governor != null && !string.IsNullOrEmpty(faction) && governor.MapFaction?.StringId == faction
                ? governor : null;
            snapshot.ClosingGovernorId = snapshot.ClosingGovernor?.StringId;
        }

        private void OnSiegeCompleted(Settlement settlement, MobileParty attackingParty, bool won, MapEvent.BattleTypes battleType)
        {
            Hero attacker = attackingParty?.LeaderHero;
            if (settlement == null || attacker == null || ReignCampaignInitializationGate.IsPending) return;
            if (!_sieges.TryGetValue(settlement.StringId, out var snapshot))
            {
                snapshot = BeginSiege(settlement, settlement.SiegeEvent);
                if (won && snapshot.OriginalOwnerKingdomId == attacker.MapFaction?.StringId)
                    snapshot.OriginalOwnerKingdomId = string.Empty;
            }
            snapshot.Outcome.Complete(CampaignTime.Now.ToDays, won, captured =>
            {
                CaptureClosingDefenders(snapshot, settlement);
                var defenders = snapshot.ClosingDefenders ?? snapshot.ClosingDefenderIds
                    .Select(FindHero).Where(hero => hero != null).ToList();
                Hero governor = snapshot.ClosingGovernor ?? FindHero(snapshot.ClosingGovernorId);
                var witnesses = defenders.Concat(new[] { attacker, governor }).ToArray();
                Record(captured ? "siege_commander" : "inept_besieger", attacker, "commander",
                    snapshot.SourceKey + "|besieger",
                    captured ? attacker.Name + " brought the siege of " + settlement.Name + " to victory."
                        : attacker.Name + " failed to take " + settlement.Name + " before the siege ended.", witnesses);
                foreach (Hero defender in defenders)
                {
                    if (captured)
                        CounterOnly(defender, snapshot.SourceKey + "|defender_loss|" + defender.StringId,
                            defender.Name + " failed to break the siege of " + settlement.Name + ".", "siege_breaker");
                    else
                        Record("siege_breaker", defender, "defender", snapshot.SourceKey + "|defender|" + defender.StringId,
                            defender.Name + " stood among the commanders who broke the siege of " + settlement.Name + ".", witnesses);
                }
            });
            if (snapshot.Outcome.ClosedAtDay.HasValue) _closedSieges.Add(settlement.StringId);
        }

        private static Hero FindHero(string id)
        {
            return string.IsNullOrWhiteSpace(id) ? null
                : Hero.FindFirst(x => string.Equals(x.StringId, id, StringComparison.OrdinalIgnoreCase));
        }

        private static float CurrentDay()
        {
            return (float)CampaignTime.Now.ToDays;
        }

        private static void Record(string archetype, Hero subject, string role, string source, string summary, IEnumerable<Hero> audience = null, JObject evidence = null)
        {
            ReignServices.WorldHistory?.RecordSocialOutcome(archetype, subject, role, source, summary, evidence, witnessHeroes: audience);
        }

        private static void CounterOnly(Hero subject, string source, string summary, params string[] tagIds)
        {
            ReignServices.WorldHistory?.RecordSocialOutcome(string.Empty, subject, "subject", source,
                summary, null, new JArray(tagIds));
        }
    }
}
