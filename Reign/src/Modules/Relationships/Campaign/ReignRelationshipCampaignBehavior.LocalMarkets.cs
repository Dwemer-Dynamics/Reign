using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Reign.Core.Contracts.Relationships;
using Reign.Client.Persistence.Integration;
using Reign.Client.Platform.Integration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace Reign.Client.Relationships.Campaign
{
    public sealed partial class ReignRelationshipCampaignBehavior
    {
        private sealed class LocalMarket
        {
            internal Settlement Place;
            internal Hero Trader;
            internal string OwnerId = "";
            internal string[] NotableIds = Array.Empty<string>();
            internal Dictionary<string,int> Scores;
            internal int Token;
            internal double Opinion;
            internal DateTime SeenUtc;
            internal DateTime QueriedUtc;
            internal DateTime AnsweredUtc;
        }

        private readonly Dictionary<(string Place,string Trader),LocalMarket> _markets = new Dictionary<(string,string),LocalMarket>();
        private bool _marketPolicy;
        private int _marketToken;
        private string _marketTimeline = "";
        private string _marketStatus = "waiting";
        private DateTime _nextMarketBatch;
        private static bool _marketHooks;
        [ThreadStatic] private static bool _readingBuyCeiling;
        private long _nativeBuyQuotes, _nativeSellQuotes, _nativeRecruitChecks, _coldMarketReads;
        private bool _marketProbeActive, _lastMarketControlled;
        private string _lastMarketPlace, _lastMarketTrader, _lastMarketAction, _lastMarketNotable;
        private int _lastNativeValue, _lastOpinionValue;

        private void RegisterMarketOpinions()
        {
            if (!_marketHooks)
            {
                var harmony = new Harmony("com.bannerlordreign.local-market-opinions");
                var price = AccessTools.Method(typeof(TownMarketData), nameof(TownMarketData.GetPrice),
                    new[] { typeof(EquipmentElement), typeof(MobileParty), typeof(bool), typeof(PartyBase) });
                var slots = AccessTools.Method(typeof(DefaultVolunteerModel), nameof(DefaultVolunteerModel.MaximumIndexHeroCanRecruitFromHero),
                    new[] { typeof(Hero), typeof(Hero), typeof(int) });
                if (price == null || slots == null) throw new MissingMethodException("Bannerlord's town-price or volunteer relation overload could not be resolved.");
                harmony.Patch(price, postfix: new HarmonyMethod(typeof(ReignRelationshipCampaignBehavior), nameof(LocalPrice)));
                harmony.Patch(slots, prefix: new HarmonyMethod(typeof(ReignRelationshipCampaignBehavior), nameof(LocalRecruitment)));
                _marketHooks = true;
            }
            CampaignEvents.SettlementEntered.AddNonSerializedListener(this, (party, place, hero) =>
            {
                if (hero?.IsNotable == true) InvalidateMarket(place);
                ObserveMarket(place, party?.LeaderHero);
            });
            CampaignEvents.DailyTickPartyEvent.AddNonSerializedListener(this, party =>
                ObserveMarket(party?.CurrentSettlement ?? party?.TargetSettlement, party?.LeaderHero));
            CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(this, (place, claim, owner, old, captor, detail) => InvalidateMarket(place));
            CampaignEvents.HeroCreated.AddNonSerializedListener(this, (hero, child) => { if (hero?.IsNotable == true) InvalidateMarket(hero.CurrentSettlement); });
            CampaignEvents.HeroKilledEvent.AddNonSerializedListener(this, (hero, killer, detail, show) =>
            { if (hero?.IsNotable == true || hero?.Clan?.Leader == hero) InvalidateMarket(hero?.CurrentSettlement ?? hero?.HomeSettlement); });
        }

        private void ResetMarketOpinions()
        {
            _markets.Clear(); _marketPolicy = false; _nextMarketBatch = DateTime.MinValue;
            _marketTimeline = "";
            _marketStatus = "waiting";
            _nativeBuyQuotes = _nativeSellQuotes = _nativeRecruitChecks = _coldMarketReads = 0;
            _lastMarketPlace = _lastMarketTrader = _lastMarketAction = _lastMarketNotable = "";
            _marketProbeActive = _lastMarketControlled = false;
            _lastNativeValue = _lastOpinionValue = 0;
        }

        private void InvalidateMarket(Settlement place)
        {
            if (place == null) return;
            foreach (var entry in _markets.Values.Where(e => e.Place == place))
            { entry.Scores = null; entry.QueriedUtc = DateTime.MinValue; entry.Token = 0; }
        }

        private void ObserveMarket(Settlement place, Hero trader)
        {
            if (place == null || trader?.IsAlive != true) return;
            var key = (place.StringId,trader.StringId);
            if (!_markets.TryGetValue(key,out var entry))
            {
                if (_markets.Count >= 256)
                {
                    var oldest = _markets.Where(kv => kv.Value.Trader != Hero.MainHero).OrderBy(kv => kv.Value.SeenUtc).FirstOrDefault();
                    if (oldest.Value == null) oldest = _markets.OrderBy(kv => kv.Value.SeenUtc).First();
                    _markets.Remove(oldest.Key);
                }
                _markets.Add(key,entry = new LocalMarket { Place = place, Trader = trader });
            }
            entry.SeenUtc = DateTime.UtcNow;
        }

        private void InvalidateMarketPairs(HashSet<(string Trader, string Observer)> changed)
        {
            if (changed == null) return;
            foreach (LocalMarket entry in _markets.Values)
            {
                string trader = entry.Trader.StringId;
                if (!changed.Contains((trader, entry.OwnerId)) && !entry.NotableIds.Any(id => changed.Contains((trader, id)))) continue;
                entry.Scores = null;
                entry.QueriedUtc = DateTime.MinValue;
                // A score read in this same response postdates its target revisions.
                // The request token still fences a different trader or local roster.
            }
        }

        internal JArray CaptureMarketRequests(string timeline)
        {
            if (_marketTimeline != timeline) { ResetMarketOpinions(); _marketTimeline = timeline; }
            var now = DateTime.UtcNow;
            var batch = new JArray();
            if (now < _nextMarketBatch) return batch;
            _nextMarketBatch = now.AddMilliseconds(500);
            ObserveMarket(Hero.MainHero?.CurrentSettlement ?? MobileParty.MainParty?.CurrentSettlement, Hero.MainHero);
            foreach (var entry in _markets.Values.Where(e => e.Trader.IsAlive && (e.Trader.CurrentSettlement == e.Place
                    || e.Trader.PartyBelongedTo?.TargetSettlement == e.Place || now - e.SeenUtc < TimeSpan.FromSeconds(30))
                    && now - e.QueriedUtc >= TimeSpan.FromSeconds(8))
                .OrderByDescending(e => e.Trader == Hero.MainHero && e.Place == Hero.MainHero.CurrentSettlement)
                .ThenBy(e => e.QueriedUtc).Take(16))
            {
                var owner = entry.Place.OwnerClan?.Leader;
                string ownerId = owner?.IsAlive == true && owner != entry.Trader ? owner.StringId : "";
                string[] notables = entry.Place.Notables.Where(n => n != null && n != entry.Trader && n.IsActive
                    && n.IsAlive && n.IsNotable && !n.IsPrisoner).Select(n => n.StringId).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                if (entry.OwnerId != ownerId || !entry.NotableIds.SequenceEqual(notables)) entry.Scores = null;
                entry.OwnerId = ownerId; entry.NotableIds = notables; entry.QueriedUtc = now;
                if (notables.Length > 128) { entry.Scores = null; continue; }
                _marketToken = _marketToken == int.MaxValue ? 1 : _marketToken + 1;
                entry.Token = _marketToken;
                batch.Add(new JObject { ["token"] = entry.Token, ["place"] = entry.Place.StringId, ["trader"] = entry.Trader.StringId,
                    ["notables"] = new JArray(notables), ["owner"] = ownerId });
            }
            return batch;
        }

        internal void ApplyMarketSnapshot(string timeline, JObject reply)
        {
            if (reply == null || timeline != _marketTimeline) return;
            _marketPolicy = reply.Value<bool?>("active") == true;
            _marketStatus = reply.Value<string>("status") ?? (_marketPolicy ? "available" : "inactive");
            if (!_marketPolicy) { foreach (var entry in _markets.Values) entry.Scores = null; return; }
            foreach (var row in (reply["rows"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var key = (row.Value<string>("place") ?? "",row.Value<string>("trader") ?? "");
                if (!_markets.TryGetValue(key,out var entry) || entry.Token != row.Value<int?>("token")
                    || !(row["notables"] is JObject values) || values.Count != entry.NotableIds.Length
                    || entry.NotableIds.Any(id => values[id]?.Type != JTokenType.Integer)) continue;
                entry.Scores = values.Properties().ToDictionary(v => v.Name,v => Math.Max(-100,Math.Min(100,v.Value.Value<int>())),StringComparer.Ordinal);
                entry.Opinion = Math.Max(-100,Math.Min(100,row.Value<double>("opinion")));
                entry.AnsweredUtc = DateTime.UtcNow;
            }
        }

        private LocalMarket CachedMarket(Settlement place, Hero trader)
        {
            if (!_marketPolicy || place == null || trader == null || ReignCampaignInitializationGate.IsPending
                || ReignSaveSyncCoordinator.IsAlignmentPending) return null;
            if (!_markets.TryGetValue((place.StringId,trader.StringId),out var market) || market.Scores == null
                || DateTime.UtcNow - market.AnsweredUtc > TimeSpan.FromSeconds(30))
            {
                _coldMarketReads++;
                return null;
            }
            return market;
        }

        internal JObject MarketDiagnostics() => new JObject
        {
            ["schema"] = "reign-local-market-opinions-v1", ["active"] = _marketPolicy, ["status"] = _marketStatus, ["timeline"] = _marketTimeline,
            ["buyQuotes"] = _nativeBuyQuotes, ["sellQuotes"] = _nativeSellQuotes,
            ["recruitChecks"] = _nativeRecruitChecks, ["coldReads"] = _coldMarketReads,
            ["lastPlace"] = _lastMarketPlace, ["lastTrader"] = _lastMarketTrader, ["lastAction"] = _lastMarketAction,
            ["lastNotable"] = _lastMarketNotable, ["lastControlled"] = _lastMarketControlled,
            ["lastInput"] = _lastNativeValue, ["lastOutput"] = _lastOpinionValue
        };

        // Native fixture admission can request an ordinary asynchronous projection, then inspect
        // the exact live roster. It cannot activate a policy, bypass alignment or issue score writes.
        internal JObject ReadMarketForProbe(Settlement place, Hero trader)
        {
            ObserveMarket(place, trader);
            var market = CachedMarket(place, trader);
            return new JObject { ["ready"] = market != null, ["active"] = _marketPolicy, ["status"] = _marketStatus,
                ["timeline"] = _marketTimeline, ["place"] = place.StringId, ["trader"] = trader.StringId,
                ["initializationPending"] = ReignCampaignInitializationGate.IsPending, ["alignmentPending"] = ReignSaveSyncCoordinator.IsAlignmentPending,
                ["owner"] = market?.OwnerId, ["opinion"] = market?.Opinion,
                ["notables"] = market == null ? null : JObject.FromObject(market.Scores) };
        }

        internal void WithMarketProbeOpinions(Settlement place, Hero trader, int level, Hero contraryNotable, Action observe)
        {
            if (TaleWorlds.CampaignSystem.Campaign.Current?.TimeControlMode != CampaignTimeControlMode.Stop
                || !(level == -100 || level == -50 || level == 0 || level == 50 || level == 100))
                throw new InvalidOperationException("A paused native market and fixed opinion are required.");
            var market = CachedMarket(place, trader) ?? throw new InvalidOperationException("The native market projection is cold.");
            var originalScores = market.Scores;
            double originalOpinion = market.Opinion;
            bool previousProbe = _marketProbeActive;
            try
            {
                _marketProbeActive = true;
                market.Scores = originalScores.ToDictionary(pair => pair.Key, pair =>
                    pair.Key == contraryNotable?.StringId ? -level : level, StringComparer.Ordinal);
                market.Opinion = ReignMarketOpinion.TownOpinion(market.Scores.Values, market.OwnerId.Length == 0 ? (int?)null : level);
                observe();
            }
            finally { market.Scores = originalScores; market.Opinion = originalOpinion; _marketProbeActive = previousProbe; }
        }

        private void ObserveQuote(LocalMarket market, string action, int input, int output, Hero seller = null)
        {
            _lastMarketPlace = market.Place.StringId;
            _lastMarketTrader = market.Trader.StringId;
            _lastMarketAction = action;
            _lastMarketNotable = seller?.StringId ?? "";
            _lastMarketControlled = _marketProbeActive;
            _lastNativeValue = input;
            _lastOpinionValue = output;
        }

        private static void LocalRecruitment(Hero buyerHero, Hero sellerHero, ref int useValueAsRelation)
        {
            if (useValueAsRelation >= -100 || sellerHero?.IsNotable != true) return;
            var market = Instance?.CachedMarket(sellerHero.CurrentSettlement,buyerHero);
            if (market != null && market.Scores.TryGetValue(sellerHero.StringId,out int opinion))
            {
                Instance._nativeRecruitChecks++;
                Instance.ObserveQuote(market, "recruit", useValueAsRelation, opinion, sellerHero);
                useValueAsRelation = opinion;
            }
        }

        private static void LocalPrice(TownMarketData __instance, Town ____town, EquipmentElement itemRosterElement,
            MobileParty tradingParty, bool isSelling, PartyBase merchantParty, ref int __result)
        {
            var place = ____town?.Settlement;
            if (place?.IsTown != true || (merchantParty != null && merchantParty != place.Party) || __result <= 0) return;
            var market = Instance?.CachedMarket(place,tradingParty?.LeaderHero);
            if (market == null) return;
            // The buy branch never requests another quote. This preserves every native price factor
            // including item quality when bounding a favorable sale against the actual adjusted buy.
            int limit = int.MaxValue;
            if (isSelling && market.Opinion > 0 && !_readingBuyCeiling)
            {
                _readingBuyCeiling = true;
                try { limit = __instance.GetPrice(itemRosterElement, tradingParty, false, merchantParty); }
                finally { _readingBuyCeiling = false; }
            }
            int adjusted = ReignMarketOpinion.Quote(__result,market.Opinion,isSelling,limit);
            if (!_readingBuyCeiling)
            {
                if (isSelling) Instance._nativeSellQuotes++; else Instance._nativeBuyQuotes++;
                Instance.ObserveQuote(market, isSelling ? "sell" : "buy", __result, adjusted);
            }
            __result = adjusted;
        }
    }
}
