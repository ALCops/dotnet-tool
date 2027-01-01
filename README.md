# ALCops .NET tool

The `alcops` command brings ALCops' code analysis and code fixes to AI agents, as an MCP server, and to scripts and CI pipelines, as a command line. The ALCops VS Code extension starts the same tool for the agents in VS Code. One .NET tool, published on NuGet as `ALCops`.

> **Status:** design phase. This repository holds the design and, as the starting point of the work, the 0.x code of [ALCops/mcp-server](https://github.com/ALCops/mcp-server) (package `ALCops.Mcp`, command `alcops-mcp`) with its history. Releases of 0.x keep coming from mcp-server until this tool's first alpha (WP10). Release 1.0.0 replaces `ALCops.Mcp` and the npm package `@alcops/core`. Nothing here is usable yet.

---

## Contents

1. [What the tool does](#1-what-the-tool-does)
2. [How it fits together](#2-how-it-fits-together)
3. [Platforms and requirements](#3-platforms-and-requirements)
4. [Working on the tool](#4-working-on-the-tool)
5. [Documentation](#5-documentation)
6. [Related repositories](#6-related-repositories)

## 1. What the tool does

| Command | What it does | Needs BC DevTools |
|---|---|---|
| `alcops mcp` | MCP server for AI agents, with six tools: `add_project`, `analyze`, `list_rules`, `get_fixes`, `apply_fix`, `apply_fix_all` | Yes, 18 or later |
| `alcops analyze` | Compiler and analyzer diagnostics of AL projects, or of the files given, as one JSON document | Yes |
| `alcops rules` | The rules of the configured analyzers | Yes |
| `alcops fixes` | The code fixes available for one diagnostic | Yes |
| `alcops fix` | Apply one code fix | Yes |
| `alcops fix-all` | Apply a code fix to every occurrence of a rule in a project or file | Yes |
| `alcops detect-tfm` | The target framework of a Business Central compiler, from a BC artifact URL, the VS Marketplace, the NuGet DevTools or a local compiler folder | No |
| `alcops download` | Download the ALCops analyzers that match a target framework | No |

The MCP tools and the commands return the same JSON. Symbols, build, publish and tests stay with Microsoft's AL MCP server, which agents register next to ALCops ([D8](docs/adr/0008-no-almcp-proxy.md)).

## 2. How it fits together

```
VS Code
  AL Language extension      compiler, language server, build, diagnostics, symbols, publish, debug
  ALCops VS Code extension   installs the analyzers; downloads this tool and starts "alcops mcp"
                             with the AL extension's DevTools; applies the tool's edits
Agents (GitHub Copilot CLI, Claude Code, Codex)
  Microsoft's AL MCP server  build, symbols, publish, tests
  alcops mcp                 analyze, rules, code fixes
Scripts and CI
  alcops analyze | fix-all | detect-tfm | download
```

The design is in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## 3. Platforms and requirements

- Windows, Linux and macOS, on x64 and arm64 ([D7](docs/adr/0007-windows-linux-and-macos-are-first-class-platforms.md)).
- .NET 10. The runtime runs the tool. The SDK installs it with `dotnet tool install -g ALCops`, or runs it without installing with `dnx ALCops`.
- BC DevTools 18 or later for the code commands. `detect-tfm` and `download` need none.

## 4. Working on the tool

The plan is [docs/work-packages.md](docs/work-packages.md): WP00 to WP13 with goal, inputs, deliverables, acceptance criteria and dependencies, and the conventions for pull requests, tests, CI, branches and versions. Each work package is an issue on the project board, which is the only place that tracks status.

Decisions are records under [docs/adr/](docs/adr/README.md). A new design question becomes an issue labeled `decision` and closes with a new record.

Build and test instructions are in [AGENTS.md](AGENTS.md). Every pull request carries the tests for its change, and the command line, the MCP tools, the `--config` schema, the edit host protocol and the launch line are contracts pinned by snapshot tests ([D23](docs/adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)).

## 5. Documentation

| Document | What it is |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | The target design: hosts, components, commands, configuration, projects, compilation, tools, writers and the edit host, packaging, platforms, the host contract, what moves from `mcp-server`, migration from 0.x and open questions. |
| [docs/adr/README.md](docs/adr/README.md) | Decision records D1 to D29, one per decision, with rationale and rejected alternatives. |
| [docs/reference/findings.md](docs/reference/findings.md) | Verified facts F1 to F30 with their evidence: Microsoft's AL tooling, the 0.x server, the BC SDK at the compile floor, NuGet and the other ALCops repositories. |
| [docs/work-packages.md](docs/work-packages.md) | The plan: WP00 to WP13, their dependencies, and related work in other repositories. |

## 6. Related repositories

| Repository | Relation |
|---|---|
| [Analyzers](https://github.com/ALCops/Analyzers) | The rules, published as `ALCops.Analyzers`. The tool downloads them at runtime and never bundles them ([D21](docs/adr/0021-analyzers-are-never-bundled.md)). |
| [mcp-server](https://github.com/ALCops/mcp-server) | The 0.x MCP server. Its code and history are the starting point of this repository ([D4](docs/adr/0004-a-new-repository-dotnet-tool-takes-over-from-mcp-server.md)); it ships 0.x fixes until the first alpha of this tool and is archived at 1.0. |
| [npm-package](https://github.com/ALCops/npm-package) | `@alcops/core`. Its `detect-tfm` and `download` commands move into this tool, and the package is deprecated at 1.0 ([D5](docs/adr/0005-the-tool-absorbs-detect-tfm-and-download-and-the-npm-package-is-retired.md)). |
| [azure-devops-extension](https://github.com/ALCops/azure-devops-extension) | Takes over the `@alcops/core` code it bundles today ([D5](docs/adr/0005-the-tool-absorbs-detect-tfm-and-download-and-the-npm-package-is-retired.md)). |
| [vscode-extension](https://github.com/ALCops/vscode-extension) | Starts this tool as its MCP server and applies its edits (D15 to D18). |
| [alcops.dev](https://github.com/ALCops/alcops.dev) | The documentation site. |
| habit-hooks-al (design phase, not yet on GitHub) | Uses `alcops analyze` as its only detector; its requirements R1 to R13 shaped D25 and D26. |
| The `al` plugin of the `arthurvdv` Claude Code plugin marketplace | Registers the MCP server for Claude Code; moves from `alcops-mcp` to `alcops mcp` with `add_project` (D24, D27). |

## License

MIT, like the other ALCops repositories. See [LICENSE](LICENSE).
