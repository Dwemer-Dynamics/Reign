# WorldSimulation module (client)

World simulation. World actions and the action gauntlet, arrests, campaign commands, combat, economy, news, party agency, rulers and world history.

> Generated from the source tree on 2026-11-17 and checked by hand. `reign.modules.json` stays authoritative for ownership and validation routing; `docs/agent/ARCHITECTURE.md` describes the current structure and its direction.

## Layout

| Folder | C# files |
|---|---|
| `Actions` | 11 |
| `Arrests` | 6 |
| `Campaign` | 4 |
| `Campaign/Testing` | 31 |
| `CampaignCommands` | 7 |
| `Combat` | 1 |
| `Domain` | 4 |
| `Economy` | 23 |
| `Economy/Military` | 11 |
| `Economy/Trade` | 5 |
| `Events` | 5 |
| `Integration` | 8 |
| `News` | 4 |
| `PartyAgency` | 7 |
| `Rulers` | 7 |
| `Runtime` | 6 |
| `UI` | 1 |
| `UI/ViewModels` | 2 |
| `World` | 6 |
| `World/Actions` | 11 |
| `World/Negotiation` | 5 |
| `World/Trade` | 5 |

Namespaces in use: `Reign.Client.WorldSimulation.Economy (26)`, `Reign.Client.WorldSimulation.World (21)`, `Reign.Client.WorldSimulation.Campaign (16)`, `Reign.Client.WorldSimulation.Actions (10)`, `Reign.Client.WorldSimulation.PartyAgency (6)`, `Reign.Client.WorldSimulation.Rulers (6)`, `Reign.Client.WorldSimulation.CampaignCommands (5)`, `Reign.Client.WorldSimulation.Integration (5)`, `Reign.Client.WorldSimulation.Runtime (5)`, `Reign.Client.WorldSimulation.Domain (4)`, `Reign.Client.WorldSimulation.Events (4)`, `Reign.Client.WorldSimulation.News (4)`, `Reign.Client.WorldSimulation.UI (3)`, `Reign.Client.World (2)`, `Reign.Client.WorldSimulation.Arrests (2)`, `Reign.Client.Actions (1)`, `Reign.Client.Campaign (1)`, `Reign.Client.Events (1)`, `Reign.Client.PartyAgency (1)`, `Reign.Client.Platform.Integration (1)`, `Reign.Client.WorldSimulation.Combat (1)`.

## Public surface

- Campaign behaviours deriving from `CampaignBehaviorBase` (all registered in `Platform/SubModule.cs`): `ReignAgreementBehavior`, `ReignArrestCampaignBehavior`, `ReignCampaignCommandBehavior`, `ReignEconomyCampaignBehavior`, `ReignFollowCampaignBehavior`, `ReignGoldTransferService`, `ReignNewsCampaignBehavior`, `ReignPersonalItemService`, `ReignRulerCampaignBehavior`, `ReignSocialEventsCampaignBehavior`, `ReignTemporaryPartyGuestCampaignBehavior`, `ReignWorldHistoryCampaignBehavior`.
- Harmony patch classes: `DaysInSeasonPatch`, `DaysInYearPatch`, `ElapsedYearsPatch`, `GetDayOfSeasonPatch`, `GetDayOfYearPatch`, `GetSeasonOfYearPatch`, `GetWeekOfSeasonPatch`, `GetYearPatch`, `HeroAgePatch`, `HeroBirthDayPatch`, `MapDatePatch`, `RemainingYearsPatch`, `ToYearsPatch`.
- `ReignServerClient` partial files (server routes for this module): `Integration/ReignCampaignCommandClient.cs`, `Integration/ReignSocialEventClient.cs`, `Integration/ReignWorldHistoryClient.cs`, `Integration/ReignWorldTestClient.cs`, `News/ReignNewsClient.cs`.
- Behaviours registered in `ReignServices` (their `Instance` property forwards to the slot): `ReignAgreementBehavior`, `ReignArrestCampaignBehavior`, `ReignCampaignCommandBehavior`, `ReignEconomyCampaignBehavior`, `ReignFollowCampaignBehavior`, `ReignGoldTransferService`, `ReignNewsCampaignBehavior`, `ReignPersonalItemService`, `ReignRulerCampaignBehavior`, `ReignSocialEventsCampaignBehavior`, `ReignTemporaryPartyGuestCampaignBehavior`, `ReignWorldHistoryCampaignBehavior`.
- `Domain/ICourtWorldBridge.cs`: everything World Simulation needs from Court, reached through `ReignServices.CourtWorld` (null when Court is absent). `Domain/ReignHouseholdClanMigration.cs`: a flag Court sets during household clan migration. Product code in this module names no Court or Spymaster type; only the test hosts listed below do.
- Types registered with the save definer (identity must not change without save compatibility): `ReignArrestCase`, `ReignNegotiatedActionRecord`, `ReignTemporaryPartyGuestRecord`, `ReignWorldActionRecord`, `SocialEventRecord`.

## Dependencies

Other client modules whose types this module references, most-used first: Platform (95), Characters (83), Diplomacy (42), Dialogue (42), Court (36), Rebellion (24), Government (18), Persistence (17), Arena (15), Relationships (13), Portraits (10), Spymaster (6), KingdomEvents (5), Reputation (4), UI (3).

Counts are approximate: distinct type names referenced per file, matched by name and summed. They show coupling, not a layering rule.

## In-game test harness shipped in this module

These files belong to the test harness and are compiled into the mod today (ARCHITECTURE.md, restructuring direction step 3 moves them out of the product): `Arrests/ReignArrestTestHost.cs`, `Campaign/Testing/ReignActionGauntlet.cs`, `Campaign/Testing/ReignLiveInteractionCampaignCommandHost.cs`, `Campaign/Testing/ReignLiveInteractionGauntletFixtures.cs`, `Campaign/Testing/ReignLiveInteractionNativeUiCalibrationHost.cs`, `Campaign/Testing/ReignLiveInteractionPartyAgencyFixtures.cs`, `Campaign/Testing/ReignLiveInteractionPassiveWorldHost.cs`, `Campaign/Testing/ReignLiveInteractionPersonalGossipHost.cs`, `Campaign/Testing/ReignLiveInteractionStructuredActionHost.cs`, `Campaign/Testing/ReignLiveInteractionTestHost.cs`, `Campaign/Testing/ReignLiveInteractionUiCalibrationHost.cs`, `Economy/Trade/ReignNpcCaravanTestHost.cs`, `Economy/Military/ReignRaidFoodTestHost.cs`, `Economy/ReignWarEconomyNavalTestHost.cs`, `Economy/ReignWarEconomyTestHost.cs`, `Integration/ReignWorldTestClient.cs`, `Rulers/ReignRulerFixtures.cs`, `Rulers/ReignRulerPrisonerFixtures.cs`.
