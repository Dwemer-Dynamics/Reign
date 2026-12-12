# Tiered validation

## Standing build rule (2026-11-14)

Normal builds use `changed` with exact changed paths: compile the affected projects/dependencies and run their selected module, boundary and quick checks. Do not append unrelated behavioral suites. `product` and `all` broaden build/contract coverage but use quick verification; even validator, ownership, routing, shared-build, publication and deployment work does not automatically select full offline behavior.

Full offline behavioral validation runs only when the user explicitly requests it. Select `behavioral` in `reign_get_validation_plan` / `reign_validate`, or `-Profile behavioral` in `ReignMcp/scripts/reign-validate.ps1`. This opt-in selects all managed projects and the full offline suite. Its report retains `Profile=all`, records `VerificationTier=offline` and an explicit-request selection reason, so existing artifact/deployment checks remain compatible. An ordinary `all` report records `VerificationTier=quick`; never describe it as full behavioral proof. The existing artifact-bound verifier can also run an explicitly requested full suite without rebuilding unchanged qualified source. Preserve all existing isolation, provider/native gates, hygiene and lease rules.

The source fingerprint covers Linux `.sh` scripts, `.service` units and the extensionless `reignctl` controller as well as PowerShell modules. Installer/controller changes cannot reuse a report that predates this coverage extension; qualify the final source with the current canonical engine and use its exact verifier for packaging.

Managed WPF `.xaml` files under the plan's fingerprinted roots contribute their exact working bytes. The ordinary validator records `SourceFingerprintSha256` before building and `FinalSourceFingerprintSha256` after collecting artifact hashes. Source drift or a failed final read yields a failed report with `SourceFingerprintError`. The run directory retains the process results, hygiene evidence and artifacts for diagnosis. Reuse also rechecks the requesting source after inspecting the retained artifacts. A retained report must match every planned verification operation in order, including the module, project, kind, exact argument list and test filter. Two server suites can have the same source fingerprint and project list. Verify the returned operations before reporting module coverage.

Earlier receipts remain evidence of their original runs. Reuse and the current client deployment source check require matching initial and final fingerprints. Qualify the intended source to obtain that evidence. Keep the original reports, verifier and approved deployment checkpoint for provenance.

## ReignServer Linux component

Use `reign_build_linux_server` or `ReignMcp/scripts/reign-validate.ps1 -LinuxServer -Restore -RequestingTaskId <task UUID>` to cross-publish the WSL server. The same canonical OS lease, ownership plan, source fingerprint, and paired hygiene gates apply. This produces `reign-linux-build-v1` and a complete SHA-256 `reign-linux-artifact-v1` file inventory under `.codex-build/reign-mcp/linux-server/<run>`. It does not start services, access campaigns, or call providers. Retain both reports; full manifest-selected validation and Linux runtime checks are separate proof.

Agent development in paired checkouts uses the MCP route. Activate only a reviewed artifact with `ddistro_reign activate` in the default DwemerDistro layout, or `reignctl activate` in the alternative dedicated `ReignServer` distro; both verify every file, health-check the candidate, and retain the prior runtime and all data. Code rollback does not reverse database migrations. Native portrait rendering remains a Windows game helper accessed through WSL interoperability; do not count its compilation as in-game proof.

For code changes, obtain `reign_get_validation_plan` before editing, then run `reign_validate` for the completed change. For policy or documentation changes, use the `changed` plan with their exact paths; a documentation-only plan succeeds at Tier 1 without a build. A read-only audit needs evidence relevant to its conclusions, not a product build.

`reign.modules.json` owns module, dependency, facet and validation routing. `reign-projects.json` owns project discovery. Use their plan rather than scanning the whole repository to infer ownership.

| Tier | Scope | Typical trigger |
|---|---|---|
| 1 | Focused compilation/tests, or no build for documentation | Internal implementation or policy |
| 2 | Complete owning subsystem | Subsystem behavior |
| 3 | Affected boundaries, dependencies and consumers | Public contract, persistent schema or Bannerlord adapter |
| Product 4 | Complete Reign runtime/tooling boundary and quick verification | Explicit product-wide confidence or a manifest-selected product boundary |
| Ecosystem 4 | Every managed project and quick verification | Release/milestone, project ownership, module routing, shared build infrastructure or validation-engine change |
| Explicit behavioral | Every managed project and full offline behavioral verification | Only an explicit user request for full behavioral validation |

## Select the plan

Use `changed` for ordinary work, with one or more exact workspace-relative paths. Resolve every code path to exactly one facet. Missing, unknown or ambiguous paths block immediately: no selected tier, projects, build or fallback. Correct ownership before continuing. `reign_audit_module_coverage` provides a read-only ownership inventory.

Files inside an existing `src/Modules/<Subsystem>/` inherit that facet. A new subsystem needs registration in `reign.modules.json`. Creating or moving a `.csproj` requires the `all` plan and resolution of every unclassified project. Do not classify artifacts, backups, decompiled sources or third-party binaries as managed source.

Use the lowest tier selected by the manifest. Testing-catalog, MCP feature, agent-policy, deployment, database and ordinary project-file changes follow their owning module/product paths; they do not imply ecosystem `all` by themselves. A shared contract or failed targeted check may require broader boundary proof. Diagnose a failure and rerun the failed or smallest applicable profile before repeating product or ecosystem validation.

Each plan reports status, nullable selected tier, non-code classification, path rules, affected modules, selected projects, verification operations and coverage completeness. The service also supports explicit `core` and `tooling` subsets; these do not replace a broader required plan.

## Run and coordinate

Canonical validation, Linux publishing and isolated offline verification have no elapsed-time process deadline. Full runs can readily take forty minutes or longer. Do not stop a healthy run because of its duration or replace this with a larger fixed cap. Preserve the OS lease, task attribution, explicit caller cancellation, owned-process cleanup and contract-specific behavioral limits. The generic API/tool process limits do not apply to validation orchestration.

Before validation, call `reign_get_validation_status`. Supply the current task UUID as `requestingTaskId` to `reign_validate`. The OS lease serializes heavy validation machine-wide, per WSL validation lane, across every worktree; a status snapshot does not reserve it. See [task coordination](TASK_COORDINATION.md) for busy or unknown ownership. Reuse only a successful report whose source fingerprint, configuration, scope, verification tier, exact project set and retained artifacts cover the requested plan.

`reign_build` accepts its existing component, configuration and restore inputs, plus optional `requestingTaskId`. Named profiles use canonical validation. A project ID selects the changed-path plan for its project file. If a ready plan omits the project, its containing `core` or `tooling` profile covers it and records the project path. A blocked plan stays blocked. The legacy response keeps `ok`, `configuration`, `artifactRoot` and process `results` and adds `validationRunId`, `validationReportPath` and `reused`. Read the original report for its plan, gates and source checks. Historical compilation-only responses carry no validation receipt.

Group related edits before validating. Intermediate checks should reduce a concrete debugging risk. Do not repeat a successful covered validation for unchanged source. Keep long scale, stress and acceptance runs separate unless the change affects performance, concurrency, persistence or deployment behavior.

An older MCP host that describes `reign_build` as compiling every call into a fresh directory still exposes the compilation-only implementation. Use the current worktree's `ReignMcp/scripts/reign-validate.ps1` until the host loads the updated tool.

Use MCP for builds and tests. Do not directly invoke `dotnet build`, `dotnet test`, `dotnet restore`, MSBuild, VSTest, project build scripts or verification executables. If MCP transport is unavailable, use `ReignMcp/scripts/reign-validate.ps1`; CI and automation use that same non-listening engine. A direct build is permitted only to repair `ReignMcp`, with `REIGN_MCP_REPAIR=1`, targeting only that project. A busy lease is not transport failure and is not permission to bypass it.

The build-enforcement hook permits the literal canonical `ReignServer/scripts/Deploy-LocalWsl.ps1` path in either the paired sibling or verified workspace junction. That entry point requires successful canonical reports and verifies artifact inventories and hashes before activation; it does not rebuild. The exception is per literal path, so legacy deployment scripts, copies outside these roots, and chained direct builds remain blocked. `HookEnforcementTests` exercises these boundaries through isolated hook processes without deploying. This corrects the legacy deployment-name false positive approved on 2026-09-26; deployment still requires user authorization.

The isolated test artifacts have no permission to mutate the visible server or a normal campaign. Continue authorized build/fix/retest cycles without another approval at each step; provider, campaign, destructive-action and tool-specific gates still apply. Select additional behavioral proof through the [testing guide](TESTING_TOOL_GUIDE.md). Compilation alone cannot prove testable behavior, and offline proof cannot establish required native or human acceptance.

## Evidence and deployment

Reports under `.codex-build/reign-mcp/validation` are authoritative. Inspect structured results and the repository-hygiene report; compilation does not override an enforce-mode hygiene failure. Report profile, tier, duration, source fingerprint, report and hygiene paths, plus material coverage gaps.

Deploy the exact artifacts from the successful report without rebuilding. For MCP deployment, follow [the deployment runbook](../../ReignMcp/docs/deployment-runbook.md). For installed Reign server replacement, retain the visible lifetime rules in `AGENTS.md`.
# Paired launch repositories

In the paired layout, the private `Reign` checkout is the MCP workspace and the sibling public `ReignServer` owns the five directories declared in `reign.repositories.json`. `ReignServer/scripts/Connect-Repositories.ps1` creates verified source junctions. Validation retains the existing logical paths, combines source fingerprints and enforced hygiene from both repositories, and uses the same single OS lease under Reign. Unknown/misdirected junctions are not permitted. Changes to this layout, installer or validator require `all` / Tier 4. See [launch proof](testing/RELEASE_PACKAGING.md) for pre-upload clean-install requirements.

## Linux-only server

ReignServer targets net10.0/linux-x64. On Windows the canonical runner executes its DLL in the selected WSL distro as dwemer with ReignValidation and run-owned data. Set REIGN_WSL_DISTRO only to select a different local distro. Windows client and portrait renderer artifacts are built separately; the helper is under client/out/native-portrait-generator. Linux publishing explicitly excludes private verification source. The legacy Windows server installer and vector-worker packaging commands are retired.
# Deployment source binding

Successful product/all reports include `DeploymentArtifactHashes` for client and MCP verifier output; Linux reports pin `ArtifactManifestSha256`. Source fingerprints include PowerShell modules (`.psm1`). Reuse verifies recorded artifact hashes; deployment additionally requires the reviewed machine source checkpoint. Use `reign_check_deployment_source` or its qualified read-only CLI to compare original canonical reports with current source through the same fingerprint implementation. Foreign/copied reports, stale source and altered output fail closed.

The primary hook allows only the primary paired deployment entry point. It does not exempt retained worktree scripts. Reading a deployment path through bounded read commands or `git diff` is allowed without exempting another chained invocation. See [the checkpoint procedure](testing/UI_AND_DEPLOYMENT.md#reviewed-deployment-source). Hook/validator changes require all/Tier4 qualification; deployment still uses the exact validated artifacts and requires existing user authorization.
