using System;
using System.Collections.Generic;
using System.Linq;
using Reign.Core.Contracts.Economy;
using Reign.Client.Platform.Integration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignQuietFreight
    {
        private const int MaxGoodsPerVisit = 128;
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

        internal sealed class Forecast
        {
            internal double Net;
            internal long SaleValue;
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
                if (price <= 0) continue;
                int units = (int)Math.Min(row.Amount, Math.Min(carried.Units, cash / price));
                if (units <= 0) continue;
                long value = (long)units * price;
                cash -= value;
                forecast.Net += value - units * carried.UnitCost;
                forecast.SaleValue += value;
            }
            return forecast;
        }

        internal static bool MeetsNearbyReturn(double estimatedNet, double travelDays, double referencePerDay, bool longer)
        {
            if (double.IsNaN(estimatedNet) || double.IsInfinity(estimatedNet) || travelDays <= 0
                || double.IsNaN(referencePerDay) || double.IsInfinity(referencePerDay)) return false;
            double target = Math.Max(1, Math.Max(0, referencePerDay) * travelDays * (longer ? 1 + LongerRoutePremium : 1));
            return estimatedNet >= target;
        }

        internal static long RebateAmount(long saleValue, double distanceWeight, WarEconomyOptions options) =>
            (long)Math.Floor(Math.Max(0, saleValue) * distanceWeight * options.QuietFreightRebateRate);

        internal static int TariffContribution(int amount, int tariffPool, int townCommittedToday, WarEconomyOptions options)
        {
            double tariffBudget = Math.Floor((tariffPool + (long)townCommittedToday) * TownTariffShare) - townCommittedToday;
            int townRemaining = options.QuietFreightTownDailyCap - townCommittedToday;
            return (int)Math.Max(0, Math.Min(Math.Min(amount, tariffBudget), Math.Min(townRemaining, tariffPool)));
        }

        internal static void Depart(QuietTownTradeState state, string partyKey, MobileParty party,
            Settlement origin, WarEconomyOptions options)
        {
            if (state.FreightLegs.TryGetValue(partyKey, out var previous))
            {
                state.FreightLegs.Remove(partyKey);
                Refund(state, previous, previous.Reserved);
            }
            if (!options.QuietTradeEnabled || options.QuietFreightRebateRate <= 0
                || !ReignNpcCaravanInvestments.IsSponsored(party)) return;
            string sponsor = party.CaravanPartyComponent?.Owner?.Clan?.StringId;
            if (sponsor == null) return;
            float speed = party.Speed;
            if (!(speed > 0)) speed = TaleWorlds.CampaignSystem.Campaign.Current.EstimatedAverageLordPartySpeed;
            if (!(speed > 0) || float.IsInfinity(speed)) return;

            state.FreightLegs[partyKey] = new QuietFreightLeg { Origin = origin.StringId,
                Sponsor = sponsor, DepartedDay = CampaignTime.Now.ToDays, DepartureSpeed = speed };
            state.FreightDepartures++;
        }

        internal static double TripWeight(double directDays, double elapsedDays, WarEconomyOptions options) =>
            directDays > 0 && elapsedDays > 0 ? DistanceWeight(Math.Min(directDays, elapsedDays), options) : 0;

        internal static QuietFreightVisit Arrive(QuietTownTradeState state, string partyKey, MobileParty party,
            Town town, WarEconomyOptions options)
        {
            if (!state.FreightLegs.TryGetValue(partyKey, out var leg)) return null;
            state.FreightLegs.Remove(partyKey);
            Refund(state, leg, leg.Reserved);
            double elapsed = CampaignTime.Now.ToDays - leg.DepartedDay;
            if (leg.DepartedDay < 0 || elapsed <= options.QuietTravelStartDays || elapsed > MaxLegDays
                || !options.QuietTradeEnabled || options.QuietFreightRebateRate <= 0
                || party.CaravanPartyComponent?.Owner?.Clan?.StringId != leg.Sponsor
                || !ReignQuietTownTrade.CanRebateAt(party, town, options)) return null;
            if (!(leg.DepartureSpeed > 0) || string.IsNullOrEmpty(leg.Origin)) return null;
            var origin = Settlement.Find(leg.Origin);
            if (origin == null || origin == town.Settlement) return null;

            var destination = town.Settlement;
            var distances = TaleWorlds.CampaignSystem.Campaign.Current.Models.MapDistanceModel;
            float distance = distances.GetDistance(origin, destination, false, false, party.NavigationCapability);
            if (party.HasNavalNavigationCapability && (origin.HasPort || destination.HasPort))
            {
                float portDistance = distances.GetDistance(origin, destination, origin.HasPort, destination.HasPort,
                    party.NavigationCapability);
                if (portDistance > 0 && (!(distance > 0) || portDistance < distance)) distance = portDistance;
            }
            if (float.IsInfinity(distance) || distance == float.MaxValue) return null;
            double weight = TripWeight(distance / (leg.DepartureSpeed * 24d), elapsed, options);
            if (weight <= 0) return null;

            var inventory = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in party.ItemRoster)
            {
                string item = row.EquipmentElement.Item?.StringId;
                if (item == null || row.Amount <= 0) continue;
                inventory.TryGetValue(item, out int units);
                inventory[item] = units + row.Amount;
            }
            if (inventory.Count == 0) return null;
            state.FreightArrivals++;
            return new QuietFreightVisit { DistanceWeight = weight, IncomingInventory = inventory };
        }

        internal static void ObserveSale(QuietFreightVisit visit, string item, int units, long paid)
        {
            if (visit?.IncomingInventory == null || units <= 0 || paid <= 0
                || !visit.IncomingInventory.TryGetValue(item, out int carried)) return;
            int delivered = Math.Min(carried, units);
            if (delivered == carried) visit.IncomingInventory.Remove(item);
            else visit.IncomingInventory[item] = carried - delivered;
            visit.SaleGold += (long)Math.Floor(paid * (delivered / (double)units));
        }

        internal static void PaySale(QuietTownTradeState state, QuietTradeMarket market, QuietFreightVisit visit,
            MobileParty party, Town town, int day, WarEconomyOptions options)
        {
            int wallet = party.PartyTradeGold;
            long outstanding = RebateAmount(visit.SaleGold, visit.DistanceWeight, options) - visit.Paid;
            int amount = (int)Math.Max(0, Math.Min(outstanding, int.MaxValue - (long)wallet));
            if (amount == 0) return;

            int pool = town.TradeTaxAccumulated;
            int committed = market.FreightDay == day ? market.FreightCommittedToday : 0;
            int townShare = TariffContribution(amount, pool, committed, options);
            if (townShare > 0 && !TrySetTariff(town, pool, pool - townShare))
            {
                state.FreightFailures++;
                townShare = 0;
            }
            try
            {
                party.PartyTradeGold = wallet + amount;
                if (party.PartyTradeGold != wallet + amount)
                    throw new InvalidOperationException("Native freight wallet credit could not be verified.");
            }
            catch (Exception ex)
            {
                if (party.PartyTradeGold == wallet + amount) party.PartyTradeGold = wallet;
                if (townShare > 0) RefundTown(state, town.Settlement.StringId, townShare);
                state.FreightFailures++;
                ReignLog.Warn("Long-haul freight wallet credit failed: " + ex.GetType().Name);
                return;
            }

            if (visit.Paid == 0) state.FreightPaidVisits++;
            visit.Paid += amount;
            market.FreightDay = day;
            market.FreightCommittedToday = committed + townShare;
            market.FreightPaid += amount;
            state.FreightPaid += amount;
            state.FreightTariffPaid += townShare;
            state.FreightSubsidyPaid += amount - townShare;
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
            foreach (var row in state.FreightLegs.Where(row => row.Value.Reserved > 0 || day - row.Value.DepartedDay > MaxLegDays).ToArray())
                Cancel(state, row.Key);
            foreach (var row in state.FreightRefunds.ToArray())
                PayRefund(state, row.Key, row.Value);
        }

        internal static void CloseVisit(QuietTownTradeState state, QuietFreightVisit visit)
        {
            if (visit?.Leg != null) Refund(state, visit.Leg, visit.Leg.Reserved);
        }

        private static void Refund(QuietTownTradeState state, QuietFreightLeg leg, int amount) =>
            RefundTown(state, leg.Destination, amount);

        private static void RefundTown(QuietTownTradeState state, string destination, int amount)
        {
            if (amount <= 0 || string.IsNullOrEmpty(destination)) return;
            state.FreightRefunds.TryGetValue(destination, out long pending);
            state.FreightRefunds[destination] = pending + amount;
            PayRefund(state, destination, pending + amount);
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
