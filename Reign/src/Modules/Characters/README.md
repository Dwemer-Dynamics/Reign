# Characters module (client)

Hero identity and character life. Hero profiles and identity sync, family, character knowledge, wanderers, NPC lives and storylines, tavern houses, notables, and the character editor.

> Generated from the source tree on 2026-11-17 and checked by hand. `reign.modules.json` stays authoritative for ownership and validation routing; `docs/agent/ARCHITECTURE.md` describes the current structure and its direction.

## Layout

| Folder | C# files |
|---|---|
| `Actions` | 1 |
| `Campaign` | 4 |
| `Campaign/Duels` | 7 |
| `Campaign/Family` | 4 |
| `Campaign/Knowledge` | 4 |
| `Campaign/NpcLives` | 11 |
| `Campaign/Residents` | 9 |
| `Campaign/Tavern` | 3 |
| `Campaign/Testing` | 4 |
| `Domain` | 1 |
| `Family` | 4 |
| `Integration` | 7 |
| `Knowledge` | 1 |
| `UI` | 4 |
| `World` | 1 |

Namespaces in use: `Reign.Client.Characters.Campaign (39)`, `Reign.Client.Characters.Integration (7)`, `Reign.Client.WorldSimulation.Campaign (4)`, `Reign.Client.Characters.Family (3)`, `Reign.Client.Characters.UI (2)`, `Reign.Client.Characters.Actions (1)`, `Reign.Client.Characters.Domain (1)`, `Reign.Client.Characters.World (1)`, `Reign.Client.Family (1)`, `Reign.Client.Knowledge (1)`, `Reign.Client.UI (1)`.

## Public surface

- Campaign behaviours deriving from `CampaignBehaviorBase` (all registered in `Platform/SubModule.cs`): `ReignCharacterEditorCampaignBehavior`, `ReignCharacterKnowledgeCampaignBehavior`, `ReignEncounteredResidentsCampaignBehavior`, `ReignFamilyCampaignBehavior`, `ReignNativeStartingAgeCampaignBehavior`, `ReignNpcLivesBehavior`, `ReignRecruitedNotableCampaignBehavior`, `ReignStartingChildrenCampaignBehavior`, `ReignTavernHouseCampaignBehavior`, `ReignWandererPopulationCampaignBehavior`.
- Harmony patch classes: `NpcMeetingCharacterStayPatch`, `NpcMeetingPartySpawnPatch`, `NpcMeetingPartyStayPatch`, `ReignNpcStoryRescuePrisonerPatch`.
- `ReignServerClient` partial files (server routes for this module): `Integration/ReignCharacterEditorClient.cs`, `Integration/ReignNpcLivesClient.cs`, `Integration/ReignNpcStoryClient.cs`, `Integration/ReignTavernHouseClient.cs`, `Integration/ReignTownNotableProfileClient.cs`, `Integration/ReignWandererClient.cs`.
- Behaviours registered in `ReignServices` (their `Instance` property forwards to the slot): `ReignCharacterEditorCampaignBehavior`, `ReignCharacterKnowledgeCampaignBehavior`, `ReignEncounteredResidentsCampaignBehavior`, `ReignFamilyCampaignBehavior`, `ReignNpcLivesBehavior`, `ReignStartingChildrenCampaignBehavior`, `ReignTavernHouseCampaignBehavior`, `ReignWandererPopulationCampaignBehavior`.
- Types registered with the save definer (identity must not change without save compatibility): `ReignCharacterKnowledgeRecord`, `ReignConceptionRecord`, `ReignParentageRecord`.

## Dependencies

Other client modules whose types this module references, most-used first: WorldSimulation (77), Platform (58), Dialogue (23), Persistence (16), Relationships (8), Portraits (7), Arena (6), Diplomacy (4), Rebellion (2), UI (1).

Counts are approximate: distinct type names referenced per file, matched by name and summed. They show coupling, not a layering rule.

## In-game test harness shipped in this module

These files belong to the test harness and are compiled into the mod today (ARCHITECTURE.md, restructuring direction step 3 moves them out of the product): `Campaign/Testing/ReignEncounteredResidentNativeTestHost.cs`, `Campaign/Testing/ReignNpcLivesAnnouncementFixture.cs`, `Campaign/Testing/ReignNpcLivesComposerFixture.cs`, `Campaign/Testing/ReignNpcLivesTestHost.cs`.
