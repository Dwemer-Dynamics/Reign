# Spymaster module (client)

The reputation screen offers spreading or embellishing an investigated report.
The player chooses a numbered version and an audience. A confirmed server
quote is rechecked on the game thread before the native treasury debit.
Mission completion and report recovery reuse the original operation ID.

Spymaster. The spymaster court office: missions, reports and their UI. Compiled out with Court when `ExcludeCourt=true`.

> Generated from the source tree on 2026-11-17 and checked by hand. `reign.modules.json` stays authoritative for ownership and validation routing; `docs/agent/ARCHITECTURE.md` describes the current structure and its direction.

## Layout

| Folder | C# files |
|---|---|
| `Campaign` | 8 |
| `UI` | 2 |
| `Integration` | 1 |

Namespaces in use: `Reign.Client.Spymaster.Campaign (6)`, `Reign.Client.Court.Campaign (2)`, `Reign.Client.Spymaster.UI (2)`, `Reign.Client.Spymaster.Integration (1)`, `Reign.Client.WorldSimulation.Campaign (1)`.

## Public surface

- Extends behaviours owned by another module through `partial class`: `ReignCourtCampaignBehavior` (Court).
- Other server clients: `Integration/ReignSpymasterServerClient.cs`.

## Dependencies

Other client modules whose types this module references, most-used first: Court (22), WorldSimulation (7), Characters (6), Platform (5), UI (1), Rebellion (1), Portraits (1).

Counts are approximate: distinct type names referenced per file, matched by name and summed. They show coupling, not a layering rule.

## In-game test harness shipped in this module

These files belong to the test harness and are compiled into the mod today (ARCHITECTURE.md, restructuring direction step 3 moves them out of the product): `Campaign/ReignLiveInteractionSpymasterHost.cs`, `Campaign/ReignSpymasterGovernmentCertificationFixture.cs`, `Campaign/ReignSpymasterInGameTests.cs`, `Campaign/ReignSpymasterOrganicInGameTests.cs`, `Campaign/ReignSpymasterTestRuntime.cs`.
