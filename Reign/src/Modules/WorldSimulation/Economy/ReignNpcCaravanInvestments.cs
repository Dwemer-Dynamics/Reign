using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Helpers;
using Newtonsoft.Json.Linq;
using Reign.Shared;
using Reign.Core.Contracts.Economy;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Platform.Integration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.WorldSimulation.Economy
{
    internal static class ReignNpcCaravanInvestments
    {
        private const string HookOwner = "com.bannerlordreign.reign.npccaravaninvestment";
        private static bool _bound;
        private static string _bindingError = "";
        [ThreadStatic] private static LaunchScope _launch;
        private static EconomyCaravanState State => ReignWarEconomyTransactions.State?.CaravanInvestments;

        private sealed class LaunchScope
        {
            internal Hero Owner;
            internal Settlement Town;
            internal EconomyCaravanReceipt Receipt;
            internal MobileParty Party;
            internal bool AmbiguousCreation, SkippedInitialTrade;
            internal bool Matches(MobileParty party) => party?.CaravanPartyComponent?.Owner == Owner
                && party.CaravanPartyComponent.Settlement == Town && party.LeaderHero == null;
        }

        internal static void Install()
        {
            if (_bound) return;
            var harmony = new Harmony(HookOwner);
            try
            {
                var destroy = AccessTools.Method(typeof(DestroyPartyAction), "ApplyInternal", new[] { typeof(PartyBase), typeof(MobileParty) })
                    ?? throw new InvalidOperationException("Native caravan destruction is unavailable.");
                BindInitialTradeVisit(harmony, typeof(CaravansCampaignBehavior));
                BindInitialTradeVisit(harmony, AccessTools.TypeByName("NavalDLC.CampaignBehaviors.ShipUpgradeCampaignBehavior"));
                BindInitialTradeVisit(harmony, ReignEconomyPatches.NavalRecruitmentType);
                harmony.Patch(destroy, transpiler: new HarmonyMethod(typeof(ReignNpcCaravanInvestments), nameof(InsuranceTranspiler)));
                _bound = true;
                _bindingError = "";
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(HookOwner);
                _bindingError = ex.Message;
            }
        }

        private static void BindInitialTradeVisit(Harmony harmony, Type behavior)
        {
            if (behavior == null) return; // War Sails may be disabled.
            var visit = AccessTools.Method(behavior, "OnSettlementEntered", new[] { typeof(MobileParty), typeof(Settlement), typeof(Hero) })
                ?? throw new InvalidOperationException(behavior.Name + " settlement trading callback is unavailable.");
            harmony.Patch(visit, prefix: new HarmonyMethod(typeof(ReignNpcCaravanInvestments), nameof(InitialTradeVisitPrefix)));
        }

        private static bool InitialTradeVisitPrefix(MobileParty __0, Settlement __1)
        {
            var scope = _launch;
            if (scope == null || scope.Party != __0 || scope.Town != __1 || !scope.Matches(__0)) return true;
            // Initial placement is part of formation. Native trade, port ship upgrades and arrival
            // benefits run on later visits, once the sponsoring clan and town have settled the fee.
            scope.SkippedInitialTrade = true;
            return false;
        }

        internal static void OnCreated(MobileParty party)
        {
            var scope = _launch;
            if (scope == null || !scope.Matches(party)) return;
            if (scope.Party != null)
            {
                scope.AmbiguousCreation = true;
                throw new InvalidOperationException("Ambiguous native caravan creation.");
            }
            scope.Party = party;
            scope.Receipt.Party = party.StringId;
            scope.Receipt.NativeId = party.Id.ToString();
        }

        private static IEnumerable<CodeInstruction> InsuranceTranspiler(IEnumerable<CodeInstruction> source)
        {
            var code = source.ToList();
            var pay = AccessTools.Method(typeof(GiveGoldAction), nameof(GiveGoldAction.ApplyBetweenCharacters),
                new[] { typeof(Hero), typeof(Hero), typeof(int), typeof(bool) });
            var matches = code.Where(x => x.Calls(pay)).ToList();
            if (matches.Count != 1) throw new InvalidOperationException("Expected exactly one native insurance award.");
            var call = matches[0];
            var loadParty = new CodeInstruction(OpCodes.Ldarg_1);
            loadParty.labels.AddRange(call.labels);
            loadParty.blocks.AddRange(call.blocks);
            call.labels.Clear();
            call.blocks.Clear();
            code.Insert(code.IndexOf(call), loadParty);
            call.operand = AccessTools.Method(typeof(ReignNpcCaravanInvestments), nameof(PayNativeInsurance));
            return code;
        }

        private static void PayNativeInsurance(Hero giver, Hero receiver, int amount, bool silent, MobileParty party)
        {
            if (Find(party) != null || (_launch?.Matches(party) ?? false)) return;
            GiveGoldAction.ApplyBetweenCharacters(giver, receiver, amount, silent);
        }

        internal static int Fee(Hero sponsor, bool convoy)
            => Fee(sponsor, convoy, ReignWarEconomyPolicy.Options);

        private static int Fee(Hero sponsor, bool convoy, WarEconomyOptions options)
        {
            int price = options.NpcTradePrice(convoy);
            var feat = DefaultCulturalFeats.AseraiTraderFeat;
            return sponsor.Culture.HasFeat(feat) ? TaleWorlds.Library.MathF.Round(price * feat.EffectBonus) : price;
        }

        internal static int InitialTradeGold(bool convoy)
            => NativeCampaign.Current.Models.CaravanModel.GetInitialTradeGold(Hero.MainHero, convoy, false);

        private static bool IsLandedSponsor(Clan clan)
            => clan != null && clan != Clan.PlayerClan && clan.IsNoble && !clan.IsEliminated && !clan.IsMinorFaction
                && !clan.IsUnderMercenaryService && clan.Kingdom != null && clan.Fiefs.Count > 0;

        internal static bool CanSponsor(Clan clan)
            => IsLandedSponsor(clan) && clan.Leader is Hero owner && owner.IsAlive && owner.IsActive && !owner.IsPrisoner
                && owner.Clan == clan && owner.Culture?.CaravanMaster != null
                && owner.HomeSettlement?.OwnerClan?.MapFaction != null;

        internal static bool CanLaunchAt(Clan clan, Settlement town)
            => CanLaunchAt(clan, town, town?.HasPort == true);

        private static bool CanLaunchAt(Clan clan, Settlement town, bool convoy)
            => CanSponsor(clan) && town?.IsTown == true && town.SiegeEvent == null && town.Party.MapEvent == null
                && town.OwnerClan == clan && town.Town.Security >= 40
                && (!convoy || (town.HasPort && ReignWarEconomyNaval.CanFundTradeConvoys))
                && town.Culture.CaravanPartyTemplates.Any(t => t.ShipHulls.Any() == convoy);

        private static Settlement FindTown(Clan clan, bool convoy, IEnumerable<Settlement> towns)
        {
            var owner = clan.Leader;
            return towns.Where(town => CanLaunchAt(clan, town, convoy))
                .OrderByDescending(town => town == owner.HomeSettlement || town == owner.CurrentSettlement)
                .ThenBy(town => town.HasPort)
                .ThenBy(town => ReignKingdomEventRollerCore.StableHash(clan.StringId, 0, town.StringId))
                .ThenBy(town => town.StringId, StringComparer.Ordinal).FirstOrDefault();
        }

        private static IEnumerable<string> ActiveTradeIds(Clan clan, bool convoy, IEnumerable<EconomyCaravanReceipt> sponsorships)
            => clan.Heroes.SelectMany(h => h.OwnedCaravans)
                .Where(c => c.MobileParty?.IsActive == true && c.CanHaveNavalNavigationCapability == convoy)
                .Select(c => c.MobileParty.StringId)
                .Concat(sponsorships.Where(row => row.IsConvoy == convoy).Select(row => row.Party))
                .Distinct(StringComparer.Ordinal);

        private static bool CanUseSlot(EconomyCaravanState state, Clan clan, WarEconomyOptions options, bool convoy, int day,
            IEnumerable<EconomyCaravanReceipt> sponsoredByClan, bool starting = false)
        {
            if (!options.NpcTradeEnabled(convoy) || state.Pending != null
                || state.Quarantined.ContainsKey(clan.StringId))
                return false;

            if (!starting && (state.StartingCaravanPending.Contains(clan.StringId)
                || sponsoredByClan.Any(row => row.Day == day)
                || (state.AvailableDay.TryGetValue(clan.StringId, out int available) && day < available)))
                return false;

            return EconomyCaravanState.HasTradeSlot(ActiveTradeIds(clan, convoy, sponsoredByClan).Count(),
                ActiveTradeIds(clan, !convoy, sponsoredByClan).Count(), options.NpcTradeLimit(convoy));
        }

        private static bool CanFund(Clan clan, int fee, int cashPercent)
            => ReignWarEconomyPolicy.CaravanPriceBelowShare(clan.Gold, fee, cashPercent)
                && ReignWarEconomyPolicy.CanFundCaravan(clan.Gold, fee, cashPercent,
                    ReignWarEconomyTransactions.ClanWages(clan), clan.AutoRecruitmentExpenses);

        internal static void TryInitializeStartingCaravans()
        {
            var state = State;
            if (state == null || state.StartingCaravansInitialized || !CanSeedStartingCaravans(state)) return;
            SeedStartingCaravans(state, (int)Math.Floor(CampaignTime.Now.ToDays));
        }

        private static bool CanSeedStartingCaravans(EconomyCaravanState state)
            => _bound && state.Pending == null && ReignWarEconomyPolicy.Options.NpcTradeEnabled(false)
                && NativeCampaign.Current?.GameStarted == true && !ReignCampaignInitializationGate.IsPending
                && !ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress;

        private static void SeedStartingCaravans(EconomyCaravanState state, int day)
        {
            if (!CanSeedStartingCaravans(state)) return;
            if (state.StartingCaravansInitialized && state.StartingCaravanPending.Count == 0) return;

            var clans = Clan.NonBanditFactions.ToDictionary(clan => clan.StringId, StringComparer.Ordinal);
            state.InitializeStartingCaravans(clans.Values.Where(IsLandedSponsor).Select(clan => clan.StringId));
            var towns = Town.AllTowns.Select(town => town.Settlement).ToLookup(town => town.OwnerClan?.Kingdom);
            var sponsorships = state.Active.Values.ToLookup(row => row.Clan, StringComparer.Ordinal);
            var options = ReignWarEconomyPolicy.Options;
            foreach (string id in state.StartingCaravanPending.OrderBy(id => id, StringComparer.Ordinal).ToArray())
            {
                if (!clans.TryGetValue(id, out var clan) || clan.IsEliminated || ActiveTradeIds(clan, false, sponsorships[id]).Any())
                {
                    state.StartingCaravanPending.Remove(id);
                    continue;
                }

                if (!CanUseSlot(state, clan, options, false, day, sponsorships[id], starting: true)) continue;
                if (!IsLandedSponsor(clan)) continue;
                var town = FindTown(clan, false, towns[clan.Kingdom]);
                if (town != null) TryLaunch(clan, town, day, options, convoy: false, exerciseRollback: false, starting: true);
            }
        }

        internal static void Tick(int day)
        {
            var state = State;
            if (state == null) return;
            // Old saves can contain a pending receipt from a failed synchronous launch. Its
            // wallets may have moved since then, so retain it without replaying the old debit.
            if (_launch == null && state.Pending != null)
                Quarantine(state, state.Pending, state.LastError);
            ReconcileOwners(state, day);
            SeedStartingCaravans(state, day);
            var options = ReignWarEconomyPolicy.Options;
            if (!_bound || state.Pending != null
                || options.NpcTradeDailyBasisPoints <= 0 || (!options.NpcTradeEnabled(false) && !options.NpcTradeEnabled(true)))
                return;
            string campaign = NativeCampaign.Current?.UniqueGameId;
            if (string.IsNullOrEmpty(campaign)) return;

            var townsByRealm = Town.AllTowns.Select(t => t.Settlement)
                .Where(town => town.OwnerClan?.Kingdom != null).ToLookup(town => town.OwnerClan.Kingdom);
            var sponsoredByClan = state.Active.Values.ToLookup(row => row.Clan, StringComparer.Ordinal);
            foreach (var clan in Clan.NonBanditFactions.Where(CanSponsor)
                .OrderBy(c => ReignKingdomEventRollerCore.StableHash(campaign, day, "npc-trade-order|" + c.StringId))
                .ThenBy(c => c.StringId, StringComparer.Ordinal))
            {
                if (state.Pending != null) break;
                if (state.ConsideredDay.TryGetValue(clan.StringId, out int considered) && considered >= day) continue;
                var towns = townsByRealm[clan.Kingdom];
                var clanSponsorships = sponsoredByClan[clan.StringId];
                Settlement land = null, sea = null;
                if (CanUseSlot(state, clan, options, false, day, clanSponsorships) && CanFund(clan, Fee(clan.Leader, false, options), options.NpcTradeCashPercent))
                    land = FindTown(clan, false, towns);
                if (ReignWarEconomyNaval.CanFundTradeConvoys && CanUseSlot(state, clan, options, true, day, clanSponsorships)
                    && CanFund(clan, Fee(clan.Leader, true, options), options.NpcTradeCashPercent))
                    sea = FindTown(clan, true, towns);
                if (land == null && sea == null) continue;
                state.ConsideredDay[clan.StringId] = day;
                uint roll = ReignKingdomEventRollerCore.StableHash(campaign, day, "npc-trade-roll|" + clan.StringId);
                if (roll % 10000 >= options.NpcTradeDailyBasisPoints) continue;
                bool convoy = sea != null && (land == null || roll / 10000 % 2 != 0);
                TryLaunch(clan, convoy ? sea : land, day, options, convoy, exerciseRollback: false);
            }
        }

        internal static MobileParty TryLaunch(Clan clan, Settlement town, int day, bool exerciseRollback = false)
            => TryLaunch(clan, town, day, ReignWarEconomyPolicy.Options, town?.HasPort == true, exerciseRollback);

        private static MobileParty TryLaunch(Clan clan, Settlement town, int day, WarEconomyOptions options,
            bool convoy, bool exerciseRollback, bool starting = false)
        {
            var state = State;
            if (!_bound || state == null || _launch != null || !CanLaunchAt(clan, town, convoy)
                || !CanUseSlot(state, clan, options, convoy, day,
                    state.Active.Values.Where(row => row.Clan == clan.StringId), starting))
                return null;
            Hero owner = clan.Leader;
            int fee = starting ? 0 : Fee(owner, convoy, options);
            if (!starting && (!CanFund(clan, fee, options.NpcTradeCashPercent) || town.Town.Gold > int.MaxValue - fee)) return null;
            int capital = InitialTradeGold(convoy);
            var template = CaravanHelper.GetRandomCaravanTemplate(town.Culture, false, !convoy);
            if (capital <= 0 || template == null || template.ShipHulls.Any() != convoy) return null;

            var receipt = new EconomyCaravanReceipt { Clan = clan.StringId, Payer = owner.StringId,
                Town = town.StringId, Day = day, Fee = fee, Capital = capital, IsConvoy = convoy,
                StartingCaravan = starting, CapitalFundedBySponsor = false, WalletBefore = owner.Gold, MarketBefore = town.Town.Gold };
            var scope = new LaunchScope { Owner = owner, Town = town, Receipt = receipt };
            var existing = new HashSet<MobileParty>(owner.OwnedCaravans.Select(x => x.MobileParty));
            state.Pending = receipt;
            _launch = scope;
            bool debitedSponsor = false, creditedMarket = false;
            try
            {
                var party = CaravanPartyComponent.CreateCaravanParty(owner, town, template, caravanLeader: null);
                if (party == null || scope.Party != party || !scope.Matches(party) || scope.AmbiguousCreation)
                    throw new InvalidOperationException("Native caravan creation did not produce one owned merchant party.");
                if (!scope.SkippedInitialTrade)
                    throw new InvalidOperationException("Native caravan creation did not enter its founding town through the expected trade hook.");
                if (party.ActualClan != clan || !party.IsActive || receipt.NativeId == "0")
                    throw new InvalidOperationException("Native caravan creation did not retain the expected clan and active party identity.");
                if (party.CaravanPartyComponent.CanHaveNavalNavigationCapability != convoy)
                    throw new InvalidOperationException("Native caravan creation did not retain the expected navigation capability.");
                if (party.MemberRoster.GetTroopCount(owner.Culture.CaravanMaster) < 1)
                    throw new InvalidOperationException("Native caravan creation did not retain the expected merchant crew.");
                if (town.Town.Gold != receipt.MarketBefore || owner.Gold != receipt.WalletBefore)
                    throw new InvalidOperationException("A native launch callback changed a wallet before the formation payment.");

                // The factory initializes a trade-active merchant and may inline the default purse write.
                // Set the exact opening balance before any trading, independently of the formation fee.
                if (!party.IsPartyTradeActive)
                    throw new InvalidOperationException("Native caravan trade was not initialized.");
                party.PartyTradeGold = capital;
                if (party.PartyTradeGold != capital)
                    throw new InvalidOperationException("Native caravan could not retain the opening trading purse.");

                if (fee > 0)
                {
                    owner.Gold -= fee;
                    debitedSponsor = owner.Gold == receipt.WalletBefore - fee;
                    if (!debitedSponsor) throw new InvalidOperationException("Native sponsor could not pay the exact formation fee.");
                    town.Town.ChangeGold(fee);
                    creditedMarket = town.Town.Gold == receipt.MarketBefore + fee;
                    if (!creditedMarket) throw new InvalidOperationException("Native market could not receive the exact formation fee.");
                }
                if (exerciseRollback) throw new InvalidOperationException("Controlled interruption after the formation fee.");
                receipt.WalletAfter = owner.Gold;
                receipt.MarketAfter = town.Town.Gold;
                receipt.TradeAfter = party.PartyTradeGold;
                state.Active.Add(receipt.Party, receipt);
                receipt.Status = "active";
                state.Launches++;
                state.FeesPaid += fee;
                state.CapitalSeeded += capital;
                if (starting)
                {
                    state.StartingCaravans++;
                    state.StartingCaravanPending.Remove(receipt.Clan);
                }
                state.LastError = "";
                state.Pending = null;
                return party;
            }
            catch (Exception ex)
            {
                state.LastError = ex.Message;
                try
                {
                    var created = scope.Party;
                    if (created != null && scope.Matches(created) && created.IsActive)
                        DestroyPartyAction.Apply(null, created);
                    if (scope.AmbiguousCreation || (created != null && MobileParty.All.Contains(created))
                        || owner.OwnedCaravans.Any(x => !existing.Contains(x.MobileParty)))
                        throw new InvalidOperationException("Caravan rollback could not prove removal of the new merchant party.");
                    if (town.Town.Gold != receipt.MarketBefore + (creditedMarket ? fee : 0)
                        || owner.Gold != receipt.WalletBefore - (debitedSponsor ? fee : 0))
                        throw new InvalidOperationException("Caravan rollback could not reconcile the launch wallets.");
                    if (creditedMarket) town.Town.ChangeGold(-fee);
                    if (debitedSponsor) owner.Gold += fee;
                    if (owner.Gold != receipt.WalletBefore || town.Town.Gold != receipt.MarketBefore)
                        throw new InvalidOperationException("Caravan rollback did not restore the exact wallets.");
                    receipt.Status = "rolled_back";
                    receipt.Failure = ex.Message;
                    receipt.WalletAfter = owner.Gold;
                    receipt.MarketAfter = town.Town.Gold;
                    state.Record(receipt);
                    state.Pending = null;
                }
                catch (Exception cleanup)
                {
                    receipt.WalletAfter = owner.Gold;
                    receipt.MarketAfter = town.Town.Gold;
                    Quarantine(state, receipt, ex.Message + " Rollback quarantined: " + cleanup.Message);
                }
                return null;
            }
            finally { _launch = null; }
        }

        private static void Quarantine(EconomyCaravanState state, EconomyCaravanReceipt receipt, string error)
        {
            receipt.Status = "quarantined";
            receipt.Failure = error;
            state.LastError = error;
            if (!string.IsNullOrEmpty(receipt.Clan)) state.Quarantined[receipt.Clan] = receipt;
            state.Record(receipt);
            state.Pending = null;
        }

        private static EconomyCaravanReceipt Find(MobileParty party)
            => party != null && State?.Active.TryGetValue(party.StringId, out var row) == true
                && row.NativeId == party.Id.ToString() ? row : null;

        internal static bool IsSponsored(MobileParty party) => Find(party) != null;

        internal static void OnDisbanded(MobileParty party, Settlement settlement)
        {
            var row = Find(party);
            if (row != null) row.Disbanding = true;
        }

        internal static void OnDestroyed(MobileParty party, PartyBase destroyer)
        {
            var row = Find(party);
            if (row == null) return;
            ReignQuietTownTrade.PartyEnded(party);
            row.EndGold = Math.Max(0, party.PartyTradeGold);
            row.EndCargo = party.ItemRoster.Sum(x => x.Amount);
            row.Destroyer = destroyer?.MobileParty?.StringId ?? "";
            Finish(State, row, (int)Math.Floor(CampaignTime.Now.ToDays));
        }

        private static void Finish(EconomyCaravanState state, EconomyCaravanReceipt row, int day)
        {
            row.EndDay = day;
            row.Status = row.Disbanding ? "disbanded" : "lost";
            if (row.Disbanding) state.Disbands++; else state.Losses++;
            state.AvailableDay[row.Clan] = day + (row.Disbanding
                ? ReignWarEconomyPolicy.CaravanDisbandCooldownDays : ReignWarEconomyPolicy.CaravanDefeatCooldownDays);
            state.Active.Remove(row.Party);
            state.Record(row);
        }

        private static void ReconcileOwners(EconomyCaravanState state, int day)
        {
            if (state.Active.Count == 0) return;
            var parties = MobileParty.All.ToLookup(party => party.StringId, StringComparer.Ordinal);
            var clans = Clan.All.ToDictionary(clan => clan.StringId, StringComparer.Ordinal);
            foreach (var row in state.Active.Values.ToList())
            {
                var party = parties[row.Party].FirstOrDefault(candidate => candidate.Id.ToString() == row.NativeId);
                if (party?.CaravanPartyComponent == null || !party.IsActive)
                {
                    Finish(state, row, day);
                    continue;
                }
                if (!clans.TryGetValue(row.Clan, out var clan) || clan.IsEliminated)
                {
                    if (party.MapEvent == null) DestroyPartyAction.Apply(null, party);
                    continue;
                }
                if (!IsLandedSponsor(clan))
                {
                    StandDownTradeParty(party);
                    continue;
                }
                if (clan.Leader != null && clan.Leader.IsAlive && party.MapEvent == null
                    && party.LeaderHero != clan.Leader
                    && party.CaravanPartyComponent.Owner != clan.Leader)
                    CaravanPartyComponent.TransferCaravanOwnership(party, clan.Leader, party.CaravanPartyComponent.Settlement);
            }

            foreach (var sponsorships in state.Active.Values.ToLookup(row => row.Clan, StringComparer.Ordinal))
            {
                if (!clans.TryGetValue(sponsorships.Key, out var clan) || !IsLandedSponsor(clan)) continue;
                var sponsoredIds = new HashSet<string>(sponsorships.Select(row => row.Party), StringComparer.Ordinal);
                int otherParties = clan.Heroes.SelectMany(hero => hero.OwnedCaravans)
                    .Where(merchant => merchant.MobileParty?.IsActive == true && !sponsoredIds.Contains(merchant.MobileParty.StringId))
                    .Select(merchant => merchant.MobileParty.StringId).Distinct(StringComparer.Ordinal).Count();
                int available = Math.Max(0, EconomyCaravanState.ClanTradeLimit - otherParties);
                foreach (var excess in sponsorships.OrderByDescending(row => row.StartingCaravan).ThenBy(row => row.Day)
                    .ThenBy(row => row.Party, StringComparer.Ordinal).Skip(available))
                    StandDownTradeParty(parties[excess.Party].FirstOrDefault(candidate => candidate.Id.ToString() == excess.NativeId));
            }
        }

        private static void StandDownTradeParty(MobileParty party)
        {
            if (party?.IsActive == true && !party.IsDisbanding && !party.IsCurrentlyUsedByAQuest
                && !party.IsCurrentlyAtSea && party.MapEvent == null
                && party.CurrentSettlement?.IsUnderSiege != true && party.CurrentSettlement?.IsUnderRaid != true)
                DisbandPartyAction.StartDisband(party);
        }

        internal static void ObserveRemittance(MobileParty party, Clan clan, int amount)
        {
            var row = Find(party);
            if (row == null || row.Clan != clan.StringId || amount <= 0) return;
            row.Remitted += amount;
            State.Remitted += amount;
        }

        private static IEnumerable<object> FixtureCandidates()
        {
            var towns = Town.AllTowns.Select(t => t.Settlement).ToArray();
            foreach (bool convoy in new[] { false, true })
            {
                var clans = Clan.NonBanditFactions.Where(CanSponsor).OrderBy(c => c.StringId, StringComparer.Ordinal);
                foreach (var candidate in clans.Select(clan => new { clan, town = FindTown(clan, convoy, towns) })
                    .Where(row => row.town != null).Take(16))
                    yield return new { clanId = candidate.clan.StringId, settlementId = candidate.town.StringId, landless = false, convoy };
            }
        }

        internal static JObject Diagnostics(bool detailed)
        {
            var state = State;
            var options = ReignWarEconomyPolicy.Options;
            return new JObject { ["version"] = state?.Version ?? 0, ["formationPricingVersion"] = 2, ["bound"] = _bound,
                ["bindingError"] = _bindingError, ["enabled"] = options.NpcTradeEnabled(false) || options.NpcTradeEnabled(true),
                ["caravansEnabled"] = options.NpcTradeEnabled(false), ["convoysEnabled"] = options.NpcTradeEnabled(true),
                ["convoysAvailable"] = ReignWarEconomyNaval.CanFundTradeConvoys,
                ["launches"] = state?.Launches ?? 0, ["losses"] = state?.Losses ?? 0, ["disbands"] = state?.Disbands ?? 0,
                ["startingCaravansInitialized"] = state?.StartingCaravansInitialized ?? false,
                ["startingCaravans"] = state?.StartingCaravans ?? 0,
                ["startingCaravansPending"] = state?.StartingCaravanPending.Count ?? 0,
                ["combinedClanLimit"] = EconomyCaravanState.ClanTradeLimit,
                ["startingCaravanPendingClans"] = detailed && state != null
                    ? JArray.FromObject(state.StartingCaravanPending.OrderBy(id => id, StringComparer.Ordinal))
                    : new JArray(),
                ["feesPaid"] = state?.FeesPaid ?? 0, ["capitalInvested"] = state?.CapitalInvested ?? 0,
                ["capitalSeeded"] = state?.CapitalSeeded ?? 0, ["remitted"] = state?.Remitted ?? 0,
                ["activeCount"] = state?.Active.Count ?? 0, ["pending"] = state?.Pending != null, ["lastError"] = state?.LastError ?? "",
                ["quarantinedCount"] = state?.Quarantined.Count ?? 0,
                ["quarantined"] = detailed && state != null
                    ? JArray.FromObject(state.Quarantined.OrderBy(pair => pair.Key, StringComparer.Ordinal).Take(128).Select(pair => pair.Value))
                    : new JArray(),
                ["fixtureCandidates"] = detailed ? JArray.FromObject(FixtureCandidates().ToList()) : new JArray(),
                ["active"] = detailed && state != null ? JArray.FromObject(state.Active.Values) : new JArray(),
                ["recent"] = detailed && state != null ? JArray.FromObject(state.Recent) : new JArray() };
        }
    }
}
