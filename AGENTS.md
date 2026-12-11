# Reign project workflow

For substantive work, inspect active same-project task summaries, including worktrees, and current Git status. Read another task's details only for likely overlap. Brief internal coordination with an active same-project task is authorized to establish ownership or a handoff within existing scope; do not resume stopped tasks or assign new work. Recheck shared resources immediately before validation, deployment or campaign operations. Follow [task coordination](docs/agent/TASK_COORDINATION.md) when overlap exists.

Use Reign MCP as the primary project interface where its workspace, source, status, logs, audit, runtime, testing or build tools can inform or perform the work. Check its catalog before an ad hoc route. Retrieve relevant evidence before conclusions; record unavailable, gated or insufficient coverage. Use contextual documentation below rather than loading the entire project.

Complete authorized implementation through appropriate verification and requested deployment. Fix failures caused by the change and continue recoverable work without stopping for another approval at each routine step. Preserve cost, campaign, destructive-action and external-communication gates. With an active goal, follow [continuity procedures](docs/agent/CONTINUITY.md): ordinary popups, transient failures and restarts are recovery work; completion requires the stated verifiable condition.

## Validation and behavioral proof

Standing rule (2026-11-14): normal builds validate the exact changed paths and run only the relevant module/dependency tests plus useful quick checks. Full offline behavioral validation is opt-in only when the user explicitly requests it: use `behavioral`, or the artifact-bound offline verifier under its existing gates. Neither publication, deployment, a broad build profile nor a validator/shared-build change implicitly requests the full behavioral suite. `product` and `all` widen compilation/contract coverage while retaining quick verification. Do not automatically append unrelated behavioral suites to ordinary work.

Already-running MCP hosts may retain the older validation engine. If their validation catalog does not expose `behavioral`, use the fresh canonical `ReignMcp/scripts/reign-validate.ps1` entry point until the host reconnects normally; do not use its old automatic offline selection or restart another task's runtime.

Explicitly requested full validations may take forty minutes or longer. Do not impose an elapsed-time deadline on validation. Retain task ownership, observation, explicit cancellation and cleanup; a healthy run is allowed to finish.

- `reign.modules.json` owns module/dependency/facet routing; `reign-projects.json` owns active projects. Obtain `reign_get_validation_plan` before code edits and use `reign_validate` afterward. Use exact changed paths and the lowest manifest-selected tier; see [validation guidance](docs/agent/VALIDATION.md) when selecting scope or handling failures.
- Use `changed` for ordinary work, `product` for explicit product-wide confidence, and `all` for ecosystem release or manifest-required ownership, routing, shared-build or validator changes. Documentation/roadmap/policy-only changes are Tier 1 no-build plans. Read-only audits need no product build. Missing, unknown or ambiguous paths block; classify them before continuing.
- Query `reign_get_validation_status` before validation and pass the current task UUID as `requestingTaskId`. A snapshot is not a reservation. Never bypass or delete the OS build lease.
- Do not directly invoke `dotnet build`, `dotnet test`, `dotnet restore`, MSBuild, VSTest, project build scripts or verification executables. If MCP transport is unavailable, use `ReignMcp/scripts/reign-validate.ps1`; CI uses the same engine. Direct build repair requires `REIGN_MCP_REPAIR=1` and may target only `ReignMcp`.
- Adding/moving a `.csproj` requires the `all` plan and resolution of every unclassified project. Never classify generated, backup, decompiled or third-party trees as managed source.
- Use deterministic contracts, Verification Lab and feature harnesses for behavioral proof. Expose bounded inputs, observable outputs and isolated state. Offline results do not replace required native Bannerlord or human acceptance.
- Repair or extend a shared MCP/harness capability when proportionate to the current task or its recovery. Preserve its production quality, gates, documentation and tests. Record unrelated future improvements separately; document any necessary fallback and coverage gap.
- Group coherent edits before validation. Reuse successful fingerprint-compatible reports with sufficient coverage; do not rebuild unchanged source or rebuild separately for deployment. Deploy the exact validated artifacts.
- Report the validation profile, tier, duration, fingerprint, report/hygiene paths and material coverage gaps. Compilation alone cannot establish testable behavior or override failed hygiene.

## Testing and campaign safety

`reign.testing.json` owns testing capabilities, profiles, gates, evidence and continuity helpers. When the route is uncertain, query `reign_get_testing_catalog` and use [the testing guide](docs/agent/TESTING_TOOL_GUIDE.md) to select the relevant procedure. A changed tool, command, scenario, profile, gate, isolation rule, evidence schema or cleanup route must update the catalog, owning procedure, applicable help/security documentation and contract coverage in the same change.

For unattended native advancement, use guarded campaign-test MCP tools. Enroll the exact user-provided baseline and objective, then create and verify a task-named disposable copy before advancing time. A save name never proves disposability. At checkpoints, pause native time, wait for quiescence, inspect failures/in-flight work, then save; saving before queues drain is a test failure. Save Sync permits 15 unique states. Default to one rolling checkpoint; milestones require reported capacity. Delete only exact run-owned saves through confirmation-gated cleanup, never the baseline. Retain documented provider, long-running-test and runtime-control gates.

## Server lifecycle

By default ReignServer and its vector worker run inside the launcher's DwemerDistro WSL distro (for example `DwemerAI4Skyrim3`) at `/var/www/html/ReignServer`, managed by DwemerDistro Core: `ddistro_server install|update|repair reign --branch reign|dev|unstable` owns the checkout and database, and `ddistro_reign start|stop|status|prepare|activate|rollback-list|rollback|repair-permissions` owns the runtime. Distro startup starts an activated Reign automatically after the other servers. This layout has no systemd unit, `reignctl` or `reign` Linux user. Alternative layout: a separately registered `ReignServer` WSL distro runs Reign under `reignctl` and `reignserver.service`. The launcher owns distro start/stop and Control Center access. There is no standalone Windows server target. Linux builds use `ReignMcp/scripts/reign-validate.ps1 -LinuxServer` under the same canonical lease; a Linux build report does not replace full validation or runtime probes.

### Linux-only server

ReignServer targets linux-x64. Canonical server verification runs in WSL on Windows using isolated run-owned data and ReignValidation. Windows remains the game client and native portrait renderer platform. Do not recreate standalone Windows server installers or process ownership.

## Working and deploying with ReignServer WSL

- Keep Reign and ReignServer as sibling checkouts. Confirm each origin, branch, HEAD and dirty state; edit server-owned junction targets in ReignServer. Run `ReignServer/scripts/Connect-Repositories.ps1` only when the required links are absent or need verified repair. Compare current branch heads before paired promotion; never assume `unstable`, `dev` and `reign` contain the same work.
- Read the installed `reign-full-deploy` skill for combined/client deployment or `reign-server-wsl-deploy` for server-only deployment when available. The checked-in entry point is the server-owned `ReignServer/scripts/Deploy-LocalWsl.ps1`, accessible through the paired checkout. Resolve paths on the current machine instead of copying another workstation's paths.
- Identify the distro that holds `/var/www/html/ReignServer`: normally the DwemerDistro distro; the dedicated `ReignServer` distro only in the alternative layout, which must have its own WSL registration and virtual disk. Inventory the licensed Bannerlord installation and set `REIGN_BANNERLORD_PATH` to that game directory. The validation and deployment-script defaults are both still `ReignServer`; `REIGN_WSL_DISTRO` also names the validation lease lane, so change it only deliberately, and explicitly pass the same distro when overriding them.
- Check module IDs in both Bannerlord `Modules` and Steam Workshop `content/261550`. Reuse existing dependency modules. Hydrate tracked portrait PNGs through Git LFS and verify `Reign/PortraitCache/shared-portrait-inventory.json`. Keep module staging/backups outside `Modules`, because Bannerlord discovers duplicate `SubModule.xml` files even in hidden backup directories.

### Build once, deploy the validated artifacts

The machine's `%USERPROFILE%/.reign/deployment-source.json` pins the reviewed physical paired roots and durable source/artifact candidate/review receipts. Follow [reviewed deployment source](docs/agent/testing/UI_AND_DEPLOYMENT.md#reviewed-deployment-source): prepare the exact qualified reports/current source, inspect every delta against the previous accepted checkpoint, and promote its hash-bound review before deployment. Deploy never writes authority or chooses a newer-looking checkout. Retained worktree scripts receive no deployment exception. Preserve old sources for recovery; do not delete them to select a release. This is an engineering review within existing task authorization, not an additional user permission gate. Server-only updates may retain the qualified verifier and use only the fresh Linux component report; validator/shared-build changes still require all qualification.

From the Reign checkout, obtain the validation plan/status and use the current task UUID. For a combined product deployment:

```powershell
& .\ReignMcp\scripts\reign-validate.ps1 -Profile product -Restore -RequestingTaskId $env:CODEX_THREAD_ID
& .\ReignMcp\scripts\reign-validate.ps1 -LinuxServer -Restore -RequestingTaskId $env:CODEX_THREAD_ID
```

Use the manifest-selected broader `all` profile when required. That profile needs the licensed Modding Kit for the editor bridge; report an unavailable prerequisite rather than claiming full coverage. Retain the successful product/all validation report and `reign-linux-build-v1` report, then deploy without modifying source or rebuilding:

```powershell
# Set these variables to this checkout, selected distro/game and successful report paths.
& .\ReignServer\scripts\Deploy-LocalWsl.ps1 -Workspace $reignCheckout -ValidationReport $productReport -LinuxBuildReport $linuxReport -Distro $distro -BannerlordPath $gameDirectory
```

`-SkipServer` deploys only the validated Windows client and portrait helper; `-SkipClient` deploys only the validated Linux server and needs only its Linux report. `Deploy-LocalWsl.ps1` currently accepts only the dedicated `ReignServer` distro. In the default DwemerDistro layout, update the server inside the distro with `ddistro_server update reign --branch <channel>` (or `install`/`repair`), or activate a validated `reign-linux-artifact-v1` package with `ddistro_reign activate <package>`; then check `ddistro_reign status`. In the dedicated layout, before server activation install the `reignctl` controls, sync the reviewed server source while preserving `.git`, `data/` and `runtime/`, and run `sudo reignctl prepare` inside that distro. Never deploy a developer checkout by overwriting the whole runtime directory.

### Runtime contract and acceptance

- The server checkout is `/var/www/html/ReignServer`; private settings, campaigns, logs and vectors are in `data/`, and retained executables, dependency environments and models are in `runtime/`. `runtime/current` is a real directory for Windows WSL-share access, with its retained version identified by `runtime/current-version`. The database is lowercase `reign` on PostgreSQL port 5432. PostgreSQL storage and Apache configuration remain in their normal distro locations.
- Windows deployment identity is `%USERPROFILE%/.reign/installation.json`. Preserve its selected distro, module and cache paths; never silently replace another installation. Preserve settings/API keys without printing them. Do not copy Windows DPAPI-encrypted credentials directly into Linux.
- The launcher-facing endpoint is `http://127.0.0.1:8089/health`; Apache proxies to WSL loopback port 5101. The vector worker uses WSL loopback port 5102. For startup and rollback, follow the matching [ReignServer instructions](../ReignServer/AGENTS.md#reignserver-wsl-operations).
- Confirm version/date files agree, deployed artifact hashes match the reports, server health reports the expected version and current database schema, and worker health reports `modelLoaded: true` with 384 dimensions. Allow model warm-up; a successful HTTP status alone is insufficient. Read fresh `data/logs/server.log` and verify Windows access to the installation record's WSL paths.
- Validate stop/start through the managed lifecycle without touching other mod services. A clean-install test uses an isolated disposable distro, records exact source/artifact hashes, and restores the prior machine state. Distinguish this from packaged-installer and launcher click-through tests.
- Report source commits, report paths/fingerprints, deployed hashes, destinations and health results. Deployment does not authorize launching Bannerlord, paid provider tests, merging or releasing. Client compilation, server health and rollback checks do not establish in-game response or native portrait-renderer acceptance.

## Interface authority

Read [REIGN_INTERFACE_DESIGN_RULES.md](docs/agent/REIGN_INTERFACE_DESIGN_RULES.md) before planning/editing any Reign interface, control, card, portrait treatment or native augmentation. The machine authorities are `Reign/GUI/UiCalibration/modern-style-contract.json`, `Reign/artwork/ui-modern-style-kit/palette.json` and `asset-manifest.json` in that same style-kit directory. Their exact tokens, hashes, geometry, composition, typography and fidelity requirements override visual guesses and legacy iterations.

Reuse approved assets and remove/disable superseded graphics. Fixed art must match the latest approved reference; dynamic content stays inside declared bounds/masks. Interface completion requires the provider-free preview contract, applicable scroll/layout/portrait contracts, complete rendered preview matrix, approved-reference fidelity audit, manifest-selected validation and required native acceptance, with evidence paths. Scoped previews remain partial.

## Source control and durable knowledge

- Preserve unrelated or ambiguous tracked deltas. Inspect ownership/ignore policy before edits. Intentionally track human-authored source, tests, manifests, policy, durable docs, and every approved first-party asset shipped by the product under managed roots. `Reign/PortraitCache/_shared` is the authoritative tracked source for the complete shipped shared portrait library and uses Git LFS for PNGs. It is part of the directly distributable `Reign` module folder, never a separate content payload or machine-local prerequisite. Any accepted shared-portrait generation or edit must update that source set and `Reign/PortraitCache/shared-portrait-inventory.json` in the same task before validation, deployment, commit, or push. The installed module copy must match the tracked source inventory exactly. Exclude campaign-generated portraits, saves/Save Sync, credentials, runtime databases/logs, builds/backups, decompiled sources, independently locked third-party binaries, and caches.
- Stage explicit reviewed paths only; never `git add .`, `git add -A` or broad recursive wildcards. Before a push, inspect staged paths, large files, prohibited categories and redacted secret-classifier results. Report intentionally untracked or externally required material and obey enforce-mode hygiene.
- Every publication of completed latest changes targeting `unstable` must retain one complete tester-distribution ZIP locally under `E:\CodexStorage\Projects\Reign`. Package the same qualified full build, including the Reign mod with its tracked shared portrait library, matching Linux ReignServer and its installation system, required Windows client and portrait-helper components, and the latest HTML installation and player instructions with their local assets. Follow [tester distribution](docs/agent/testing/RELEASE_PACKAGING.md#unstable-tester-distribution). Record the paired source commits, original validation reports and fingerprints, package inventory and verified ZIP SHA-256. Never package personal settings, API keys, campaigns, saves, databases, logs or developer caches. Distribute the ZIP externally only to a destination the user separately authorizes. Report any packaging blocker, missing installer prerequisite or acceptance gap.
- The canonical public client remote is `https://github.com/Dwemer-Dynamics/Reign.git`; the public server remote is `https://github.com/Dwemer-Dynamics/ReignServer.git`. The user made the client repository public on 2026-11-10; runtime data and credentials remain excluded. Both use `unstable` for development, `dev` for beta promotion, and `reign` for production and the default branch. Changes enter through draft PRs targeting `unstable`; promote compatible client/server revisions together through `unstable -> dev -> reign`. All development and testing stay local in sibling checkouts. Server-owned directories are verified junctions listed in `reign.repositories.json`; edit and commit them in ReignServer. The former GitHub destination is retired from ongoing publication after verified cutover. Ownership, visibility, remote URL, default branch or GitHub state changes require explicit authorization and coordinated updates to the repository policies, this file, local origins and [repository recovery](docs/agent/REPOSITORY_RECOVERY.md).
- Local commits/pushes to these remotes are normal only when publishing or backup is requested. On 2026-09-14, after testing the retained new installation and portrait-discovery repair, the user confirmed that everything appears to be working and explicitly authorized the initial uploads. This supersedes the earlier initial-upload hold; it does not establish execution on a second computer. Creating/deleting/transferring repositories, visibility changes, force pushes or other remotes require explicit authorization.
- Apply the global Project Memory skill for substantive work. [PROJECT_MEMORY.md](docs/agent/PROJECT_MEMORY.md) indexes focused ledgers; save stable lessons only when their inclusion criteria apply, with dated evidence and no invented history or secrets. Preserve recoverable checkpoints at material milestones.
- Before a required Codex restart, follow [continuity procedures](docs/agent/CONTINUITY.md) and use `restart_codex_and_resume_task` with the current `CODEX_THREAD_ID`; never substitute ad hoc process killing/relaunch. Re-observe state after restart and continue the checkpoint.

These rules apply to authorized agents working anywhere in this workspace. Include relevant policy, owned paths, MCP plans and required evidence in any explicitly authorized delegation.

## Releases

- Every push or merge to `dev` publishes a beta GitHub pre-release. Every push or merge to `reign` publishes a normal release. That push or merge authorizes its release.
- Assets are drop-in mod-manager ZIPs with one `Reign/` module folder and a `.sha256`: `REIGN_X.Y.Z_BETA.zip` for betas, `REIGN.zip` for releases. Package the validated deployed module without rebuilding.
- Release notes list only player-facing changes. Dwemer maintainers follow the `dwemer-plugin-release` skill.

## Testing budget and shared test resources

These rules keep one change from blocking every other change on the same machine.

- **Targeted checks while working.** Lint the changed files and run only the tests for the
  code you touched, plus the quick smoke checks. Do not run the full test suite for each
  change on a development machine; the full suite runs in CI on the pull request.
- **Time budget.** No test or build command runs longer than 10 minutes. Wrap long runs in
  `timeout` (for example `timeout 10m <command>`), run them in the background, and stop and
  report if they run over. Never wait on an overrun because someone said to let it finish.
- **No full base-versus-branch comparisons.** If a test fails, rerun only the failing tests
  on the base branch to see whether the failure is new.
- **Own test database.** Use a test database only your run uses, created for the run and
  dropped afterwards. Never test against the live database or the live PostgreSQL port.
- **Shared locks have a lease.** When a shared test lock cannot be avoided, take it only for
  the command that needs it, cap that command with `timeout` (at most 15 minutes), and never
  hold it while idle, reviewing or waiting for something else.
- **Clean up before handing off.** Stop every server, worker or watcher you started, drop
  your test databases, release locks, and say so in the report.
- **Keep the suite small.** Add a test only for a real regression or high-risk behaviour that
  cannot be checked another way. Prefer removing duplicate or implementation-detail tests to
  adding more. Mark slow tests and leave them out of the default run.
