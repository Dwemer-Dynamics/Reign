using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Helpers;
using Newtonsoft.Json.Linq;
using Reign.Client.Platform.Runtime;
using Reign.Client.Relationships.Campaign;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.CampaignSystem.Inventory;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignMarketOpinionTestHost
    {
        private static readonly int[] Levels = { -100, -50, 0, 50, 100 };
        private static readonly Func<long> AllocatedBytes = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes)
            ?.CreateDelegate(typeof(Func<long>)) as Func<long>;

        private static bool Free(MobileParty p) => p != null && p.IsActive && p.MapEvent == null && p.SiegeEvent == null
            && !p.IsDisbanding && !p.IsCurrentlyUsedByAQuest && p.Army == null && !p.IsCurrentlyAtSea;

        private static bool EligibleLord(MobileParty p) => Free(p) && p.IsLordParty && !p.IsMainParty
            && p.ActualClan != null && p.ActualClan != Clan.PlayerClan && p.LeaderHero?.PartyBelongedTo == p
            && p.LeaderHero.IsAlive && !p.LeaderHero.IsPrisoner;

        private static bool SameRealm(Town town, MobileParty lord) => town.OwnerClan == lord.LeaderHero.Clan
            || (town.OwnerClan?.Kingdom != null && town.OwnerClan.Kingdom == lord.LeaderHero.Clan?.Kingdom);

        private static Hero[] Sellers(Town town) => town.Settlement.Notables.Where(n => n != null && n.IsNotable && n.IsActive
                && n.IsAlive && !n.IsPrisoner && n.CurrentSettlement == town.Settlement && n.VolunteerTypes != null)
            .OrderByDescending(n => n.VolunteerTypes.Any(t => t != null)).ThenBy(n => n.StringId, StringComparer.Ordinal).Take(2).ToArray();

        private static ItemRosterElement Food(Town town) => town.Settlement.ItemRoster.Where(row =>
                row.Amount >= 2 && row.EquipmentElement.Item?.IsFood == true && !row.EquipmentElement.Item.HasHorseComponent
                && row.EquipmentElement.ItemModifier == null && row.EquipmentElement.ItemValue > 1)
            .OrderByDescending(row => row.EquipmentElement.ItemValue).ThenBy(row => row.EquipmentElement.Item.StringId, StringComparer.Ordinal)
            .FirstOrDefault();

        private static bool SafeTown(Town town) => town?.Settlement?.IsTown == true && !town.IsUnderSiege
            && town.OwnerClan != null && town.Settlement.ItemRoster.Count <= 4096 && town.Settlement.MapFaction != null
            && MobileParty.MainParty?.MapFaction != null && !MobileParty.MainParty.MapFaction.IsAtWarWith(town.Settlement.MapFaction);

        internal static JArray Candidates()
        {
            var lords = MobileParty.AllLordParties.Where(EligibleLord).OrderBy(p => p.StringId, StringComparer.Ordinal).ToArray();
            var results = new JArray();
            foreach (var town in Town.AllTowns.Where(SafeTown).OrderByDescending(t => t.Settlement == Hero.MainHero?.CurrentSettlement)
                .ThenBy(t => t.Settlement.StringId, StringComparer.Ordinal))
            {
                var party = lords.FirstOrDefault(p => SameRealm(town, p));
                var sellers = Sellers(town);
                if (party == null || sellers.Length < 2 || Food(town).EquipmentElement.Item == null) continue;
                results.Add(new JObject { ["settlementId"] = town.Settlement.StringId, ["partyId"] = party.StringId,
                    ["sellerIds"] = new JArray(sellers.Select(s => s.StringId)), ["playerPresent"] = Hero.MainHero?.CurrentSettlement == town.Settlement });
                if (results.Count == 8) break;
            }
            return results;
        }

        internal static JObject Probe(JObject command)
        {
            var town = Settlement.Find(command.Value<string>("settlementId"))?.Town;
            var lord = MobileParty.All.SingleOrDefault(p => p.StringId == command.Value<string>("partyId"));
            if (!SafeTown(town) || !EligibleLord(lord) || !SameRealm(town, lord) || !Free(MobileParty.MainParty)
                || Hero.MainHero?.IsPrisoner != false || MobileParty.MainParty.LeaderHero != Hero.MainHero)
                throw new InvalidOperationException("A free main party, free NPC lord and an accessible same-realm town are required.");
            var behavior = ReignServices.Relationship ?? throw new InvalidOperationException("Relationship behavior unavailable.");
            var food = Food(town);
            var sellers = Sellers(town);
            var observations = new JArray();
            var missing = new JArray();
            var projections = new JArray();
            var evidence = new JObject { ["ok"] = false, ["marketSchema"] = "reign-native-market-opinion-v1",
                ["settlementId"] = town.Settlement.StringId, ["partyId"] = lord.StringId, ["nativePartyId"] = lord.Id.ToString(),
                ["item"] = food.EquipmentElement.Item?.StringId, ["nativeAssembly"] = typeof(Town).Assembly.ManifestModule.ModuleVersionId.ToString(),
                ["priceModel"] = NativeCampaign.Current.Models.TradeItemPriceFactorModel.GetType().FullName,
                ["volunteerModel"] = NativeCampaign.Current.Models.VolunteerModel.GetType().FullName,
                ["naturalProjections"] = projections, ["missingPrerequisites"] = missing, ["observations"] = observations,
                ["controlledOpinions"] = new JArray(Levels), ["providerCallsByFixture"] = 0, ["requiresCurrentRestore"] = false };
            if (food.EquipmentElement.Item == null || sellers.Length == 0)
            {
                missing.Add("A stocked ordinary food and a resident named volunteer seller are required.");
                evidence["status"] = "missing_prerequisites"; return evidence;
            }
            if (sellers.Length < 2) missing.Add("Two resident named volunteer sellers are required for the opposite-opinion control.");
            var caravans = MobileParty.All.Where(p => Free(p) && p.IsCaravan && p.MapFaction != null
                    && !p.MapFaction.IsAtWarWith(town.Settlement.MapFaction)).OrderBy(p => p.StringId, StringComparer.Ordinal).ToArray();
            var caravan = caravans.FirstOrDefault(p => p.LeaderHero?.IsAlive == true && !p.LeaderHero.IsPrisoner
                && p.LeaderHero.PartyBelongedTo == p);
            var traders = new List<MobileParty> { MobileParty.MainParty, lord };
            if (caravan == null) missing.Add("No free friendly caravan with its own living hero leader was observed.");
            else traders.Add(caravan);
            foreach (var trader in traders) projections.Add(behavior.ReadMarketForProbe(town.Settlement, trader.LeaderHero));
            if (projections.Any(row => row.Value<bool>("ready") != true))
            {
                // Admission and the queued ordinary score read succeeded. No native test assertion has run.
                evidence["ok"] = true; evidence["status"] = "market_cache_pending"; return evidence;
            }
            if (projections.Any(row => sellers.Any(s => row["notables"]?[s.StringId] == null)))
            {
                missing.Add("The current projection does not contain the native volunteer sellers.");
                evidence["status"] = "missing_prerequisites"; return evidence;
            }
            if (traders.Any(p => p.ItemRoster.Count > 4096) || town.Gold < 0 || town.Gold > int.MaxValue - 100000)
                throw new InvalidOperationException("The observed wallets or inventories exceed the native fixture bounds.");
            evidence["requiresCurrentRestore"] = true;
            double day = CampaignTime.Now.ToDays;
            string rng = ReignVillageProductionCalculatorModel.RandomFingerprint();
            var item = food.EquipmentElement;
            var inventory = PlayerInventory(town, item);
            ReignVillageProductionCalculatorModel.ObserveWithoutRandomAdvance(() => {
                foreach (var trader in traders)
                {
                    foreach (int level in Levels)
                    {
                        behavior.WithMarketProbeOpinions(town.Settlement, trader.LeaderHero, level, null, () => {
                            observations.Add(Quotes(behavior, town, trader, item, level, inventory));
                            if (!observations.Last.Value<bool>("passed")) return;
                            if (level == -100 || level > 0)
                                observations.Add(Trade(town, trader, item, level, false));
                            if (observations.Last.Value<bool>("passed") && trader == lord && level == 100)
                                observations.Add(Trade(town, trader, item, level, true));
                        });
                        if (!observations.Last.Value<bool>("passed")) return 0;
                    }
                    if (!trader.IsCaravan)
                        behavior.WithMarketProbeOpinions(town.Settlement, trader.LeaderHero, 100, sellers.ElementAtOrDefault(1), () => {
                            observations.Add(Recruit(behavior, town, trader.LeaderHero, sellers[0], 100));
                            if (observations.Last.Value<bool>("passed") && sellers.Length == 2)
                                observations.Add(Recruit(behavior, town, trader.LeaderHero, sellers[1], -100));
                        });
                    if (!observations.Last.Value<bool>("passed")) return 0;
                }
                var generic = caravans.FirstOrDefault(p => p.LeaderHero == null);
                if (generic != null)
                {
                    int buy = town.GetItemPrice(item, generic), sell = town.GetItemPrice(item, generic, true);
                    observations.Add(new JObject { ["case"] = "leaderless_native_fallback", ["party"] = generic.StringId,
                        ["owner"] = generic.Party.Owner?.StringId, ["buy"] = buy, ["sell"] = sell,
                        ["passed"] = buy == RawPrice(town, generic, item, false, null) && sell == RawPrice(town, generic, item, true, null) });
                }
                return 0;
            });
            evidence["rngRestored"] = rng == ReignVillageProductionCalculatorModel.RandomFingerprint();
            evidence["timeUnchanged"] = day == CampaignTime.Now.ToDays && NativeCampaign.Current.TimeControlMode == CampaignTimeControlMode.Stop;
            bool passed = observations.Count > 0 && observations.All(x => x.Value<bool>("passed")) && evidence.Value<bool>("rngRestored")
                && evidence.Value<bool>("timeUnchanged");
            evidence["status"] = !passed ? "assertion_failed" : missing.Count > 0 ? "missing_prerequisites" : "observed";
            evidence["ok"] = passed && missing.Count == 0;
            return evidence;
        }

        // Independent reference: the loaded native price model receives the same quality, market
        // category inventory, parties and direction as the installed TownMarketData equipment overload.
        private static int RawPrice(Town town, MobileParty trader, EquipmentElement item, bool selling, PartyBase merchant)
        {
            var data = town.MarketData.GetCategoryData(item.Item.GetItemCategory());
            return NativeCampaign.Current.Models.TradeItemPriceFactorModel.GetPrice(item, trader, merchant, selling,
                data.InStoreValue, data.Supply, data.Demand);
        }

        private static int Expected(int raw, int level, bool selling)
        {
            int numerator = level < 0 ? (selling ? 100 : 100 - 3 * level) : 500 + (selling ? level : -level);
            int denominator = level < 0 ? (selling ? 100 - 3 * level : 100) : 500;
            return (int)Math.Min(int.MaxValue, Math.Max(1L, ((long)raw * numerator + denominator / 2) / denominator));
        }

        private static JObject Quotes(ReignRelationshipCampaignBehavior behavior, Town town, MobileParty trader, EquipmentElement item,
            int level, InventoryLogic inventory)
        {
            int rawBuy = RawPrice(town, trader, item, false, null), rawSell = RawPrice(town, trader, item, true, null);
            int expectedBuy = Expected(rawBuy, level, false), expectedSell = Expected(rawSell, level, true);
            if (level > 0) expectedSell = Math.Min(expectedSell, expectedBuy);
            var before = behavior.MarketDiagnostics();
            int buy = town.GetItemPrice(item, trader), sell = town.GetItemPrice(item, trader, true);
            var after = behavior.MarketDiagnostics();
            bool observed = after.Value<long>("buyQuotes") == before.Value<long>("buyQuotes") + 1
                && after.Value<long>("sellQuotes") == before.Value<long>("sellQuotes") + 1
                && after.Value<string>("lastPlace") == town.Settlement.StringId && after.Value<string>("lastTrader") == trader.LeaderHero.StringId;
            var row = new JObject { ["case"] = "town_quote", ["actor"] = Actor(trader), ["party"] = trader.StringId,
                ["trader"] = trader.LeaderHero.StringId, ["opinion"] = level, ["nativeBuy"] = rawBuy, ["nativeSell"] = rawSell,
                ["buy"] = buy, ["sell"] = sell, ["expectedBuy"] = expectedBuy, ["expectedSell"] = expectedSell, ["observedHookPair"] = observed };
            if (trader.IsMainParty)
            {
                int displayBuy = inventory.GetItemPrice(item, true), displaySell = inventory.GetItemPrice(item, false);
                int nativeDisplayBuy = RawPrice(town, trader, item, false, town.Settlement.Party);
                int nativeDisplaySell = RawPrice(town, trader, item, true, town.Settlement.Party);
                int expectedDisplayBuy = Expected(nativeDisplayBuy, level, false), expectedDisplaySell = Expected(nativeDisplaySell, level, true);
                if (level > 0) expectedDisplaySell = Math.Min(expectedDisplayBuy, expectedDisplaySell);
                row["inventoryBuy"] = displayBuy; row["inventorySell"] = displaySell;
                row["nativeInventoryBuy"] = nativeDisplayBuy; row["nativeInventorySell"] = nativeDisplaySell;
                observed &= displayBuy == expectedDisplayBuy && displaySell == expectedDisplaySell;
            }
            // Compare warmed neutral and adjusted levels in the same process, with the same
            // equipment and stock. Diagnostic JSON allocation stays outside the measurement.
            const int pairs = 16;
            var preTrace = behavior.MarketDiagnostics();
            long? allocStart = AllocatedBytes?.Invoke();
            long started = Stopwatch.GetTimestamp(), sum = 0;
            for (int i = 0; i < pairs; i++)
                sum += (long)town.GetItemPrice(item, trader) + town.GetItemPrice(item, trader, true);
            long ticks = Stopwatch.GetTimestamp() - started;
            long? allocated = AllocatedBytes?.Invoke() - allocStart;
            var postTrace = behavior.MarketDiagnostics();
            long coldReads = postTrace.Value<long>("coldReads") - preTrace.Value<long>("coldReads");
            row["quoteTrace"] = new JObject { ["pairs"] = pairs, ["elapsedTicks"] = ticks, ["ticksPerSecond"] = Stopwatch.Frequency,
                ["threadAllocatedBytes"] = allocated, ["coldReads"] = coldReads };
            observed &= sum == ((long)buy + sell) * pairs && coldReads == 0
                && postTrace.Value<long>("buyQuotes") - preTrace.Value<long>("buyQuotes") == pairs
                && postTrace.Value<long>("sellQuotes") - preTrace.Value<long>("sellQuotes") == pairs;
            row["passed"] = observed && buy == expectedBuy && sell == expectedSell;
            return row;
        }

        private static InventoryLogic PlayerInventory(Town town, EquipmentElement item)
        {
            // InventoryLogic stages transfers immediately. Only its one-item test stock is staged.
            var marketStock = new ItemRoster();
            marketStock.AddToCounts(item, 1);
            var inventory = new InventoryLogic(town.Settlement.Party);
            inventory.Initialize(marketStock, new ItemRoster(), MobileParty.MainParty.MemberRoster, true, false,
                CharacterObject.PlayerCharacter, InventoryScreenHelper.InventoryCategoryType.All, town.MarketData, false,
                InventoryScreenHelper.InventoryMode.Trade);
            return inventory;
        }

        private static JObject Recruit(ReignRelationshipCampaignBehavior behavior, Town town, Hero buyer, Hero seller, int opinion)
        {
            var model = NativeCampaign.Current.Models.VolunteerModel;
            int[] explicitScores = { -100, 37, 100 };
            var controls = new JArray();
            int visible = buyer.GetRelation(seller);
            var stock = seller.VolunteerTypes.ToArray();
            long before = behavior.MarketDiagnostics().Value<long>("recruitChecks");
            int expected = model.MaximumIndexHeroCanRecruitFromHero(buyer, seller, opinion);
            foreach (int value in explicitScores)
                controls.Add(new JObject { ["relation"] = value, ["slots"] = model.MaximumIndexHeroCanRecruitFromHero(buyer, seller, value) });
            long afterOverrides = behavior.MarketDiagnostics().Value<long>("recruitChecks");
            int slots = model.MaximumIndexHeroCanRecruitFromHero(buyer, seller);
            var hit = behavior.MarketDiagnostics();
            return new JObject { ["case"] = "named_volunteer", ["buyer"] = buyer.StringId, ["seller"] = seller.StringId,
                ["opinion"] = opinion, ["nativeRelation"] = visible, ["expectedSlots"] = expected, ["slots"] = slots,
                ["explicitOverrides"] = controls, ["volunteerStock"] = new JArray(stock.Select(s => s?.StringId)),
                ["sellerOccupation"] = seller.Occupation.ToString(), ["perks"] = new JObject {
                    ["artisanCommunity"] = buyer.GetPerkValue(DefaultPerks.Trade.ArtisanCommunity),
                    ["combatTips"] = buyer.GetPerkValue(DefaultPerks.Leadership.CombatTips),
                    ["firebrand"] = buyer.GetPerkValue(DefaultPerks.Charm.Firebrand),
                    ["flexibleEthics"] = buyer.GetPerkValue(DefaultPerks.Charm.FlexibleEthics),
                    ["engineeringGuilds"] = buyer.PartyBelongedTo?.EffectiveEngineer?.GetPerkValue(DefaultPerks.Engineering.EngineeringGuilds) },
                ["hook"] = hit, ["passed"] = before == afterOverrides && hit.Value<long>("recruitChecks") == before + 1
                    && hit.Value<string>("lastPlace") == town.Settlement.StringId && hit.Value<string>("lastTrader") == buyer.StringId
                    && hit.Value<string>("lastNotable") == seller.StringId && hit.Value<int>("lastInput") == -101
                    && hit.Value<int>("lastOutput") == opinion && slots == expected && seller.VolunteerTypes.SequenceEqual(stock)
                    && buyer.GetRelation(seller) == visible };
        }

        private static string Actor(MobileParty party) => party.IsMainParty ? "player" : party.IsCaravan ? "caravan" : "lord";
        private static int Wallet(MobileParty party) => party.IsCaravan ? party.PartyTradeGold : party.LeaderHero.Gold;
        private static void SetWallet(MobileParty party, int amount)
        {
            if (party.IsCaravan) party.PartyTradeGold = amount; else party.LeaderHero.Gold = amount;
        }
        private static int Units(ItemRoster roster, EquipmentElement item)
        {
            int index = roster.FindIndexOfElement(item);
            return index >= 0 ? roster.GetElementNumber(index) : 0;
        }
        private static JObject Balance(Town town, MobileParty party, EquipmentElement item) => new JObject {
            ["payer"] = Wallet(party), ["market"] = town.Gold, ["pool"] = town.TradeTaxAccumulated,
            ["traderStock"] = Units(party.ItemRoster, item), ["marketStock"] = Units(town.Settlement.ItemRoster, item) };

        private static JObject Trade(Town town, MobileParty party, EquipmentElement item, int level, bool provisioning)
        {
            JObject original = Balance(town, party, item);
            bool underfunded = level == -100;
            var row = new JObject { ["case"] = underfunded ? "hostile_affordability" : provisioning ? "provisioning_exemption" : "favorable_round_trip",
                ["actor"] = Actor(party), ["party"] = party.StringId, ["trader"] = party.LeaderHero.StringId, ["opinion"] = level,
                ["original"] = original, ["settlementContextSupplied"] = true, ["physicallyPresent"] = party.CurrentSettlement == town.Settlement };
            try
            {
                bool playerCheck = underfunded && party.IsMainParty;
                int buy = playerCheck ? PlayerInventory(town, item).GetItemPrice(item, true) : town.GetItemPrice(item, party);
                if (buy < 1 || buy > 50000) throw new InvalidOperationException("The native unit quote exceeds the 50,000-denar fixture ceiling.");
                SetWallet(party, underfunded ? buy - 1 : buy);
                var before = Balance(town, party, item);
                row["buyQuote"] = buy; row["before"] = before;
                if (playerCheck)
                {
                    var basket = PlayerInventory(town, item);
                    // The native inventory notifies the screen whenever its basket total changes.
                    int notifiedTotal = 0;
                    basket.TotalAmountChange = total => notifiedTotal = total;
                    basket.AddTransferCommand(TransferCommand.Transfer(1, InventoryLogic.InventorySide.OtherInventory,
                        InventoryLogic.InventorySide.PlayerInventory, new ItemRosterElement(item, 1), EquipmentIndex.None,
                        EquipmentIndex.None, CharacterObject.PlayerCharacter));
                    row["inventoryTotal"] = basket.TotalAmount;
                    // DoneLogic may commit a funded basket. Invoke it only at the verified insufficient-cash branch.
                    bool rejected = notifiedTotal == buy && basket.TotalAmount == buy
                        && Wallet(party) < basket.TotalAmount && !basket.DoneLogic();
                    row["afterBuy"] = Balance(town, party, item); row["inventoryRefused"] = rejected;
                    row["passed"] = rejected && JToken.DeepEquals(before, row["afterBuy"]);
                }
                else
                {
                    var state = ReignWarEconomyTransactions.State;
                    long sequence = state.TariffSequence;
                    var scope = provisioning ? ReignWarEconomyTariffs.Enter(party, town.Settlement, "native_food") : null;
                    try { SellItemsAction.Apply(town.Settlement.Party, party.Party, new ItemRosterElement(item, 1), 1, town.Settlement); }
                    finally { if (scope != null) ReignWarEconomyTariffs.Leave(scope); }
                    var afterBuy = Balance(town, party, item);
                    row["afterBuy"] = afterBuy;
                    var receipt = state.TariffRecent.LastOrDefault();
                    bool matched = receipt != null && receipt.Id == sequence + 1 && state.TariffSequence == receipt.Id
                        && receipt.Town == town.Settlement.StringId && receipt.BuyerParty == party.StringId && receipt.Item == item.Item.StringId;
                    row["tariff"] = matched ? JObject.FromObject(receipt) : null;
                    var tax = NativeCampaign.Current.Models.SettlementTaxModel;
                    int paid = before.Value<int>("payer") - afterBuy.Value<int>("payer");
                    bool passed = matched && receipt.Supported && receipt.Exempt == provisioning && receipt.NativePrice == buy
                        && Math.Abs(receipt.NativeRatio - tax.GetTownTaxRatio(town)) < .00001f
                        && receipt.CommissionDebit >= Math.Floor(paid * (double)(provisioning ? 0 : receipt.NativeRatio) - .0001)
                        && receipt.CommissionDebit <= Math.Ceiling(paid * (double)(provisioning ? 0 : receipt.NativeRatio) + .0001)
                        && afterBuy.Value<int>("pool") - before.Value<int>("pool") == (int)tax.GetTownCommissionChangeBasedOnSecurity(town, receipt.CommissionDebit)
                        && afterBuy.Value<int>("market") - before.Value<int>("market") + receipt.CommissionDebit == paid
                        && paid == (underfunded ? 0 : buy) && receipt.AffordabilityBlockedUnits == (underfunded ? 1 : 0)
                        && afterBuy.Value<int>("traderStock") - before.Value<int>("traderStock") == (underfunded ? 0 : 1)
                        && before.Value<int>("marketStock") - afterBuy.Value<int>("marketStock") == (underfunded ? 0 : 1);
                    if (!underfunded && passed)
                    {
                        int sell = town.GetItemPrice(item, party, true);
                        if (sell <= 0 || sell > town.Gold) throw new InvalidOperationException("The town cannot fund the reversal at its actual native quote.");
                        SellItemsAction.Apply(party.Party, town.Settlement.Party, new ItemRosterElement(item, 1), 1, town.Settlement);
                        var afterSale = Balance(town, party, item);
                        row["sellQuoteAfterBuy"] = sell; row["afterSale"] = afterSale;
                        passed = afterSale.Value<int>("payer") - afterBuy.Value<int>("payer") == sell && sell <= paid
                            && afterBuy.Value<int>("market") - afterSale.Value<int>("market") == sell
                            && afterSale.Value<int>("pool") == afterBuy.Value<int>("pool")
                            && afterSale.Value<int>("traderStock") == before.Value<int>("traderStock")
                            && afterSale.Value<int>("marketStock") == before.Value<int>("marketStock");
                    }
                    row["passed"] = passed;
                }
            }
            catch (Exception error)
            {
                row["error"] = error.GetType().Name + ": " + error.Message;
                row["passed"] = false;
            }
            finally
            {
                SetWallet(party, original.Value<int>("payer"));
                town.ChangeGold(original.Value<int>("market") - town.Gold);
                town.TradeTaxAccumulated = original.Value<int>("pool");
                int townDelta = original.Value<int>("marketStock") - Units(town.Settlement.ItemRoster, item);
                int partyDelta = original.Value<int>("traderStock") - Units(party.ItemRoster, item);
                if (townDelta != 0) town.Settlement.ItemRoster.AddToCounts(item, townDelta);
                if (partyDelta != 0) party.ItemRoster.AddToCounts(item, partyDelta);
            }
            row["restored"] = JToken.DeepEquals(original, Balance(town, party, item));
            row["passed"] = row.Value<bool>("passed") && row.Value<bool>("restored");
            return row;
        }
    }
}
