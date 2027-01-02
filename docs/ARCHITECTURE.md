# Architecture

The target design of the ALCops .NET tool for 1.0. Decisions are records under [adr/](adr/README.md) (`D` numbers); the facts they rest on are in [reference/findings.md](reference/findings.md) (`F` numbers).

## Contents

1. [Goals and non-goals](#1-goals-and-non-goals)
2. [Hosts and responsibilities](#2-hosts-and-responsibilities)
3. [Components](#3-components)
4. [Commands](#4-commands)
5. [Configuration](#5-configuration)
6. [Projects](#6-projects)
7. [Compilation and sessions](#7-compilation-and-sessions)
8. [MCP tools](#8-mcp-tools)
9. [Writers and the edit host](#9-writers-and-the-edit-host)
10. [DevTools and analyzers](#10-devtools-and-analyzers)
11. [Packaging and distribution](#11-packaging-and-distribution)
12. [Platforms](#12-platforms)
13. [Host contract](#13-host-contract)
14. [From mcp-server to dotnet-tool](#14-from-mcp-server-to-dotnet-tool)
15. [Migration from 0.x](#15-migration-from-0x)
16. [Open questions](#16-open-questions)

## 1. Goals and non-goals

Goals:

1. A standalone MCP server for AI agents that adds what Microsoft's AL MCP server lacks: analysis with every configured analyzer, the rule list, and code fixes ([D1](adr/0001-responsibilities-are-split-by-host.md)).
2. The same server, unchanged, for the ALCops VS Code extension (D15 to D18).
3. A command line for scripts, CI and agents that prefer the shell, including the analyzer download that `@alcops/core` offers today (D5, D6).
4. Windows, Linux and macOS as first-class platforms (D7).

Non-goals: building `.app` packages, downloading symbols, publishing, running tests and debugging, which Microsoft's server and the AL extension do (D1, D8); bundling analyzers (D21).

## 2. Hosts and responsibilities

```
VS Code
  AL Language extension      compiler, language server, its own tools (al_build, al_getdiagnostics, ...)
  ALCops VS Code extension
    +-- ALCops.Analyzers     installed into the AL extension's bin folder (unchanged)
    +-- ALCops package       downloaded to globalStorage/alcops/<version>/
    |     dotnet <EntryPoint> mcp --devtoolspath <AL extension bin> --alcopsanalyzers off
    |       --projects <AL folders> --config <file> --edithost <pipe>
    +-- edit host            applies the tool's edits as one WorkspaceEdit, then saves

Agents (GitHub Copilot CLI, Claude Code, Codex)
  Microsoft's AL MCP server  al launchmcpserver: build, symbols, publish, tests
  ALCops                     alcops mcp --projects <folders> --settingspath <settings.json>
                             or started with no projects; the agent calls add_project (D24)

Scripts and CI
  alcops analyze | rules | fixes | fix | fix-all      need BC DevTools
  alcops detect-tfm | download                        need no BC DevTools
```

| Host | Starts the tool with | DevTools from | Config from | Writes |
|---|---|---|---|---|
| VS Code extension | `dotnet <EntryPoint> mcp` | The AL extension's `bin` folder (D15) | `--config`, written from the settings VS Code resolved | Edit host (D17) |
| Agents | `alcops mcp` | `--devtoolspath`, `BCDEVELOPMENTTOOLSPATH`, the dotnet tool store | Flags, `--settingspath`, `--workspacefile` or `--config` (D9) | Disk |
| Scripts and CI | `alcops <verb>` | As agents; none for `detect-tfm` and `download` | As agents | Disk |

## 3. Components

```
NuGet package "ALCops" (DotnetTool + McpServer), command "alcops"
  src/ALCops.Engine     library, no MCP or command-line dependency
    Config       flags, --config, --settingspath, --workspacefile -> one effective config per project
    DevTools     locator and assembly resolver, ALCops analyzer download, target-framework detection
    Projects     AlProjectWorkspace : FileBasedWorkspace, one workspace for all projects, sessions
    Operations   add project, analyze, list rules, get fixes, apply fix, apply fix-all, detect-tfm, download
    Writers      disk, dry run, edit host
  src/ALCops            executable
    mcp          MCP server over stdio, thin tool wrappers over Operations
    verbs        analyze | rules | fixes | fix | fix-all | detect-tfm | download
```

Rules:

- The engine has no MCP or command-line dependency; a test enforces it ([D2](adr/0002-one-engine-library-and-one-alcops-command.md)).
- Operations return a result or a `ToolError`. Hosts only translate them: to MCP results, or to JSON output and an exit code.
- The DevTools assembly resolver is registered per subcommand, before any code touches BC types. `detect-tfm` and `download` never register it, so they run without BC DevTools (D2, D5).
- Logs go to stderr. Stdout carries the MCP protocol or the command's JSON.

## 4. Commands

| Command | Purpose | BC DevTools | Projects and config |
|---|---|---|---|
| `alcops mcp` | MCP server over stdio with the six tools of section 8 | Yes | Yes |
| `alcops analyze [files...]` | Compiler and analyzer diagnostics for the known projects, or for the files given | Yes | Yes |
| `alcops rules` | Rules of the configured analyzers | Yes | Yes |
| `alcops fixes` | Fixes available for one diagnostic | Yes | Yes |
| `alcops fix` | Apply one fix | Yes | Yes |
| `alcops fix-all` | Apply a fix to every occurrence of a rule in a project or file | Yes | Yes |
| `alcops detect-tfm <source>` | Target framework of a BC compiler; sources `bc-artifact`, `marketplace`, `nuget-devtools`, `compiler-path` | No | No |
| `alcops download` | Download the ALCops analyzers for a target framework into a folder | No | No |

Output is JSON on stdout by default, identical to the matching MCP tool's result, and every document carries `toolVersion` ([D23](adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)); `--format text` prints each diagnostic as `path(line,col): severity ID: message [analyzer]`. Exit codes: 0 completed with nothing to report, 1 completed with something to report, 2 usage or configuration error, 3 environment unavailable, 4 internal fault; a code of 2 or higher never comes with a result document ([D25](adr/0025-exit-codes-0-to-4-and-the-compilers-text-format.md)). Options are spelled as `al` spells its own, lowercase without separators ([D27](adr/0027-al-style-option-names-and-one-name-per-concept.md)). `detect-tfm` and `download` keep `@alcops/core` 0.2.0's subcommands, options and JSON where possible; differences are listed in the migration guide ([D5](adr/0005-the-tool-absorbs-detect-tfm-and-download-and-the-npm-package-is-retired.md), [D6](adr/0006-the-command-line-ships-complete-in-1-0.md)).

`alcops analyze [files...]` scopes by the files given, absolute or relative to the working directory, with a response file (`@files.txt`) for long lists; each file names its project (section 6). Filters: `--severities`, `--analyzers`, `--ruleids`; `--limit` has no default, and 0 means unlimited. Error diagnostics without a location are always included, suppressed diagnostics never, and the result is one document for all projects (section 8, [D26](adr/0026-analyze-takes-files-and-returns-one-document-for-all-projects.md)).

## 5. Configuration

Each project has one effective config: analyzers (`al.codeAnalyzers`), ruleset (`al.ruleSetPath`), external rulesets (`al.enableExternalRulesets`), package cache paths (`al.packageCachePath`) and assembly probing paths (`al.assemblyProbingPaths`). Nothing is discovered from disk ([D9](adr/0009-configuration-is-explicit.md)).

| Source | Applies to | Typical user |
|---|---|---|
| Flags `--codeanalyzers`, `--ruleset`, `--packagecachepath`, `--assemblyprobingpaths` (the names Microsoft's `al` uses) | All projects | Anyone |
| `--settingspath <settings.json>` | All projects | Users who keep their settings in VS Code |
| `--workspacefile <x.code-workspace>` | All projects; its folders are also the projects (section 6) | Repositories with several apps |
| `--config <file>` | Per project | Hosts, such as the VS Code extension |

Rules:

- Precedence: flags, then the project's `--config` entry, or else `--settingspath` and then the workspace file's inline settings. A flag wins for every project, also over the project's `--config` entry. A value comes from the first source that sets it, and an empty list or a blank string sets nothing. Microsoft's agentic language server lets the settings file override flags (F7); this tool follows the usual rule that a flag wins.
- `--config` can't be combined with `--settingspath` or `--workspacefile`.
- Relative paths resolve against each project folder, as almcp does. The tool resolves `${CodeCop}`-style variables and `${analyzerFolder}`, which points at the downloaded ALCops analyzers.
- A folder's own `.vscode/settings.json` inside a workspace isn't read. Projects that need different settings use `--config`.
- Missing or invalid config stops startup with a message that names the fix. The effective config of every project is logged.

The `--config` file, version 1 ([D31](adr/0031-version-1-of-the-config-file-has-five-settings-per-project.md)). Its JSON schema, [`alcops-config.v1.json`](../src/ALCops/schemas/alcops-config.v1.json), is published with the package (D23). An editor finds it through `$schema` only when that names a copy of the file, as in the example. Project keys resolve against the config file's folder, and the paths inside a project against that project's folder, as in VS Code. `version` and `projects` are required, `$schema` and the five settings are optional, and an unknown key is an error:

```json
{
  "$schema": "./alcops-config.v1.json",
  "version": 1,
  "projects": {
    "C:/repo/App": {
      "codeAnalyzers": ["${CodeCop}", "${analyzerFolder}ALCops.LinterCop.dll"],
      "ruleSetPath": "../ruleset.json",
      "enableExternalRulesets": true,
      "packageCachePaths": ["./.alpackages"],
      "assemblyProbingPaths": ["./.netpackages"]
    }
  }
}
```

## 6. Projects

Projects are named, never scanned ([D24](adr/0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md), which supersedes D11):

- A project is named by `--projects`, by `--workspacefile`, by the MCP tool `add_project` while the server runs, or, on the command line, by a file inside it: the nearest app.json above the file.
- Every `--projects` entry must contain app.json; otherwise startup fails and names the folder. Workspace-file folders without app.json are skipped and logged. A file on the command line outside any app.json folder is a usage error.
- `alcops mcp` may start with zero projects, as Microsoft's server does (F26). Until a project exists, the project tools return `Invalid` with the guidance to call `add_project`. The command verbs need at least one project, from the flags or from the files given.
- A project added at runtime gets the server-wide configuration, or its own entry in `--config` when there is one (D9). Adding the same folder twice is a no-op.
- The set only grows while the tool runs. Adding a project re-synchronizes the project references of loaded projects that depend on it (section 7). In VS Code, the extension passes the AL folders at launch and adds folders that appear later.
- Tools accept only known projects. `projectPath` is inferred from `filePath` where possible. `analyze` without a scope covers all known projects.

## 7. Compilation and sessions

The tool's compilation matches the real build ([D12](adr/0012-build-parity-with-the-real-compiler-comes-first.md)):

- One workspace, `AlProjectWorkspace : FileBasedWorkspace`, holds all projects.
- Per project, from app.json: the manifest (`ProjectManifest.ReadFromString`, on the text that was checked to be complete JSON; `LoadProjectManifest` reads the file again and never returns from a truncated one), compilation options (`CreateCompilationOptionsFromManifest`, with `suppressWarnings`, `features` and `target`, among others), parse options (`CreateParseOptionsFromManifest`, with `preprocessorSymbols` and `runtime`; [spike a](reference/spikes/a-missing-dependency-symbols.md)), references (`ProjectManifest.GetAllReferences()`), InternalsVisibleTo (`GetInternalsVisibleToModules()`), the package cache and the probing paths.
- A dependency on another loaded project becomes a project reference and its symbol reference goes, as in almcp's language server mode, and in its MCP mode from 30.0.42 (F7, [D29](adr/0029-match-microsofts-hosts-by-default.md)). Before 30.0.42 the compiler does not show such a project to the packages that depend on it, which the tool accepts as a limit (F31). A dependency cycle stops startup, and so does a second folder with the app ID of another one: the engine refuses such a project before it enters the workspace. A project added at runtime joins the workspace the same way, and the references of the projects that depend on it are re-synchronized (D24). The workspace does neither that nor the check for a folder it already has, so the tool does both ([spike f](reference/spikes/f-late-added-project.md)).
- Sessions stay warm between calls. Before each call, changed `.al` files are re-read, as in 0.x. A project is reloaded when its app.json, the contents of its package cache or its config change (F15).
- Rulesets stay the tool's own implementation, because the compiler's reader is internal (F21). A CI test compares the tool's diagnostics with `al compile` across the DevTools version matrix.

## 8. MCP tools

| Tool | Title | Read-only | Destructive | Idempotent | Open world |
|---|---|---|---|---|---|
| `analyze` | Analyze AL project | true | false | true | false |
| `list_rules` | List analyzer rules | true | false | true | false |
| `get_fixes` | Get code fixes | true | false | true | false |
| `apply_fix` | Apply code fix | false | false | false | false |
| `apply_fix_all` | Apply fix to all occurrences | false | false | false | false |
| `add_project` | Add AL project | false | false | true | false |

Carried over from 0.x: one error envelope `{ error, message, reason?, candidates?, filePath?, diagnosticId?, detail? }` with the codes `Invalid`, `NotFound`, `Ambiguous`, `Stale`, `Unavailable` and `Faulted`; `dryRun` with unified diffs; equivalence keys to choose between fixes; and fix-all in two phases, with rollback of a failed batch.

Changes in 1.0:

- `add_project` registers a folder containing app.json while the server runs, and the server may start with no projects ([D24](adr/0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md)). A dependency cycle or a second folder with the app ID of a loaded project is `Invalid`, and nothing changes ([D32](adr/0032-add-project-refuses-a-dependency-cycle-and-a-duplicate-app-id.md)).
- `analyze` runs inside the tool ([D13](adr/0013-analyze-runs-inside-the-tool.md)) and covers all known projects when it has no scope. Its result is the document of [D26](adr/0026-analyze-takes-files-and-returns-one-document-for-all-projects.md): `toolVersion`, `summary`, `count`, `totalCount`, `truncated`, `projects[]`, and one flat `diagnostics[]` with `project` and `helpUri` on every row; `limit` 0 means unlimited, and the default stays 500.
- `analyzers` is the filter on both `analyze` and `list_rules`, and `hasFix` the field on both; a filter value that looks like an analyzer spec is `Invalid` with guidance ([D27](adr/0027-al-style-option-names-and-one-name-per-concept.md)).
- The fix tools and `list_rules` have no `analyzers` configuration parameter ([D10](adr/0010-the-per-call-analyzers-parameter-is-removed.md)).
- `projectPath` is inferred from `filePath` where possible, and only known projects are accepted (D24).
- Every result carries `toolVersion` ([D23](adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)).
- The almcp error reasons (`NoProxy`, `AlmcpNotFound`, `AlmcpNotReady`, `AlmcpCallFailed`) are gone ([D8](adr/0008-no-almcp-proxy.md)). `analyze` stops with guidance when a project's symbols are missing.
- New write conflict kind `UnsavedChanges`, and `Unavailable` when the edit host is gone ([D14](adr/0014-changes-go-through-writers-disk-dry-run-and-edit-host.md)).

## 9. Writers and the edit host

The engine describes every change as edits (UTF-16 ranges) plus a hash of the original text, and hands it to a writer: disk (0.x's atomic, encoding-preserving writes), dry run, or the edit host (D14).

```
Agent --apply_fix--> alcops mcp (started by the VS Code extension)
                       computes the fix in-process
                       sends { files: [{ path, baseHash, edits: [{ range, newText }] }] }
                          | local pipe; name passed as --edithost, token in the server definition's env
                          v
                     ALCops VS Code extension (edit host)
                       file has unsaved changes      -> conflict UnsavedChanges
                       text differs from baseHash    -> conflict StaleFile
                       otherwise: one WorkspaceEdit -> workspace.applyEdit -> save
                       replies { written, conflicts }
alcops turns the reply into the tool result
```

- Transport: a Windows named pipe, or a Unix socket given by its full path, because .NET maps a bare name to `CoreFxPipe_<name>` in the temporary folder. The extension puts the socket in the temporary folder too, under a short name that is new for each session, and checks that the path is at most 103 bytes on macOS and 107 on Linux ([spike b](reference/spikes/b-edit-host-transport.md)).
- Framing: newline-delimited JSON-RPC 2.0, as MCP over stdio. The first message is a handshake with the protocol version and the token.
- Saving can run format-on-save and code-actions-on-save, so results report the final file on disk ([D17](adr/0017-in-vs-code-the-extension-applies-the-edits.md)).
- When the pipe is gone, writes fail as `Unavailable`; they never fall back to disk.
- The protocol is specified in `docs/edit-host-protocol.md` (WP09); its version policy is decided when WP09 starts (open question 2).

## 10. DevTools and analyzers

DevTools:

- Standalone: `--devtoolspath`, then `BCDEVELOPMENTTOOLSPATH`, then the dotnet tool store (highest version). In VS Code: only the AL extension's `bin` folder (D15).
- The tool compiles against the lowest supported DevTools, 18.0.41.39415 today, and CI tests the same build against every newer stable release and the upcoming prereleases. The DevTools DLLs never enter the package ([D22](adr/0022-compile-against-the-lowest-supported-devtools.md)).

Analyzers:

- Microsoft's cops and third-party analyzers come from the config and the DevTools folder.
- ALCops' own analyzers are downloaded at runtime for the detected target framework into `~/.alcops/analyzers/<tfm>/<version>/`: cache first, with a background check for a newer version. `--alcopsanalyzers` (`latest`, `prerelease`, a version, or `off`), `ALCOPS_ANALYZERS` and `ALCOPS_ANALYZERS_CACHE` control it. The VS Code extension passes `off`, because it installs the analyzers itself.
- Analyzers are never bundled ([D21](adr/0021-analyzers-are-never-bundled.md)).

## 11. Packaging and distribution

- NuGet package `ALCops`: framework-dependent (`tools/net10.0/any`), command `alcops`, package types `DotnetTool` and `McpServer`, and `.mcp/server.json` whose `packageArguments` include `mcp` ([D3](adr/0003-one-package-alcops-is-both-a-dotnet-tool-and-an-mcp-server.md)).
- Installing: `dotnet tool install -g ALCops`. Running without installing: `dnx ALCops`, which nuget.org also shows as a ready-made MCP configuration. Both need the .NET 10 SDK.
- VS Code: the extension downloads the package, extracts it into a folder per version and runs `dotnet <EntryPoint> mcp` on the runtime; `EntryPoint` comes from the package's `DotnetToolSettings.xml` ([D16](adr/0016-the-vs-code-extension-downloads-the-package-and-runs-it-on-the-net-runtime.md)).
- Versions follow SemVer, computed by GitVersion. `serverInfo.version` and every document's `toolVersion` are the package version. What SemVer protects is listed in section 13 (D23).
- At 1.0, `ALCops.Mcp` is deprecated on NuGet and `@alcops/core` on npm, both pointing to `ALCops` (D3, D5).

## 12. Platforms

Windows, Linux and macOS on x64 and arm64 are first-class ([D7](adr/0007-windows-linux-and-macos-are-first-class-platforms.md)).

| Concern | Windows | Linux | macOS |
|---|---|---|---|
| Edit host transport | Named pipe | Unix socket, full path, at most 107 bytes | Unix socket, full path, at most 103 bytes |
| File names | Case-insensitive | Case-sensitive | Case-insensitive by default |
| Tool on PATH | `%USERPROFILE%\.dotnet\tools` | `~/.dotnet/tools`, which agents started outside a terminal may not have on PATH | As Linux |
| CI | `windows-latest`: the DevTools floor on pull requests, the floor and the version matrix in the weekly run | `ubuntu-latest`: the DevTools floor and the version matrix, on pull requests and in the weekly run | `macos-latest`: the DevTools floor on pull requests, the floor and the version matrix in the weekly run |

The analyzer cache uses an exclusive file lock, which is `flock` on Linux and macOS: reliable on local disks, advisory on network mounts. For agents whose PATH lacks `~/.dotnet/tools`, the documentation shows the full tool path. `dnx` is for trying the tool out: it needs `dotnet` on PATH and a connection ([spike c](reference/spikes/c-agent-launch-environment.md)).

## 13. Host contract

Five surfaces are public contracts under SemVer, pinned by snapshot tests committed to the repository ([D23](adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)): the command line (verbs, options, JSON and text output, exit codes), the MCP tools (names, input schemas, result and error payloads, annotations), the `--config` schema, the edit host protocol with its protocol version, and the launch line with `serverInfo.version`. Within 1.x, fields and enum values are only added, and anything removed is deprecated for at least one minor release first. The C# API of `ALCops.Engine` is not a contract in 1.0: the library isn't published, and that is revisited when a consumer that needs it is named. The policy for users is `docs/compatibility.md` (WP12).

What a host such as the VS Code extension relies on is specified in `docs/host-integration.md` (WP12), and the extension declares the tool version range it supports ([D18](adr/0018-vs-code-updates-follow-the-update-channel-inside-a-supported-range.md)).

- The launch line: `dotnet <EntryPoint> mcp --devtoolspath <dir> --alcopsanalyzers off --projects <folders> --config <file> --edithost <pipe>`, with the edit host token in an environment variable (D27).
- The `--config` schema.
- The edit host protocol, including its protocol version.
- The tool schemas and result payloads.
- `serverInfo.version`.

## 14. From mcp-server to dotnet-tool

| | Components |
|---|---|
| Keeps | `GuardedFileWriter` (becomes the disk writer), `CodeFixRunner`, `UnifiedDiff`, the `ToolErrors` envelope, `AlcopsAnalyzerProvisioner`, `ExternalAnalyzerLoader` with `AnalyzerAssemblyLoadContext`, `AnalyzerSet`, `RulesetLoader` and `RulesetFilter`, `BcToolsLocator` (without almcp), `TargetFrameworkMoniker`, `SemanticVersion`, `NuGetVersions`, and the tool contract tests |
| Changes | `ProjectLoader`, `AlProjectWorkspace`, `ProjectSession` and `ProjectSessionManager` (one workspace on `FileBasedWorkspace`, reloads, D12); `ProjectScope` (named set, `add_project`, inference from files, D24); `AnalyzeTool` (in-process, D13; the document of D26); `CompileDiagnosticsParser` (keeps enrichment, filtering, sorting and result building, loses the almcp output parsing); `Program` and `McpHost` (command host, D2) |
| Goes | `AlMcpProxy`, `AlMcpProxyStartup`, `ProxyOptions`, `DotnetHost` (it only starts almcp through `dotnet`), the almcp part of `BcToolsLocator`, `WorkspaceStartupResolver` (project scan and almcp arguments), and the settings discovery in `ProjectAnalyzerResolver` (D8, D9, D24) |
| New | Config sources (D9), `add_project` (D24), the edit host writer (D14), the command-line host with its exit codes (D2, D6, D25), `detect-tfm` and `download` (D5), and the snapshot tests of the contracts (D23) |

## 15. Migration from 0.x

| 0.x | 1.0 |
|---|---|
| `dotnet tool install -g ALCops.Mcp` | `dotnet tool uninstall -g ALCops.Mcp`, then `dotnet tool install -g ALCops` |
| `"command": "alcops-mcp"` | `"command": "alcops", "args": ["mcp", ...]` |
| Projects found by scanning the working directory | `--projects <folders>`, `--workspacefile <file>`, `add_project` while the server runs, or the files given on the command line (D24) |
| Settings read from `.vscode/settings.json`, AL-Go settings and convention-named rulesets | `--settingspath`, `--workspacefile`, flags or `--config` |
| `al_*` tools through ALCops | Register Microsoft's server: `al launchmcpserver` |
| `analyzers` parameter on the fix tools and `list_rules` | Removed; the startup config applies |
| `--no-proxy` | Removed |
| `--devtools-path` | `--devtoolspath` (D27) |
| `list_rules` filter `copFilter`, one name; field `hasCodeFix` | `analyzers`, a list; `hasFix` (D27) |
| `analyze` result with one `project` | One document with `projects[]`, `project` on every diagnostic, `helpUri` and `toolVersion` (D26) |
| `npm install -g @alcops/core`, then `alcops detect-tfm` or `alcops download` on Node | `npm uninstall -g @alcops/core`, then `dotnet tool install -g ALCops` and the same subcommands on .NET 10 |
| `npx @alcops/core ...` | `dnx ALCops ...`, or the installed tool |

The user-facing guide is `docs/migration.md` (WP12, [D20](adr/0020-breaking-changes-until-1-0-shipped-in-one-release-with-a-migration-guide.md)).

## 16. Open questions

Settled on 2026-12-30: option spelling (D27), exit codes and the text format (D25), and one name for the analyzer filter (D27). Each remaining question becomes an issue labeled `decision` once the repository exists, and is decided when the work package that owns it starts.

1. The fields of the `--config` schema: taken by the loop as [D31](adr/0031-version-1-of-the-config-file-has-five-settings-per-project.md), awaiting review in [#182](https://github.com/ALCops/dotnet-tool/issues/182).
2. The version policy of the edit host protocol: how a host and the tool negotiate, and what a version bump means. Owner: WP09. Recommended: one integer `protocolVersion` in the handshake; the tool implements exactly one version and the extension declares the range it accepts; a bump is a breaking change of the host contract, so a major release.
3. The fixtures and symbols for the build-parity tests in CI: taken by the loop as [D28](adr/0028-parity-fixtures-declare-dependencies-and-ci-downloads-symbols.md), awaiting review in [#119](https://github.com/ALCops/dotnet-tool/issues/119).
4. The performance budget for `analyze`, and whether the result cache of habit-hooks' R11 is needed. Owner: WP07. Recommended: 60 seconds for a cold `analyze` of a typical per-tenant extension and 5 minutes for the Base Application on a GitHub runner; the cache is added only when a measurement exceeds that.

When the work-package loop reaches an owner package, it takes the recommended option, writes the record as "Proposed, taken by the loop, needs review", and files a `needs-review` issue with the alternatives and their costs; a human reviews it later.
5. The minimum VS Code version of the extension: 1.101 (the finalized MCP provider API) or 1.100 with a runtime check (vscode-extension).
6. Whether the TypeScript detection and download code of the VS Code and Azure DevOps extensions is consolidated (F24).
