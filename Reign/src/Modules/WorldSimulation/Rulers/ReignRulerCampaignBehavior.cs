using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Reign.Shared.Rulers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;
using Reign.Client.Characters.Campaign;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Persistence.Save;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using Reign.Client.Rebellion.Campaign;
using Reign.Client.WorldSimulation.News;

namespace Reign.Client.WorldSimulation.Rulers
{
    public sealed partial class ReignRulerCampaignBehavior : CampaignBehaviorBase
    {
        public static ReignRulerCampaignBehavior Instance => ReignServices.Ruler;
        internal RulerState State = new RulerState();
        private List<string> _chunks = new List<string>();
        private List<JObject> _relationOutbox = new List<JObject>();
        private bool _networkBusy, _presenting, _initialized;
        private double _tick;
        private int _epoch;
        internal bool ApplyingNative;
        // One-use fixture controls prepared by the test harness and consumed by product judgment/capture logic.
        internal readonly System.Collections.Generic.Dictionary<string, JObject> _captureControls = new System.Collections.Generic.Dictionary<string, JObject>();
        internal readonly System.Collections.Generic.Dictionary<string, JObject> _judgmentControls = new System.Collections.Generic.Dictionary<string, JObject>();
        private bool TryConsumeJudgmentDraw(RulerJudgment judgment, out double draw) => ReignTestHarness.Current.TryConsumeRulerJudgmentDraw(this, judgment, out draw);
        internal bool TryConsumeCaptureRoll(Hero hero, out double roll) => ReignTestHarness.Current.TryConsumeRulerCaptureRoll(this, hero, out roll);
        internal static bool Enabled(string feature) => ReignRulerClient.RulerOptionsConfirmed && ReignRulerClient.RulerOptions.Enabled(feature);
        internal static Hero HeroById(string id) => Hero.AllAliveHeroes.FirstOrDefault(h => h.StringId == id) ?? Hero.DeadOrDisabledHeroes.FirstOrDefault(h => h.StringId == id);
        internal static Kingdom Realm(string id) => Kingdom.All.FirstOrDefault(k => k.StringId == id);
        internal static Clan ClanById(string id) => Clan.All.FirstOrDefault(c => c.StringId == id);
        internal static Settlement Holding(string id) => Settlement.All.FirstOrDefault(s => s.StringId == id);
        internal static bool Sovereign(Hero hero) => hero != null && hero.IsAlive && hero.Clan?.Kingdom?.Leader == hero;
        internal static double Day => CampaignTime.Now.ToDays;
        public override void RegisterEvents()
        {
            ReignServices.Ruler = this;
            CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, OnSession);
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, Hourly);
            CampaignEvents.WarDeclared.AddNonSerializedListener(this, WarDeclared);
            CampaignEvents.MakePeace.AddNonSerializedListener(this, PeaceMade);
            CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(this, OwnerChanged);
            CampaignEvents.HeroPrisonerTaken.AddNonSerializedListener(this, PrisonerTaken);
            CampaignEvents.HeroPrisonerReleased.AddNonSerializedListener(this, PrisonerReleased);
            CampaignEvents.AiHourlyTickEvent.AddNonSerializedListener(this, PreferRulerHandover);
            CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, HeroKilled);
            CampaignEvents.HeroRelationChanged.AddNonSerializedListener(this, NativeExecutionRelationChanged);
        }
        public override void SyncData(IDataStore dataStore)
        {
            if (dataStore.IsSaving) _chunks = ReignSavePayloadCodec.Encode(JsonConvert.SerializeObject(new { state = State, relations = _relationOutbox }));
            dataStore.SyncData("ReignRulerSystemV1", ref _chunks);
            if (!dataStore.IsLoading) return;
            _captureControls.Clear();
            _handoverParties.Clear();
            _nextHandoverParties.Clear();
            _epoch++; _initialized = _networkBusy = _presenting = false; _tick = 0;
            if (_chunks == null || _chunks.Count == 0) { State = new RulerState(); return; }
            var saved = JObject.Parse(ReignSavePayloadCodec.Decode(_chunks));
            State = saved["state"]?.ToObject<RulerState>() ?? new RulerState();
            if (State.Version != 1) throw new InvalidOperationException("Unsupported ruler save format.");
            foreach (var judgment in State.Judgments) ReignRulerPolicy.RestoreDecisionCustodyClock(judgment);
            _relationOutbox = saved["relations"]?.ToObject<List<JObject>>() ?? new List<JObject>();
        }
        private void OnSession(CampaignGameStarter starter)
        {
            starter.AddPlayerLine("reign_ruler_handover", "hero_main_options", "close_window", "I have captured an enemy ruler. I place their fate in your hands.",
                () => Enabled(RulerOptions.Judgments) && Hero.OneToOneConversationHero == Clan.PlayerClan?.Kingdom?.Leader
                    && Hero.OneToOneConversationHero != Hero.MainHero && HeldPlayerRuler() != null,
                () => HandOver(HeldPlayerRuler(), Hero.OneToOneConversationHero));
            starter.AddPlayerLine("reign_ruler_judgment", "hero_main_options", "close_window", "I will decide your fate as a captive ruler.",
                () => State.Judgments.Any(j => j.PrisonerId == Hero.OneToOneConversationHero?.StringId && j.VictorId == Hero.MainHero?.StringId && ReignRulerPolicy.DecisionDue(j, Day)),
                () => _presenting = false);
        }
        internal void OptionsChanged()
        {
            foreach (var j in State.Judgments.Where(j => j.Stage != RulerJudgmentStage.Completed && j.Stage != RulerJudgmentStage.Cancelled && j.Stage != RulerJudgmentStage.Applying))
                if (!Enabled(RulerOptions.Judgments) || (j.CivilWar && !Enabled(RulerOptions.CivilWars)))
                    ReignRulerPolicy.Cancel(j, "feature_disabled");
            if (Enabled(RulerOptions.Mortality) && NativeCampaign.Current != null) CampaignOptions.IsLifeDeathCycleDisabled = false;
        }
        internal void ApplicationTick(float dt)
        {
            _tick += Math.Max(0, dt);
            if (_tick < 5 || NativeCampaign.Current == null || Hero.MainHero == null || ReignCampaignInitializationGate.IsPending || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress) return;
            _tick = 0;
            ReignServices.CourtWorld?.OfferPlayerCapitalChoice();
            if (!ReignRulerClient.RulerOptionsConfirmed) return;
            OptionsChanged();
            if (!_initialized) { InitializeWorld(); _initialized = true; }
            ReconcileHostileRulerCustody();
            _nextHandoverParties.Clear();
            if (_relationOutbox.Count > 0 && !_networkBusy) SendRelations(_relationOutbox[0]);
            foreach (var j in State.Judgments.ToList())
            {
                if (j.Stage == RulerJudgmentStage.Completed || j.Stage == RulerJudgmentStage.Cancelled) continue;
                ReignRulerPolicy.EnsureSentenceDeadline(j, Day);
                var victorRealm = Realm(j.VictorKingdomId);
                var authority = victorRealm?.Leader;
                if (j.Stage == RulerJudgmentStage.AwaitingDecision && authority?.IsAlive == true)
                    ReignRulerPolicy.SetDecisionAuthority(j, authority.StringId);
                Hero prisoner = HeroById(j.PrisonerId);
                if (prisoner == null) { j.Failure = "Prisoner identity is unavailable."; continue; }
                var holder = prisoner.PartyBelongedToAsPrisoner;
                if (!j.NativeDeathObserved && !j.NativeExecutionRequested && (!prisoner.IsAlive || !prisoner.IsPrisoner || holder?.MapFaction != victorRealm))
                { CancelForLostCustody(j, prisoner.IsAlive, "cancelled"); continue; }
                if (j.Stage == RulerJudgmentStage.AwaitingAuthority)
                {
                    if (!HandoverWarActive(j))
                    { ReignRulerPolicy.Cancel(j, "war_ended_before_handover", Day); continue; }
                    if (Realm(j.DefeatedKingdomId)?.Leader != prisoner)
                    { ReignRulerPolicy.Cancel(j, "prisoner_no_longer_sovereign", Day); continue; }
                    if (!IsSovereignCustody(holder, victorRealm))
                    {
                        AdvanceRulerHandover(j, prisoner, holder, victorRealm);
                        continue;
                    }
                    StartSovereignCustody(j, authority);
                }
                if (j.Stage == RulerJudgmentStage.AwaitingDecision && !j.DecisionCustodyConfirmed
                    && (j.DefeatedLord || IsSovereignCustody(holder, victorRealm) && JudgmentRealmsAtWar(j)))
                    ReignRulerPolicy.EnsureCaptureDay(j, Day);
                if (ReignRulerPolicy.DecisionDue(j, Day) && !_networkBusy && HeldForJudgment(j))
                {
                    if (HeroById(j.VictorId) == Hero.MainHero) { if (!_presenting) PrepareDecision(j, null); }
                    else PrepareDecision(j, null);
                }
                if (ReignRulerPolicy.SentenceDue(j, Day) || j.Stage == RulerJudgmentStage.Applying) ApplyJudgment(j);
            }
            (_handoverParties, _nextHandoverParties) = (_nextHandoverParties, _handoverParties);
        }
        private void InitializeWorld()
        {
            // Publish a state reconciliation at today's observation time; never
            // invent the unrecorded date of an older cancellation.
            foreach (var judgment in State.Judgments.Where(j => j.Stage == RulerJudgmentStage.Cancelled && j.ResolvedDay < 0
                && ReignRulerPolicy.HasIssuedSentence(j) && (j.CancellationReason == "escaped_or_rescued" || j.CancellationReason == "custody_changed")))
                ReignServices.News?.ReconcileCancelledJudgment(judgment);
            if (Enabled(RulerOptions.Capitals)) foreach (var k in Kingdom.All.Where(k => !k.IsEliminated && !PlayerRules(k))) Capital(k);
            foreach (var a in Kingdom.All.Where(k => !k.IsEliminated))
                foreach (var b in Kingdom.All.Where(k => !k.IsEliminated && string.CompareOrdinal(k.StringId, a.StringId) > 0 && a.IsAtWarWith(k))) GetWar(a, b, true);
        }
        private void Hourly()
        {
            if (Enabled(RulerOptions.Judgments)) foreach (var j in State.Judgments.Where(j => ReignRulerPolicy.SentenceDue(j, Day)).ToList()) ApplyJudgment(j);
            if (!Enabled(RulerOptions.Capitals)) return;
            foreach (var kingdom in Kingdom.All.Where(k => !k.IsEliminated).ToList())
            {
                var ruler = kingdom.Leader;
                if (ruler == null || PlayerRules(kingdom) || ruler.IsPrisoner || !ruler.IsAlive || !ruler.IsActive) continue;
                var capital = Capital(kingdom);
                if (capital == null) continue;
                // Accepted attendance owns this finite stay. Capital enforcement
                // resumes after its owner releases the ruler; do not bounce them
                // between the venue and capital or abandon their return intent.
                if (ReignServices.NpcLives?.HasOwnedMeetingTeleportDeferral(ruler.StringId) == true
                    || ReignServices.Government?.IsGovernmentAttendanceReserved(ruler) == true
                    || ReignServices.CourtWorld?.IsNobleVisitorReserved(ruler) == true) continue;
                MobileParty party = ruler.PartyBelongedTo;
                if (party == null)
                {
                    if (ruler.CurrentSettlement != capital && !capital.IsUnderSiege)
                    { if (ruler.CurrentSettlement != null) LeaveSettlementAction.ApplyForCharacterOnly(ruler); EnterSettlementAction.ApplyForCharacterOnly(ruler, capital); }
                    continue;
                }
                // A visiting ruler can be a passenger. They cannot commandeer
                // the player's party or a different leader's movement orders.
                if (party == MobileParty.MainParty || party.LeaderHero != ruler) continue;
                if (party.MapEvent != null || party.SiegeEvent != null) continue;
                bool commander = party.Army?.LeaderParty == party;
                bool returning = State.Returns.ContainsKey(ruler.StringId);
                if (commander && !returning && ReignRulerPolicy.CanDepart(true, ArmyHealthy(party))) continue;
                if (commander && !returning && !ReignRulerPolicy.ShouldReturn(true, ArmyHealthy(party), false)) continue;
                if (party.CurrentSettlement == capital)
                {
                    State.Returns.Remove(ruler.StringId); party.SetMoveModeHold(); continue;
                }
                State.Returns[ruler.StringId] = capital.StringId;
                if (party.Army != null) DisbandArmyAction.ApplyByNotEnoughParty(party.Army);
                party.SetMoveGoToSettlement(capital, party.NavigationCapability, false);
            }
        }
        internal static bool PlayerRules(Kingdom kingdom)
        {
            Hero player = Hero.MainHero;
            Clan clan = Clan.PlayerClan;
            // The native ruling clan can become authoritative before its leader is refreshed.
            return player != null && clan != null && kingdom != null && !kingdom.IsEliminated && clan.Kingdom == kingdom
                && (kingdom.RulingClan == clan || kingdom.RulingClan?.Leader == player || kingdom.Leader == player);
        }

        internal Settlement Capital(Kingdom kingdom)
        {
            if (kingdom == null || kingdom.IsEliminated) return null;
            if (PlayerRules(kingdom)) return ReignServices.CourtWorld?.CurrentCapital;
            if (kingdom.Leader == null || kingdom.RulingClan == null) return null;
            var row = State.Capitals.FirstOrDefault(c => c.KingdomId == kingdom.StringId);
            Settlement current = RecordedCapital(kingdom, row);
            if (current != null) return current;
            var candidate = SelectNpcCapital(kingdom);
            if (row == null) { row = new RulerCapital { KingdomId = kingdom.StringId }; State.Capitals.Add(row); }
            row.SettlementId = candidate?.StringId ?? ""; row.RulingClanId = kingdom.RulingClan?.StringId ?? ""; row.SelectedDay = Day; row.Manual = false;
            if (kingdom.Leader != null && Enabled(RulerOptions.Capitals)) State.Returns[kingdom.Leader.StringId] = row.SettlementId;
            return candidate;
        }

        private static Settlement RecordedCapital(Kingdom kingdom, RulerCapital row)
        {
            var current = string.IsNullOrEmpty(row?.SettlementId) ? null : Settlement.Find(row.SettlementId);
            return current?.IsFortification == true && current.OwnerClan?.Kingdom == kingdom ? current : null;
        }

        private static Settlement SelectNpcCapital(Kingdom kingdom)
        {
            var candidate = ReignRulerPolicy.SelectCapital(kingdom.Fiefs.Select(f => f.Settlement)
                .Where(s => s.IsFortification && !s.IsUnderSiege && s.OwnerClan?.Kingdom == kingdom)
                .Select(s => new RulerCapitalCandidate { Id = s.StringId, Town = s.IsTown, RulingClan = s.OwnerClan == kingdom.RulingClan,
                    GarrisonStrength = s.Town?.GarrisonParty?.Party.CalculateCurrentStrength() ?? 0, ClanTier = s.OwnerClan?.Tier ?? 0 }));
            return candidate == null ? null : Settlement.Find(candidate.Id);
        }

        // Public snapshots and attendance lookups must never write a capital or a ruler movement order.
        internal static Settlement GovernmentSeat(Kingdom kingdom)
        {
            if (kingdom == null || kingdom.IsEliminated) return null;
            if (PlayerRules(kingdom)) return ReignServices.CourtWorld?.CurrentCapital;
            if (kingdom.Leader == null || kingdom.RulingClan == null) return null;
            var ruler = ReignServices.Ruler;
            if (ruler != null && Enabled(RulerOptions.Capitals))
                return RecordedCapital(kingdom, ruler.State.Capitals.FirstOrDefault(c => c.KingdomId == kingdom.StringId)) ?? SelectNpcCapital(kingdom);
            // With automatic ruler residences disabled, keep the conventional NPC government town.
            return kingdom.Fiefs.Select(f => f.Settlement).Where(s => s.IsTown && s.OwnerClan?.Kingdom == kingdom)
                .OrderByDescending(s => s.OwnerClan == kingdom.RulingClan).ThenBy(s => s.StringId, StringComparer.Ordinal).FirstOrDefault();
        }
        internal void DesignateCapital(Kingdom kingdom, Settlement town)
        {
            if (!PlayerRules(kingdom) || town?.IsTown != true || town.OwnerClan?.Kingdom != kingdom || town.IsUnderSiege) return;
            var row = State.Capitals.FirstOrDefault(c => c.KingdomId == kingdom.StringId);
            if (row == null) { row = new RulerCapital { KingdomId = kingdom.StringId }; State.Capitals.Add(row); }
            row.SettlementId = town.StringId; row.RulingClanId = kingdom.RulingClan?.StringId ?? "";
            row.Manual = true; row.SelectedDay = Day;
        }
        internal static int ArmyHealthy(MobileParty party) => party != null && party.Army?.LeaderParty == party
            ? party.Army.Parties.Where(p => p == party || p.AttachedTo == party).Sum(p => p.Party.NumberOfHealthyMembers) : 0;
        internal bool MayMove(MobileParty party, Settlement destination = null)
        {
            var hero = party?.LeaderHero;
            if (!Enabled(RulerOptions.Capitals) || !Sovereign(hero) || hero == Hero.MainHero || ApplyingNative) return true;
            var capital = Capital(hero.Clan.Kingdom);
            if (capital == null) return true;
            // Arrival ends the travel exception immediately, including between hourly ticks.
            ReignRulerPolicy.CompleteReturnIfArrived(State, hero.StringId, party.CurrentSettlement?.StringId);
            if (State.Returns.TryGetValue(hero.StringId, out string target)) return destination?.StringId == target;
            if (destination == capital) return true;
            return party.Army?.LeaderParty == party && (party.CurrentSettlement == capital
                ? ArmyHealthy(party) >= ReignRulerPolicy.DepartureTroops : ArmyHealthy(party) >= ReignRulerPolicy.ReturnTroops);
        }
        internal bool MayLeave(MobileParty party) => MayMove(party)
            || party?.LeaderHero != null && State.Returns.ContainsKey(party.LeaderHero.StringId);
        internal void ObjectiveCompleted(Army army)
        { var ruler = army?.LeaderParty?.LeaderHero; if (Enabled(RulerOptions.Capitals) && Sovereign(ruler) && ruler != Hero.MainHero) State.Returns[ruler.StringId] = Capital(army.Kingdom)?.StringId ?? ""; }
        private static List<string> Holdings(Kingdom k) => Settlement.All.Where(s => (s.IsTown || s.IsCastle) && s.OwnerClan?.Kingdom == k).Select(s => s.StringId).ToList();
        private RulerWar GetWar(Kingdom a, Kingdom b, bool migration = false)
        {
            var prior = State.Wars.LastOrDefault(w => w.Active && ((w.KingdomA == a.StringId && w.KingdomB == b.StringId) || (w.KingdomB == a.StringId && w.KingdomA == b.StringId)));
            if (prior != null) return prior;
            var war = new RulerWar { Id = Guid.NewGuid().ToString("N"), KingdomA = a.StringId, KingdomB = b.StringId, StartDay = Day,
                HomelandA = Holdings(a), HomelandB = Holdings(b), MigrationBaseline = migration };
            State.Wars.Add(war); return war;
        }
        private void WarDeclared(IFaction first, IFaction second, DeclareWarAction.DeclareWarDetail detail)
        { if (first is Kingdom a && second is Kingdom b) GetWar(a, b); }
        private void PeaceMade(IFaction first, IFaction second, MakePeaceAction.MakePeaceDetail detail)
        { foreach (var w in State.Wars.Where(w => (w.KingdomA == first.StringId && w.KingdomB == second.StringId) || (w.KingdomB == first.StringId && w.KingdomA == second.StringId))) w.Active = false; }
        private void OwnerChanged(Settlement settlement, bool open, Hero newOwner, Hero oldOwner, Hero capturer, ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail detail)
        {
            var victor = newOwner?.Clan?.Kingdom; var loser = oldOwner?.Clan?.Kingdom;
            if (victor == null || loser == null || victor == loser || (!settlement.IsTown && !settlement.IsCastle)) return;
            var war = State.Wars.LastOrDefault(w => w.Active && ((w.KingdomA == victor.StringId && w.KingdomB == loser.StringId) || (w.KingdomB == victor.StringId && w.KingdomA == loser.StringId)));
            if (war != null) { var list = war.KingdomA == victor.StringId ? war.CapturesA : war.CapturesB; if (!list.Contains(settlement.StringId)) list.Add(settlement.StringId); }
            foreach (var e in State.Effects.Where(e => e.VictorKingdomId == victor.StringId && e.DefeatedKingdomId == loser.StringId && ReignRulerPolicy.Fade(e.Verdict, e.StartDay, Day) > 0))
                if (!e.Conquered.Contains(settlement.StringId)) e.Conquered.Add(settlement.StringId);
        }
        private Hero HeldPlayerRuler() => State.Judgments.Where(j => j.Stage == RulerJudgmentStage.AwaitingAuthority).Select(j => HeroById(j.PrisonerId))
            .FirstOrDefault(h => h?.IsPrisoner == true && h.PartyBelongedToAsPrisoner == PartyBase.MainParty);
        private void HandOver(Hero prisoner, Hero sovereign)
        {
            if (prisoner == null || sovereign?.Clan?.Kingdom != Clan.PlayerClan?.Kingdom) return;
            PartyBase custody = sovereign.PartyBelongedTo?.Party ?? Capital(sovereign.Clan.Kingdom)?.Party; if (custody == null) return;
            prisoner.PartyBelongedToAsPrisoner?.PrisonRoster.RemoveTroop(prisoner.CharacterObject);
            TakePrisonerAction.Apply(custody, prisoner);
            if (prisoner.PartyBelongedToAsPrisoner == custody) QueueRulerJudgment(custody, prisoner);
        }
        private void PrisonerTaken(PartyBase captor, Hero prisoner)
            => QueueRulerJudgment(captor, prisoner, requestHandover: true);

        private void ReconcileHostileRulerCustody()
        {
            if (!Enabled(RulerOptions.Judgments) || ApplyingNative) return;
            foreach (Kingdom realm in Kingdom.All)
            {
                Hero ruler = realm.Leader;
                if (realm.IsEliminated || ruler?.IsPrisoner != true) continue;
                // Prison roster transfers and existing saves can establish custody without a new capture callback.
                QueueRulerJudgment(ruler.PartyBelongedToAsPrisoner, ruler);
            }
        }

        private static void StartSovereignCustody(RulerJudgment judgment, Hero sovereign)
        {
            ReignRulerPolicy.SetDecisionAuthority(judgment, sovereign.StringId);
            judgment.Stage = RulerJudgmentStage.AwaitingDecision;
            ReignRulerPolicy.EnsureCaptureDay(judgment, Day);
        }

        internal static bool IsSovereignCustody(PartyBase holder, Kingdom realm)
            => realm?.Leader?.IsAlive == true && holder?.MapFaction == realm
                && (holder.Settlement?.IsFortification == true || holder.MobileParty?.LeaderHero == realm.Leader);

        private void QueueRulerJudgment(PartyBase captor, Hero prisoner, bool requestHandover = false)
        {
            if (!Enabled(RulerOptions.Judgments) || ApplyingNative || !Sovereign(prisoner)
                || !(captor?.MapFaction is Kingdom victor) || victor.IsEliminated || victor.Leader?.IsAlive != true) return;
            var loser = prisoner.Clan.Kingdom;
            if (victor == loser || loser.IsEliminated || !victor.IsAtWarWith(loser)) return;
            var war = GetWar(victor, loser, true);
            bool awaitingHandover = !IsSovereignCustody(captor, victor);
            var waiting = State.Judgments.FirstOrDefault(j => j.PrisonerId == prisoner.StringId && j.WarId == war.Id
                && j.VictorKingdomId == victor.StringId && j.Stage == RulerJudgmentStage.AwaitingAuthority);
            if (waiting != null)
            {
                if (!awaitingHandover) StartSovereignCustody(waiting, victor.Leader);
                else if (requestHandover) RequestNewCaptureHandover(waiting, prisoner, captor.MobileParty);
                return;
            }

            // Native captivity identifies a continuous imprisonment for deduplication only.
            // Its start can predate enemy control of the prisoner.
            double nativeCaptivityDay = prisoner.CaptivityStartTime.ToDays;
            if (!(nativeCaptivityDay > 0 && nativeCaptivityDay <= Day)) nativeCaptivityDay = Day;
            if (HasJudgmentForCustody(prisoner.StringId, war.Id, nativeCaptivityDay)) return;
            var jnew = new RulerJudgment { Id = Guid.NewGuid().ToString("N"), PrisonerId = prisoner.StringId, VictorId = victor.Leader.StringId,
                DefeatedKingdomId = loser.StringId, VictorKingdomId = victor.StringId, WarId = war.Id,
                Stage = RulerJudgmentStage.AwaitingAuthority };
            ReignServices.Rebellion?.DescribeRulerJudgment(jnew);
            if (jnew.CivilWar && !Enabled(RulerOptions.CivilWars)) return;
            if (!awaitingHandover) StartSovereignCustody(jnew, victor.Leader);
            State.Judgments.Add(jnew);
            if (requestHandover && awaitingHandover) RequestNewCaptureHandover(jnew, prisoner, captor.MobileParty);
        }

        private bool HasJudgmentForCustody(string prisonerId, string warId, double capturedDay)
            => State.Judgments.Any(j => j.PrisonerId == prisonerId
                && (j.Stage == RulerJudgmentStage.Completed
                    ? j.WarId == warId && Math.Max(j.CapturedDay, j.ResolvedDay) >= capturedDay
                    : j.Stage != RulerJudgmentStage.Cancelled));

        private void PrisonerReleased(Hero prisoner, PartyBase captor, IFaction faction, EndCaptivityDetail detail, bool notification)
        {
            if (ApplyingNative) return;
            foreach (var j in State.Judgments.Where(j => j.PrisonerId == prisoner?.StringId).ToList())
                CancelForLostCustody(j, prisoner?.IsAlive == true && detail != EndCaptivityDetail.Death, "escaped");
        }
        private bool CancelForLostCustody(RulerJudgment judgment, bool living, string phase)
        {
            Hero captive = HeroById(judgment.PrisonerId);
            string reason = !living ? "prisoner_died_outside_judgment" : captive?.IsPrisoner == true ? "custody_changed" : "escaped_or_rescued";
            if (!ReignRulerPolicy.Cancel(judgment, reason, Day)) return false;
            // Persist the later outcome beside the sentence, rather than only
            // showing a transient notice while history still says execution pending.
            if (living)
            {
                try { History(judgment, phase, reason == "custody_changed"
                    ? "The pending judgment was cancelled because custody no longer belongs to the victorious realm."
                    : "The captive is no longer imprisoned; the pending judgment was cancelled."); }
                catch (Exception ex) { ReignLog.Warn("Cancelled judgment history could not be published: " + judgment.Id + ": " + ex.Message); }
            }
            if (living && judgment.DefeatedLord && captive?.IsPrisoner == false) CreateExile(judgment, false, true);
            return true;
        }
        private void HeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail, bool show)
        {
            foreach (var j in State.Judgments.Where(j => j.PrisonerId == victim?.StringId && j.Stage == RulerJudgmentStage.Applying))
            { j.NativeDeathObserved = victim.IsDead; if (victim.IsDead) j.NativeDeathDay = Day; }
            foreach (var j in State.Judgments.Where(j => j.PrisonerId == victim?.StringId && j.Stage != RulerJudgmentStage.Applying)) ReignRulerPolicy.Cancel(j, "prisoner_died_outside_judgment");
        }
        internal static bool BlocksRelease(Hero hero) => Instance?.State.Judgments.Any(j => j.PrisonerId == hero?.StringId && ReignRulerPolicy.BlocksRelease(j)) == true;
        internal bool AwaitsDecision(Hero hero) => hero?.IsPrisoner == true
            && State.Judgments.Any(j => j.PrisonerId == hero.StringId && j.Stage == RulerJudgmentStage.AwaitingDecision);
        internal static bool BlocksPeace(IFaction a, IFaction b) => Instance?.State.Judgments.Any(j => ReignRulerPolicy.BlocksRelease(j)
            && ((j.VictorKingdomId == a?.StringId && j.DefeatedKingdomId == b?.StringId) || (j.VictorKingdomId == b?.StringId && j.DefeatedKingdomId == a?.StringId))) == true;
        internal static bool HoldsCivilWar(string movement) => Instance?.State.Judgments.Any(j => j.MovementId == movement && j.Stage != RulerJudgmentStage.Completed && j.Stage != RulerJudgmentStage.Cancelled) == true;
        internal RulerModifiers Modifiers(Town town) => !Enabled(RulerOptions.Effects) || town?.Settlement?.OwnerClan?.Kingdom == null ? new RulerModifiers()
            : ReignRulerPolicy.Modifiers(State.Effects, town.Settlement.StringId, town.Settlement.OwnerClan.Kingdom.StringId, Day);
        internal JObject RuntimeStatus() => new JObject { ["schema"] = "reign-ruler-runtime-v1",
            ["available"] = Reign.Client.WorldSimulation.Rulers.ReignRulerNativePatches.HookCount > 0 && Reign.Client.WorldSimulation.Rulers.ReignRulerNativePatches.Error.Length == 0,
            ["pending"] = _networkBusy || _relationOutbox.Count > 0 || State.Judgments.Any(j => j.Stage == RulerJudgmentStage.Applying && j.Failure.Length == 0),
            ["failures"] = State.Judgments.Count(j => j.Failure.Length > 0), ["pendingRelationships"] = _relationOutbox.Count,
            ["activeJudgments"] = State.Judgments.Count(j => j.Stage != RulerJudgmentStage.Completed && j.Stage != RulerJudgmentStage.Cancelled),
            ["judgmentsLimit"] = 20,
            ["judgments"] = new JArray(State.Judgments.Where(j => j.Stage != RulerJudgmentStage.Completed && j.Stage != RulerJudgmentStage.Cancelled)
                .Take(20).Select(j => JObject.FromObject(ReignRulerPolicy.TimingObservation(j, Day)))),
            ["recentTerminalJudgmentCount"] = State.Judgments.Count(j => j.Stage == RulerJudgmentStage.Completed || j.Stage == RulerJudgmentStage.Cancelled),
            ["recentTerminalJudgments"] = new JArray(State.Judgments.Where(j => j.Stage == RulerJudgmentStage.Completed || j.Stage == RulerJudgmentStage.Cancelled)
                .OrderByDescending(j => j.ResolvedDay >= 0 ? j.ResolvedDay : Math.Max(j.SentencedDay, j.CapturedDay)).ThenBy(j => j.Id, StringComparer.Ordinal)
                .Take(20).Select(j => JObject.FromObject(ReignRulerPolicy.TimingObservation(j, Day)))),
            ["nativeHooks"] = Reign.Client.WorldSimulation.Rulers.ReignRulerNativePatches.HookCount, ["nativeHookError"] = Reign.Client.WorldSimulation.Rulers.ReignRulerNativePatches.Error };
        internal JObject Diagnostics() => JObject.FromObject(new { state = State, pendingNetwork = _networkBusy, pendingRelationships = _relationOutbox.Count,
            failures = State.Judgments.Where(j => j.Failure.Length > 0).Select(j => new { j.Id, j.Failure }), optionsConfirmed = ReignRulerClient.RulerOptionsConfirmed,
            options = RulerOptions.Switches.Keys.ToDictionary(key => key, key => ReignRulerClient.RulerOptions.Preference(key)),
            lifeDeathCycleDisabled = CampaignOptions.IsLifeDeathCycleDisabled, campaignOptions = ObserveCampaignOptions(),
            news = ReignServices.News?.Diagnostics() });
        private static JObject ObserveCampaignOptions()
        {
            // Fixed, read-only metadata. Missing properties are evidence, not inferred defaults.
            string[] names = { "CampaignDifficulty", "PlayerReceivedDamage", "PlayerTroopsReceivedDamage", "RecruitmentDifficulty",
                "PlayerMapMovementSpeed", "PersuasionSuccess", "CombatAIDifficulty", "ClanMemberDeathChance", "BattleDeath" };
            var rows = new JArray();
            foreach (string name in names)
            {
                var row = new JObject { ["name"] = name, ["available"] = false };
                var property = typeof(CampaignOptions).GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                if (property?.CanRead == true && property.GetIndexParameters().Length == 0)
                {
                    try {
                        object value = property.GetValue(null, null);
                        row["value"] = value?.ToString(); row["available"] = true;
                        if (property.PropertyType.IsEnum) row["enumValues"] = new JArray(Enum.GetNames(property.PropertyType));
                    }
                    catch { row["reason"] = "native getter unavailable"; }
                }
                rows.Add(row);
            }
            return new JObject { ["schema"] = "reign-ruler-campaign-options-observation-v1", ["readOnly"] = true, ["rows"] = rows };
        }
    }
}
