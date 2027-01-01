# Work packages

The plan for 1.0.0, as work packages WP00 to WP13. WP00 creates the repository; from then on every work package is an issue (type Feature, label `workpackage`), its spikes and its PR-sized tasks are sub-issues (type Task), a parent issue holds the dependency graph, and the project board is the only place that tracks status. Work found along the way becomes its own issue (label `spin-off`), not extra scope.

Inputs refer to decision records (`D`) under [adr/](adr/README.md), findings (`F`) in [reference/findings.md](reference/findings.md), and the requirements (`R`) that habit-hooks-al states for `alcops analyze` in its `docs/requirements-alcops-analyze.md`.

## How the work is done

- **One pull request per task, tests included.** A task is a sub-issue sized to one PR. A PR without a test for its change is incomplete; a bug fix starts with the failing test.
- **Contracts are pinned.** The command line, the MCP tools, the `--config` schema, the edit host protocol and the launch line are snapshot-tested with Verify; a contract change shows as a diff in the PR and needs a changelog line (D23).
- **Quality gates.** xunit; the Analyzers repository's `Directory.Build.props` (nullable, .NET analyzers at latest-recommended, Roslynator, warnings as errors), `Directory.Packages.props`, `.editorconfig` and `dotnet format --verify-no-changes`; an architecture test that the engine references neither the MCP SDK nor System.CommandLine; coverage collected and reported, not gated.
- **CI.** A pull-request workflow (cancel-in-progress, drafts skipped) runs for every pull request; its first job decides from one list of code paths whether to build, and if so it calls a reusable build-test workflow: build and test at the DevTools floor on ubuntu, windows and macos, then the DevTools version matrix on ubuntu with the hot-swapped DLLs; a fork-safe test report on `workflow_run`; a weekly scheduled run with the version matrix on all three operating systems. The required check on `main` is `CI result`, and it needs the floor on all three systems, the stable versions of the matrix, the formatting, and a result file from every leg. In the matrix, stable versions are required and prereleases informational: a test that fails on a DevTools prerelease shows in the job list and the report, without blocking. A leg that gets no runner within 15 minutes is red too; rerun the failed jobs. No release workflow until WP10.
- **Branches and versions.** GitHub Flow. Squash merges only, with the PR title in conventional-commit form (`feat:`, `fix:`, `feat!:`). GitVersion 7 with `next-version: 1.0.0`, so `main` computes `1.0.0-alpha.N`, `release/1.0` computes `1.0.0-beta.N`, and the `v1.0.0` tag gives the stable. A ruleset on `main` requires a PR and the CI check, keeps history linear and blocks force pushes, with no required reviewer and admin bypass for emergencies.
- **Issues.** Issue forms for a work package (Size S/M/L, Depends on, numbered sections), a task or spin-off, a decision and a spike. S is up to two days, M up to a week, L more than a week. Sizes: S for WP00, WP03, WP05, WP08, WP11 and WP13; M for WP01, WP02, WP07, WP10 and WP12; L for WP04, WP06 and WP09.
- **Publishing.** Nothing is published before WP10. WP10 ends with the release workflow and the first `ALCops` 1.0.0-alpha on NuGet, by manual dispatch from `main`. Until then, 0.x fixes of `ALCops.Mcp` ship from `mcp-server`.
- **Open questions** are decided when the work package that owns them starts, one at a time, each with what the alternative costs (ARCHITECTURE section 16).

## Dependency graph

```
WP00 bootstrap (repository, code and history, docs, CI)
  -> WP01 spikes (a to f)
  -> WP02 settle the moved code
       -> WP03 MCP SDK 2.x                       (spike d)
            -> WP04 build parity                 (spikes a and f)
                 -> WP05 engine split
                      -> WP06 configuration and projects    (spike f)
                           -> WP07 analyze inside the tool
                                -> WP08 remove the almcp proxy
                      -> WP09 writers and the edit host   (spike b)
                      -> WP10 the alcops command          (after WP06; first alpha)
                           -> WP11 detect-tfm and download (spike e)
WP08, WP09, WP10, WP11 -> WP12 packaging and documentation (spike c)
                           -> WP13 release 1.0.0
```

## WP00. Bootstrap the repository

- **Goal:** the repository exists, public, with `mcp-server`'s code and history as the starting point, the design documents, and the conventions of the other ALCops repositories.
- **Inputs:** D4, D7, D20, D23, F29.
- **Deliverables:** public repository `ALCops/dotnet-tool`, created from `mcp-server`'s history, without its 0.x tags; these documents committed; MIT `LICENSE`; `.gitattributes` (LF normalization, byte-stable fixtures), `.editorconfig`, `global.json` (SDK 10.0, `rollForward: latestFeature`), Dependabot for nuget and github-actions (weekly, minor and patch grouped); the CI of "How the work is done", without a release workflow; issue forms for a work package, a task or spin-off, a decision and a spike, plus contact links; labels `workpackage`, `spin-off`, `decision`, `spike` and `size:S/M/L`; the org project board "ALCops .NET tool 1.0"; the ruleset on `main`; GitVersion 7 with `next-version: 1.0.0`; `AGENTS.md`, `CLAUDE.md` and `.claude/settings.json`; CodeQL default setup; one issue per work package and a parent issue with the dependency graph.
- **Acceptance:** the documents render on GitHub; the CI workflow runs green on `main` by dispatch; every work package in this file has an issue on the board.
- **Depends on:** nothing.

## WP01. Spikes

- **Goal:** answer the questions the design rests on before building on them.
- **Inputs:** D5, D7, D12, D14, D19, D24.
- **Deliverables:** one note per spike in `docs/reference/spikes/`, each with question, method, versions, observations and answer:
  - **a. Missing dependency symbols (F12).** A test project with `.alpackages` and a rule that needs a symbol from a dependency: does `get_fixes` miss what `al compile` reports?
  - **b. Edit host transport.** A .NET client and a Node server over a Windows named pipe and a Unix socket, on Windows, Linux and macOS, including the macOS socket path limit.
  - **c. Agent launch environment.** The working directory and PATH that GitHub Copilot CLI, Claude Code and Codex give a stdio MCP server; whether `alcops` from `~/.dotnet/tools` starts; whether `dnx` works.
  - **d. MCP SDK 2.x.** What changes for tool registration, schema options and handlers compared with 0.9.0-preview.2.
  - **e. `@alcops/core` inventory.** Every detector's inputs, network calls and JSON output, as the specification for the port.
  - **f. A late-added project (D24).** Add a project to a running `FileBasedWorkspace` after others are loaded: do the references of loaded projects that depend on it switch to a project reference, and does a second add of the same folder stay a no-op?
- **Acceptance:** each note answers its question with evidence.
- **Depends on:** WP00.

## WP02. Settle the moved code

- **Goal:** the code that WP00 brought over builds and tests green on all three operating systems under the quality gates, and its open issues live here.
- **Inputs:** D4, D7, D22, D23, F19, F30.
- **Deliverables:** the Analyzers repository's `Directory.Build.props`, `Directory.Packages.props` and the `dotnet format` gate applied to the moved code in one cleanup PR; CI green on windows, ubuntu and macos at the floor and across the DevTools matrix on ubuntu; the weekly run extended to the full matrix on all three operating systems; the snapshot test infrastructure (Verify) with a first snapshot of `tools/list`; the architecture test; the open `mcp-server` issues transferred; a pointer to this repository in `mcp-server`'s README.
- **Acceptance:** `git log` and `git blame` show `mcp-server`'s history; GitVersion computes `1.0.0-alpha.N` on `main`; CI is green on all three operating systems; `dotnet format --verify-no-changes` passes.
- **Depends on:** WP00.

## WP03. MCP SDK 2.x

- **Goal:** no preview dependency.
- **Inputs:** D19, F18, spike d.
- **Deliverables:** `ModelContextProtocol` on a stable 2.x release, with the changes that [spike d](reference/spikes/d-mcp-sdk-2.md#for-wp03) lists: `CompileDiagnosticsParser` on `JsonElement`; the native tools listed in order of name; a test that starts the built tool and pins that its own copies of `ModelContextProtocol.Core`, `ModelContextProtocol` and `Microsoft.Extensions.AI.Abstractions` win over those in the DevTools folder (WP10 adds `System.CommandLine` to it); the MSB3277 suppression removed; `Microsoft.Extensions.Hosting` 11.0.1; a snapshot of the server's answer to `tools/list`, with a changelog line for `execution.taskSupport` and the order in it; a changelog line for protocol 2026-07-28, for where `serverInfo.version` is for its clients, and for `initialize` asking for 2026-07-28 or a later version, which now gets error -32022 instead of an answer with 2025-11-25. Tool registration and schema options stay as they are.
- **Acceptance:** the contract snapshots pass unchanged, or every change in `tools/list` is a documented SDK change or the order by name.
- **Depends on:** WP02, spike d.

## WP04. Build parity

- **Goal:** the tool's compilation matches the real build.
- **Inputs:** D12, D24, D28, F7, F12, F13, F15, F21, spikes a and f.
- **Deliverables:** [spike a](reference/spikes/a-missing-dependency-symbols.md)'s tests kept as regression tests, with the `Today_*` tests in `tests/ALCops.Mcp.Tests/Spikes/DependencySymbolsSpikeTests.cs` flipped to the parity outcome their messages state; one workspace for all projects on `FileBasedWorkspace`; references, compiler and parse options (`target` included), InternalsVisibleTo and probing paths from app.json; project references between loaded projects, made by one operation that runs after every add, at startup and at runtime, because the workspace never does it itself ([spike f](reference/spikes/f-late-added-project.md)): a symbol reference that a loaded project satisfies, by app ID and version, becomes a project reference; an error on a dependency cycle and a report of duplicate app IDs, both checked from app.json before a project enters the workspace; spike f's tests in `tests/ALCops.Mcp.Tests/Spikes/LateAddedProjectSpikeTests.cs` kept as regression tests of the workspace; a reload when app.json, the package cache or the config changes; the fixture and symbol strategy for the parity tests decided at the start (open question 3).
- **Parity fixtures:** `tests/ALCops.Mcp.Tests/Parity/ParityTests.cs` compares the tool with `alc`, which `al compile` runs, on `Dependency` and `DependencyConsumer` (the package is built by the test), `AppJsonOptionsProject` and `MicrosoftSymbolsProject`, an app on the Base Application, the System Application and another app of Microsoft's ([D28](adr/0028-parity-fixtures-declare-dependencies-and-ci-downloads-symbols.md)). The app.json of the last one pins the BC version. Its symbols are downloaded to `~/.alcops/test-symbols/<BC version>/` by the first test run, which CI caches per operating system, and are never committed. The tests run on every CI leg: the floor on the three operating systems and the DevTools matrix.
- **Acceptance:** the regression tests pass; a fixture of two apps, one depending on the other, compiles without missing symbols, in either order of loading; a CI job compares the diagnostics with `al compile` on the fixtures.
- **Depends on:** WP03, spikes a and f.

## WP05. Engine split

- **Goal:** the engine is a library that every host shares.
- **Inputs:** D2, D23.
- **Deliverables:** the projects `ALCops.Engine` and `ALCops`; the operations moved out of `Tools/`; `ToolErrors` translating engine errors into MCP results; the engine's types internal, with `InternalsVisibleTo` for the host and the tests; a test that the engine doesn't reference the MCP SDK: `EngineBoundaryTests` exists since WP02 with a list of known violations (`KnownViolations`), which this work package empties by moving the SDK-referencing code to the host, and then tightens to the project references of `ALCops.Engine`.
- **Acceptance:** no behaviour change; all tests pass.
- **Depends on:** WP04.

## WP06. Configuration and projects

- **Goal:** one effective config per project from explicit sources, and projects named exactly, at startup or at runtime.
- **Inputs:** D9, D10, D23, D24, D27, F4, F6, F7, F11, F14, F26, spike f.
- **Deliverables:** the flags with `al`'s names (D27); `--config` with a versioned JSON schema and the path rules of ARCHITECTURE section 5, its fields decided at the start (open question 1); `--settingspath`; `--workspacefile`; the precedence and rules of D9; variable resolution; projects named by `--projects`, `--workspacefile` or `add_project`, with zero projects allowed for `alcops mcp` (D24); the `add_project` tool, which looks the normalized folder up first, in the tool's own list and with the path casing of the platform, so that a second add changes nothing, refuses a dependency cycle or an app ID that another folder already has before it adds the project, then runs WP04's synchronization, and handles one add at a time ([spike f](reference/spikes/f-late-added-project.md)); what it returns for a cycle and for a duplicate app ID, decided at the start; the discovery code removed (the project scan in `WorkspaceStartupResolver`, the settings reads and the AL-Go and convention lookups in `ProjectAnalyzerResolver`); the per-call `analyzers` configuration parameter removed, and `analyzers` made the filter of `list_rules` with the guard against analyzer specs (D27); `hasCodeFix` renamed to `hasFix`; `projectPath` inferred from `filePath`; tools limited to the known projects; startup errors that name the fix; the effective config logged.
- **Acceptance:** tests for each source and each precedence rule; a test that adds a project at runtime and uses it; tests that a loaded project which depends on it then compiles against its source, that a second add of the same folder in another spelling changes nothing, and that a refused add leaves the known projects as they were; the fixtures pass their config explicitly; the contract snapshots are updated.
- **Depends on:** WP05, spike f.

## WP07. analyze inside the tool

- **Goal:** `analyze` no longer needs almcp, and returns the document of D26.
- **Inputs:** D8, D12, D13, D24, D25, D26, R3, R6, R8, R11, R13.
- **Deliverables:** diagnostics from the session with the ruleset applied; the existing enrichment, filtering and sorting; the document of D26 (`toolVersion`, `summary`, `count`, `totalCount`, `truncated`, `projects[]`, and `diagnostics[]` with `project` and `helpUri`); error diagnostics without a location always included; suppressed diagnostics never returned; `limit` 0 as unlimited; `analyze` without a scope covering all known projects; guidance when a project's symbols are missing; analyzer failures (AD0001, a load failure, an analyzer's own exception) reported as `Unavailable`; the almcp output parsing removed; a cold-run measurement on a typical per-tenant extension and on the Base Application recorded in `docs/reference/`, with the performance budget decided at the start (open question 4).
- **Acceptance:** the CI comparison with `al compile` passes across the DevTools version matrix; a test proves nothing is written into a project folder; the field names of the document get their one review on the first snapshot; the measurement is recorded.
- **Depends on:** WP06.

## WP08. Remove the almcp proxy

- **Goal:** the tool never starts almcp.
- **Inputs:** D8.
- **Deliverables:** `AlMcpProxy`, `AlMcpProxyStartup`, `ProxyOptions`, `DotnetHost`, the almcp part of `BcToolsLocator` and their tests removed; the almcp error reasons removed; AGENTS.md updated.
- **Acceptance:** `tools/list` shows exactly the six tools in every configuration, and no almcp process starts.
- **Depends on:** WP07.

## WP09. Writers and the edit host

- **Goal:** every change goes through a writer, and the VS Code extension can apply the edits.
- **Inputs:** D7, D14, D17, D23, spike b.
- **Deliverables:** the writer interface with disk, dry run and edit host writers; edits as UTF-16 ranges plus a base hash; the edit host client (named pipe or Unix socket, newline-delimited JSON-RPC 2.0, handshake with protocol version and token, a time-out on the connect), built on the results of [spike b](reference/spikes/b-edit-host-transport.md); the protocol's version policy decided at the start (open question 2); the `UnsavedChanges` conflict kind; `Unavailable` when the pipe is gone, in every form spike b lists, with a message that says when the edits may already be applied, and no automatic retry; `docs/edit-host-protocol.md`, which also specifies the endpoint: the form of the pipe name on Windows, and on Linux and macOS a full path of at most 107 and 103 bytes with a new name for each session; a test edit host for CI, which replaces the Node server of spike b; the protocol snapshot-tested.
- **Acceptance:** the fix tools give the same results with the disk and edit host writers; the edit host tests pass on Windows, Linux and macOS.
- **Depends on:** WP05, spike b.

## WP10. The alcops command

- **Goal:** one command with the MCP server and the code verbs, and the first alpha on NuGet.
- **Inputs:** D2, D3, D6, D19, D23, D25, D26, D27, R1, R2, R4, R5, R9, R12, spike c.
- **Deliverables:** a System.CommandLine 3.x host; `alcops mcp`, `analyze`, `rules`, `fixes`, `fix` and `fix-all`; `analyze` with positional files, response files, `--severities`, `--analyzers`, `--ruleids` and `--limit` without a default, and files naming their project by the nearest app.json; JSON output identical to the MCP results, on stdout only; `--format text` in the compiler's format; the exit codes of D25; the DevTools resolver registered per subcommand; a launch line that works from any working directory and through `dnx ALCops@<version> --yes -- mcp` ([spike c](reference/spikes/c-agent-launch-environment.md)); package ID `ALCops` and command `alcops`; the release workflow (manual dispatch on `main`, alpha only) and the first `ALCops` 1.0.0-alpha on NuGet.
- **Acceptance:** snapshot tests show each verb's JSON equal to the matching tool's result and pin the option names, the text format and the exit codes; `dotnet tool install -g ALCops` from a local feed works on all three operating systems; `ALCops` 1.0.0-alpha.N is on NuGet, and `dnx ALCops@<version> --yes -- mcp` starts that version as an MCP server.
- **Depends on:** WP05, WP06.

## WP11. detect-tfm and download

- **Goal:** the tool replaces `@alcops/core`'s commands.
- **Inputs:** D2, D5, D25, D27, F23, [spike e](reference/spikes/e-alcops-core-inventory.md), which is the specification of the port.
- **Deliverables:** the four detectors (`bc-artifact`, `marketplace`, `nuget-devtools`, `compiler-path`) and `download`, ported from `@alcops/core` 0.2.0; both commands run without BC DevTools; JSON output that matches `@alcops/core` where possible, down to the bytes spike e names; its proposed differences decided one by one at the start, the wrong results of 0.2.0 and the spelling of `--detect-using` and `--detect-from` (D27) first, and the outcome recorded in its list for the migration guide; the exit codes of D25.
- **Acceptance:** `@alcops/core`'s test cases are ported and pass, adjusted where a decided difference changes the behaviour; both commands work on all three operating systems on a machine without BC DevTools.
- **Depends on:** WP10, spike e.

## WP12. Packaging and documentation

- **Goal:** the tool is installable, discoverable and documented.
- **Inputs:** D3, D7, D18, D20, D23, D25, D27, spike c, spike e.
- **Deliverables:** the package types `DotnetTool` and `McpServer`, with `.mcp/server.json` (`packageArguments`: `mcp`); the release workflow completed for beta and stable (release branches and tags, NuGet trusted publishing, changelog from PR titles); a README Quick Start for GitHub Copilot CLI, Claude Code and Codex, each with Microsoft's server next to ALCops, with the registrations of [spike c](reference/spikes/c-agent-launch-environment.md): the full tool path through the agent's `mcp add` command, the bare name only in shared files, and `dnx ALCops --yes -- mcp` to try the tool without installing it; the pipeline steps for Azure DevOps and GitHub Actions that install .NET 10 and run `alcops download`; `docs/migration.md` for `ALCops.Mcp` and `@alcops/core` users, with a line for every difference in [spike e](reference/spikes/e-alcops-core-inventory.md#differences-for-the-migration-guide)'s list as WP11 decided it; `docs/host-integration.md`; `docs/compatibility.md` with the policy of D23; AGENTS.md for the new structure.
- **Acceptance:** a test package on NuGet's integration environment shows the MCP server tab; each Quick Start is verified in its agent, the `dnx` line as `dnx ALCops@<version> --yes -- mcp` because there is no stable version yet; the PATH notes are verified on all three operating systems, including what spike c couldn't measure (issue #41).
- **Depends on:** WP08, WP09, WP10, WP11, spike c.

## WP13. Release 1.0.0

- **Goal:** `ALCops` 1.0.0 is out, and the old packages point to it.
- **Inputs:** D3, D4, D5, D20, D23.
- **Deliverables:** `ALCops` 1.0.0 on NuGet; `ALCops.Mcp` deprecated with `ALCops` as the alternative; the `ALCops.` prefix reservation requested; `@alcops/core` deprecated on npm with a pointer to `alcops`; `mcp-server` archived; alcops.dev updated.
- **Acceptance:** installing from nuget.org and every Quick Start work, including `dnx ALCops --yes -- mcp` without a version, which starts 1.0.0; the deprecation notices show on NuGet and npm.
- **Depends on:** WP12; the azure-devops-extension work below.

## Related work in other repositories

| Repository | Work | Depends on |
|---|---|---|
| mcp-server | A pointer to this repository in its README; 0.x fixes until the first alpha of this tool; archived at 1.0 (D4). | WP02, WP13 |
| vscode-extension | Close PR #112 and split it: (1) download and runtime (D16, D18); (2) server registration and the config hand-over (D9, D15, D24, D27); (3) the edit host (D17). | WP09, WP10, WP12 |
| habit-hooks-al | HH01: its requirements R1 to R13 are adopted here (D25, D26); the outcome is recorded in its `docs/requirements-alcops-analyze.md`. Its sensor runs `alcops analyze`. | WP07, WP10 |
| The `al` plugin of the `arthurvdv` Claude Code plugin marketplace | Replace `alcops-mcp` by `alcops mcp`, with `--projects` per repository or `add_project` at runtime (D24); install `ALCops` instead of `ALCops.Mcp`. | WP10 |
| azure-devops-extension | Move `@alcops/core`'s code into the repository and drop the npm dependency (D5). | Before WP13 |
| npm-package | A last release with a deprecation notice pointing to `alcops`; archive after WP13 (D5). | WP11 |
| alcops.dev | Pages for the tool. | WP12 |
| vscode-extension, azure-devops-extension | Possibly consolidate their TypeScript detection and download code (F24; open question 6; compared in [spike e](reference/spikes/e-alcops-core-inventory.md#the-vs-code-extensions-copy-f24)). | After WP13 |
