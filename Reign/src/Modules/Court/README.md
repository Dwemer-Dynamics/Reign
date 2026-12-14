# Court module (client)

Castle court life. Courts and court life, nobles and visitors, ruler/noble/international dockets, patronage, capital ambassadors, family chambers, the training yard and the war council.

> Generated from the source tree on 2026-11-17 and checked by hand. `reign.modules.json` stays authoritative for ownership and validation routing; `docs/agent/ARCHITECTURE.md` describes the current structure and its direction.

## Layout

| Folder | C# files |
|---|---|
| `Campaign` | 13 |
| `Campaign/Administration` | 6 |
| `Campaign/Dockets` | 8 |
| `Campaign/Life` | 6 |
| `Campaign/Testing` | 13 |
| `FamilyChambers` | 2 |
| `FamilyChambers/UI` | 3 |
| `Integration` | 8 |
| `TrainingYard` | 4 |
| `UI` | 11 |
| `UI/ViewModels` | 15 |
| `UI/Widgets` | 3 |
| `WarCouncil` | 1 |

Namespaces in use: `Reign.Client.Court.Campaign (33)`, `Reign.Client.Court.UI (25)`, `Reign.Client.Court.Integration (8)`, `Reign.Client.WorldSimulation.Campaign (5)`, `Reign.Client.Court.FamilyChambers (4)`, `Reign.Client.UI (4)`, `Reign.Client.Court.TrainingYard (3)`, `Reign.Client.Court (2)`, `Reign.Client.Court.WarCouncil (1)`, `Reign.Client.Platform.Integration (1)`.

## Public surface

- Campaign behaviours deriving from `CampaignBehaviorBase` (all registered in `Platform/SubModule.cs`): `ReignCourtCampaignBehavior`, `ReignCourtNobleCampaignBehavior`, `ReignFamilyChambersCampaignBehavior`, `ReignTrainingYardCampaignBehavior`, `ReignWarCouncilCampaignBehavior`.
- `ReignServerClient` partial files (server routes for this module): `Campaign/Life/ReignPatronageHistory.cs`, `Integration/ReignFamilyVisitClient.cs`.
- Other server clients: `Integration/ReignCastleSceneClient.cs`, `Integration/ReignCourtServerClient.cs`, `Integration/ReignInternationalCourtClient.cs`, `Integration/ReignRulerPetitionSceneClient.cs`.
- Behaviours registered in `ReignServices` (their `Instance` property forwards to the slot): `ReignCourtCampaignBehavior`, `ReignCourtNobleCampaignBehavior`, `ReignFamilyChambersCampaignBehavior`, `ReignWarCouncilCampaignBehavior`.
- `ReignCourtCampaignBehavior` implements World Simulation's `ICourtWorldBridge` explicitly (`Campaign/ReignCourtWorldBridge.cs`) and publishes it as `ReignServices.CourtWorld`; Court depends on World Simulation, not the reverse.
- Types registered with the save definer (identity must not change without save compatibility): `AmbassadorPosting`, `CapitalAmbassadorTestLedger`, `CastleBathHistoryRecord`, `CastleRoomSessionRecord`, `CourtAgendaItem`, `CourtCounterSample`, `CourtDecisionOption`, `CourtMatter`, `CourtObligation`, `CourtOfficeAssignment`, `CourtPlot`, `CourtRegentAssignment`, `CourtSession`, `FamilyChambersSessionRecord`, `ForeignAmbassadorPosting`, `IntelligenceOperation`, `KingdomCapitalDesignation`.

## Dependencies

Other client modules whose types this module references, most-used first: Platform (68), WorldSimulation (65), Dialogue (40), Characters (36), Portraits (23), UI (18), Rebellion (14), Arena (8), Government (7), Persistence (7), Diplomacy (6), Spymaster (5), Relationships (5).

Counts are approximate: distinct type names referenced per file, matched by name and summed. They show coupling, not a layering rule.

## In-game test harness shipped in this module

These files belong to the test harness and are compiled into the mod today (ARCHITECTURE.md, restructuring direction step 3 moves them out of the product): `Campaign/Testing/ReignCapitalAmbassadorInGameTests.cs`, `Campaign/Testing/ReignCourtLifeCaptiveFixture.cs`, `Campaign/Testing/ReignCourtLifeFamilyFixture.cs`, `Campaign/Testing/ReignCourtLifeInGameTests.cs`, `Campaign/Testing/ReignLiveInteractionCapitalAmbassadorHost.cs`, `Campaign/Testing/ReignLiveInteractionCourtHost.cs`, `Campaign/Testing/ReignLiveInteractionCourtLifeHost.cs`, `Campaign/Testing/ReignLiveInteractionRoyalCouncilHost.cs`, `Campaign/Testing/ReignLiveInteractionRulerDocketHost.cs`, `Campaign/Testing/ReignNobleDocketInGameTests.cs`, `Campaign/Testing/ReignRoyalCouncilInGameTests.cs`, `Campaign/Testing/ReignRulerDocketInGameTests.cs`, `Campaign/Testing/ReignRulerDocketLaunchTests.cs`.
