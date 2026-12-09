using System;
using System.Collections.Generic;
using System.Linq;
using Reign.Core.Contracts.Economy;
using ReignBeta.Platform.Integration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace ReignBeta.WorldSimulation.Economy
{
    internal static class ReignQuietFreight
    {
        private const int MaxLegs = 2048, MaxGoodsPerVisit = 128;
        internal const int MaxLegDays = 21;
        private const double TownTariffShare = .20;
        private const double LongerRoutePremium = .05;

        internal static double DistanceWeight(double days, WarEconomyOptions options)
            => double.IsNaN(days) || double.IsInfinity(days) ? 0
                : Math.Max(0, Math.Min(1, (days - options.QuietTravelStartDays)
                    / (options.QuietTravelFullDays - options.QuietTravelStartDays)));

        internal static void ObserveCargo(QuietTradeVisit visit, string item, int units, long paid, bool buying)
        {
            if (visit.Cargo == null)
                visit.Cargo = new Dictionary<string, QuietFreightGoods>(StringComparer.Ordinal);
            if (!visit.Cargo.TryGetValue(item, out var goods))
            {
                if (visit.Cargo.Count >= MaxGoodsPerVisit) return;
                visit.Cargo.Add(item, goods = new QuietFreightGoods());
            }
            if (buying)
            {
                goods.BuyUnits += units;
                goods.PurchaseGold += paid;
            }
            else goods.SellUnits += units;
        }

        internal static Dictionary<string, QuietFreightCargo> LoadCargo(QuietTradeVisit visit, MobileParty party)
        {
            if (visit?.Cargo == null) return null;
            var result = new Dictionary<string, QuietFreightCargo>(StringComparer.Ordinal);
            foreach (var row in party.ItemRoster)
            {
                string item = row.EquipmentElement.Item?.StringId;
                if (item == null || row.Amount <= 0 || !visit.Cargo.TryGetValue(item, out var bought)
                    || bought.BuyUnits <= bought.SellUnits || bought.PurchaseGold <= 0) continue;
                int units = (int)Math.Min(row.Amount, bought.BuyUnits - bought.SellUnits);
                double cost = (double)bought.PurchaseGold / bought.BuyUnits;
                if (result.TryGetValue(item, out var existing))
                    existing.Units = (int)Math.Min(bought.BuyUnits - bought.SellUnits, existing.Units + (long)units);
                else result.Add(item, new QuietFreightCargo { Units = units, UnitCost = cost });
            }
            return result.Count == 0 ? null : result;
        }

        internal static bool ShortOf(Town town, ItemCategory category)
        {
            if (category == null || town?.MarketData == null) return false;
            var market = town.MarketData.GetCategoryData(category);
            return market.Demand > 0 && market.Demand > market.Supply;
        }

        internal sealed class Forecast
        {
            internal double Net;
            internal long ScarceSaleValue;
            internal readonly Dictionary<string, QuietFreightCargo> ScarceCargo =
                new Dictionary<string, QuietFreightCargo>(StringComparer.Ordinal);
        }

        internal static Forecast Estimate(Town town, MobileParty party, Dictionary<string, QuietFreightCargo> cargo,
            double dailyCost, double days)
        {
            var forecast = new Forecast { Net = -dailyCost * days };
            long cash = Math.Max(0, town.Gold);
            var quoted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in party.ItemRoster)
            {
                var item = row.EquipmentElement.Item;
                if (cash <= 0 || item == null || !cargo.TryGetValue(item.StringId, out var carried)
                    || !quoted.Add(item.StringId)) continue;
                int price = town.GetItemPrice(row.EquipmentElement, party, true);
                if (price <= carried.UnitCost) continue;
                int units = (int)Math.Min(row.Amount, Math.Min(carried.Units, cash / price));
                if (units <= 0) continue;
                long value = (long)units * price;
                cash -= value;
                forecast.Net += value - units * carried.UnitCost;
                if (!ShortOf(town, item.ItemCategory)) continue;
                forecast.ScarceSaleValue += value;
                forecast.ScarceCargo.Add(item.StringId, new QuietFreightCargo { Units = units, UnitCost = carried.UnitCost });
            }
            return forecast;
        }

        internal static int RequiredRebate(double estimatedNet, double travelDays, double referencePerDay, bool longer)
        {
            if (double.IsNaN(estimatedNet) || double.IsInfinity(estimatedNet) || travelDays <= 0
                || double.IsNaN(referencePerDay) || double.IsInfinity(referencePerDay)) return int.MaxValue;
            double target = Math.Max(1, Math.Max(0, referencePerDay) * travelDays * (longer ? 1 + LongerRoutePremium : 1));
            return (int)Math.Min(int.MaxValue, Math.Max(0, Math.Ceiling(target - estimatedNet)));
        }

        internal static int Payment(long eligibleValue, double factor, int tariffPool, int townCommittedToday,
            int wallet, WarEconomyOptions options)
        {
            double requested = Math.Floor(eligibleValue * factor * options.QuietFreightRebateRate);
            double tariffBudget = Math.Floor((tariffPool + (long)townCommittedToday) * TownTariffShare) - townCommittedToday;
            long townRemaining = (long)options.QuietFreightTownDailyCap - townCommittedToday;
            return (int)Math.Max(0, Math.Min(Math.Min(requested, tariffBudget),
                Math.Min(Math.Min(townRemaining, tariffPool), int.MaxValue - (long)wallet)));
        }

        internal static bool TryReserve(QuietTownTradeState state, QuietTradeMarket market, string partyKey,
            MobileParty party, string origin, Town town, double days, Forecast forecast, int amount,
            int day, WarEconomyOptions options)
        {
            if (amount <= 0) return true;
            var sponsor = party.CaravanPartyComponent?.Owner?.Clan;
            if (sponsor == null || town.OwnerClan == null || sponsor == town.OwnerClan || state.FreightLegs.Count >= MaxLegs
                || forecast.ScarceSaleValue < Math.Max(1, state.MedianSell * options.QuietTradeMeaningfulFraction))
                return false;
            int pool = town.TradeTaxAccumulated;
            int committed = market.FreightDay == day ? market.FreightCommittedToday : 0;
            if (amount > Payment(forecast.ScarceSaleValue, DistanceWeight(days, options), pool, committed, party.PartyTradeGold, options))
            {
                state.FreightUnfunded++;
                return false;
            }
            var leg = new QuietFreightLeg
            {
                Origin = origin, Destination = town.Settlement.StringId, DestinationClan = town.OwnerClan.StringId,
                Sponsor = sponsor.StringId, QuoteDay = CampaignTime.Now.ToDays, TravelDays = days,
                Reserved = amount, Cargo = forecast.ScarceCargo
            };
            if (state.FreightLegs.ContainsKey(partyKey)) return false;

            if (!TrySetTariff(town, pool, pool - amount))
            {
                state.FreightFailures++;
                return false;
            }
            state.FreightLegs.Add(partyKey, leg);
            market.FreightDay = day;
            market.FreightCommittedToday = committed + amount;
            state.FreightQuotes++;
            return true;
        }

        internal static bool PrepareDecision(QuietTownTradeState state, string partyKey)
        {
            if (!state.FreightLegs.TryGetValue(partyKey, out var previous)) return true;
            if (previous.DepartedDay >= 0) return false;
            state.FreightLegs.Remove(partyKey);
            state.FreightRefunds.TryGetValue(previous.Destination, out long pendingBefore);
            Refund(state, previous, previous.Reserved);
            state.FreightRefunds.TryGetValue(previous.Destination, out long pendingAfter);
            if (pendingAfter <= pendingBefore && state.Markets.TryGetValue(previous.Destination, out var market)
                && market.FreightDay == Math.Floor(previous.QuoteDay))
                market.FreightCommittedToday = Math.Max(0, market.FreightCommittedToday - previous.Reserved);
            return true;
        }

        internal static void Depart(QuietTownTradeState state, string partyKey, Settlement origin)
        {
            if (state.FreightLegs.TryGetValue(partyKey, out var leg) && leg.DepartedDay < 0
                && leg.Origin == origin.StringId) leg.DepartedDay = CampaignTime.Now.ToDays;
        }

        internal static QuietFreightVisit Arrive(QuietTownTradeState state, string partyKey, MobileParty party,
            Town town, WarEconomyOptions options)
        {
            if (!state.FreightLegs.TryGetValue(partyKey, out var leg)) return null;
            state.FreightLegs.Remove(partyKey);
            double now = CampaignTime.Now.ToDays;
            double weight = DistanceWeight(Math.Min(leg.TravelDays, now - leg.DepartedDay), options);
            if (leg.Reserved <= 0 || leg.DepartedDay < leg.QuoteDay || now - leg.DepartedDay > MaxLegDays
                || leg.Destination != town.Settlement.StringId || weight <= 0 || !options.QuietTradeEnabled
                || !ReignQuietTownTrade.CanBonusAt(party, town, options) || !Matches(party, town, leg))
            {
                Refund(state, leg, leg.Reserved);
                return null;
            }
            state.FreightArrivals++;
            return new QuietFreightVisit { Leg = leg, DistanceWeight = weight };
        }

        internal static void ObserveTrade(QuietFreightVisit visit, string item, int units, long paid, bool buying, bool scarce)
        {
            if (visit?.Leg?.Cargo == null || !visit.Leg.Cargo.TryGetValue(item, out var goods)) return;
            if (buying) goods.BoughtBack += units;
            else if (scarce && (double)paid / units > goods.UnitCost)
            {
                goods.SoldUnits += units;
                goods.SaleGold += paid;
            }
        }

        internal static long EligibleValue(QuietFreightVisit visit)
        {
            if (visit?.Leg?.Cargo == null) return 0;
            double value = 0;
            foreach (var goods in visit.Leg.Cargo.Values)
            {
                long units = Math.Min(goods.Units, goods.SoldUnits - goods.BoughtBack);
                if (units > 0) value += goods.SaleGold * (units / (double)goods.SoldUnits);
            }
            return (long)Math.Floor(value);
        }

        private static bool Matches(MobileParty party, Town town, QuietFreightLeg leg)
            => party?.CaravanPartyComponent?.Owner?.Clan?.StringId == leg.Sponsor
                && town.OwnerClan?.StringId == leg.DestinationClan && leg.Sponsor != leg.DestinationClan;

        internal static void Settle(QuietTownTradeState state, QuietTradeMarket market, QuietFreightVisit visit,
            MobileParty party, Town town, WarEconomyOptions options)
        {
            if (visit?.Leg == null) return;
            var leg = visit.Leg;
            int amount = 0;
            if (town != null && options.QuietTradeEnabled && ReignNpcCaravanInvestments.IsSponsored(party)
                && ReignQuietTownTrade.CanBonusAt(party, town, options) && Matches(party, town, leg))
            {
                long value = EligibleValue(visit);
                if (value >= Math.Max(1, state.MedianSell * options.QuietTradeMeaningfulFraction))
                    amount = (int)Math.Max(0, Math.Min(leg.Reserved, Math.Min(int.MaxValue - (long)party.PartyTradeGold,
                        Math.Floor(value * visit.DistanceWeight * options.QuietFreightRebateRate))));
            }
            if (amount > 0)
            {
                int prior = party.PartyTradeGold;
                try
                {
                    party.PartyTradeGold = prior + amount;
                    if (party.PartyTradeGold != prior + amount)
                        throw new InvalidOperationException("Native freight wallet credit could not be verified.");
                    market.FreightPaid += amount;
                    state.FreightPaid += amount;
                    state.FreightPaidVisits++;
                }
                catch (Exception ex)
                {
                    if (party.PartyTradeGold == prior + amount) party.PartyTradeGold = prior;
                    state.FreightFailures++;
                    ReignLog.Warn("Quiet-town freight wallet credit failed: " + ex.GetType().Name);
                    amount = 0;
                }
            }
            Refund(state, leg, leg.Reserved - amount);
        }

        internal static void Cancel(QuietTownTradeState state, string partyKey)
        {
            if (state.FreightLegs.TryGetValue(partyKey, out var leg))
            {
                state.FreightLegs.Remove(partyKey);
                Refund(state, leg, leg.Reserved);
            }
            if (state.OpenVisits.TryGetValue(partyKey, out var visit) && visit.Freight?.Leg != null)
            {
                leg = visit.Freight.Leg;
                Refund(state, leg, leg.Reserved);
                visit.Freight = null;
            }
        }

        internal static void Reconcile(QuietTownTradeState state, int day)
        {
            foreach (var row in state.FreightLegs.Where(row => day - row.Value.QuoteDay > MaxLegDays).ToArray())
                Cancel(state, row.Key);
            foreach (var row in state.FreightRefunds.ToArray())
                PayRefund(state, row.Key, row.Value);
        }

        private static void Refund(QuietTownTradeState state, QuietFreightLeg leg, int amount)
        {
            if (amount <= 0) return;
            state.FreightRefunds.TryGetValue(leg.Destination, out long pending);
            state.FreightRefunds[leg.Destination] = pending + amount;
            PayRefund(state, leg.Destination, pending + amount);
        }

        private static void PayRefund(QuietTownTradeState state, string destination, long pending)
        {
            var town = Settlement.Find(destination)?.Town;
            if (town == null) return;
            int pool = town.TradeTaxAccumulated;
            int payable = (int)Math.Max(0, Math.Min(pending, int.MaxValue - (long)pool));
            if (payable <= 0 || !TrySetTariff(town, pool, pool + payable)) return;
            if (payable == pending) state.FreightRefunds.Remove(destination);
            else state.FreightRefunds[destination] = pending - payable;
        }

        private static bool TrySetTariff(Town town, int before, int after)
        {
            try
            {
                town.TradeTaxAccumulated = after;
                return town.TradeTaxAccumulated == after;
            }
            catch (Exception ex)
            {
                if (town.TradeTaxAccumulated == after) town.TradeTaxAccumulated = before;
                ReignLog.Warn("Quiet-town freight tariff transfer failed: " + ex.GetType().Name);
                return false;
            }
        }
    }
}
