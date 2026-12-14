# Platform module (client)

Mod entry point and shared runtime. `SubModule.cs` (behaviour and Harmony registration), the core of the `ReignServerClient` HTTP client, settings, compatibility shims, campaign preparation and the main AI campaign behaviour.

> Generated from the source tree on 2026-11-17 and checked by hand. `reign.modules.json` stays authoritative for ownership and validation routing; `docs/agent/ARCHITECTURE.md` describes the current structure and its direction.

The HTTP transport passes opted-in chat streams to [DialoguePreview](Integration/Network/DialoguePreview.cs).
The observer receives an activity signal with no model text. It belongs to one current request and
is removed when that turn ends. Normal JSON responses continue through the standard body reader.

## Layout

Network owns HTTP framing and timeouts. Requests owns endpoint calls and payload assembly. Contracts groups response and request models by feature. Runtime owns main-thread dispatch, logging and campaign readiness. Only the view creates a pending chat line.

| Folder | C# files |
|---|---|
| `(root)` | 1 |
| `Campaign` | 5 |
| `Compatibility` | 5 |
| `Domain` | 2 |
| `Integration` | 1 |
| `Integration/Compatibility` | 2 |
| `Integration/Contracts` | 4 |
| `Integration/Network` | 5 |
| `Integration/Runtime` | 4 |
| `Integration/Requests` | 12 |
| `Runtime` | 4 |
| `Settings` | 1 |

The integration namespace stays stable across the Network, Requests, Contracts and Runtime folders.

## Public surface

- Campaign behaviours deriving from `CampaignBehaviorBase` (all registered in `Platform/SubModule.cs`): `ReignAICampaignBehavior`, `ReignCampaignPreparationCampaignBehavior`.
- `ReignServerClient` partial files (server routes for this module): `Integration/Requests/ReignLiveTestClient.cs`, `Integration/Requests/ReignRulerClient.cs`, `Integration/Requests/ReignServerClient.Banter.cs`, `Integration/Requests/ReignServerClient.cs`, `Integration/Requests/ReignXpClient.cs`.
- Other server clients: `Integration/Requests/ReignInitializationServerClient.cs`.
- `AIEventsSettings.Instance` stays a static adapter (not in the registry).
- Behaviours registered in `ReignServices` (their `Instance` property forwards to the slot): `ReignAICampaignBehavior`, `ReignCampaignPreparationCampaignBehavior`.
- `Runtime/ReignServices.cs`: the typed static service registry for every client behaviour that used a static `Instance`. Each behaviour writes its slot where it used to set `Instance`; nothing fills or clears slots on game start or end.

## Dependencies

Other client modules whose types this module references, most-used first: WorldSimulation (77), Characters (49), Portraits (23), Dialogue (21), Diplomacy (21), Court (19), Persistence (10), Relationships (9), Reputation (7), Arena (7), Government (7), UI (6), Rebellion (2), KingdomEvents (1), Spymaster (1).

Counts are approximate: distinct type names referenced per file, matched by name and summed. They show coupling, not a layering rule.

## In-game test harness shipped in this module

These files belong to the test harness and are compiled into the mod today (ARCHITECTURE.md, restructuring direction step 3 moves them out of the product): `Integration/Requests/ReignLiveTestClient.cs`.
