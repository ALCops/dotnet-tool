# Decision records

Every decision that shapes the ALCops .NET tool, one file per decision, with the alternatives that were considered and why they lost. The numbers are the `D` numbers used throughout the docs: `D9` is [0009](0009-configuration-is-explicit.md). The facts the decisions rest on are the `F` numbers in [findings](../reference/findings.md). Once the repository exists, open decisions are issues labeled `decision`, closed by the pull request that adds the record.

> **Rule:** a decision is changed by adding a new record that supersedes the old one, never by editing history. The superseded record gets a status line pointing forward and keeps its text.

## Adding a record

1. Copy [0000-adr-template.md](0000-adr-template.md) to `NNNN-kebab-title.md` with the next free number.
2. Fill the five fields. Keep the decision to one sentence; put the discussion in Rationale and Rejected.
3. Add a row to the index below. If the record supersedes an earlier one, add the status line to that earlier record.

## Format

| Field | Meaning |
|---|---|
| Decision | What was decided, in one sentence. |
| Rationale | Why. |
| Rejected | The alternatives and the reason each one lost. |
| Consequences | What the decision forces elsewhere in the design. |
| Affects | Work packages that implement or depend on it. |

## Index

D1, D10 and D13 to D18 were taken on 2026-12-19, in the design discussion about bringing the MCP server into the VS Code extension. D19 and D20 were taken on 2026-12-23, when the 1.0 redesign started. D2 to D9, D11 and D12 were taken on 2026-12-28, in the discussions about the structure, the package, the repository and the npm package. D21 and D22 carry over principles of ALCops/mcp-server. D23 to D27 were taken on 2026-12-30, in the interview that stress-tested the design before the repository was created; the same interview superseded D11 and added a clarification to D8. D28 was taken by the work-package loop on 2026-12-31, the way [ARCHITECTURE section 16](../ARCHITECTURE.md#16-open-questions) describes: the recommended option, recorded as "Proposed, taken by the loop, needs review" until a human confirms it. D29 was taken by the maintainer on 2027-01-01, when the review of WP04.3 stalled on a rule that no Microsoft host has. D30 was taken by the maintainer on the same day, for a case where the hosts differ from each other. D31 was taken by the loop on 2027-01-02, when WP06 started, as D28 was. D32 was taken by the maintainer on 2027-01-01, on #51, and recorded together with D31.

| # | Title | Status | Date |
|---|---|---|---|
| [D1](0001-responsibilities-are-split-by-host.md) | Responsibilities are split by host | Accepted | 2026-12-19 |
| [D2](0002-one-engine-library-and-one-alcops-command.md) | One engine library and one `alcops` command | Accepted | 2026-12-28 |
| [D3](0003-one-package-alcops-is-both-a-dotnet-tool-and-an-mcp-server.md) | One package, `ALCops`, is both a .NET tool and an MCP server | Accepted | 2026-12-28 |
| [D4](0004-a-new-repository-dotnet-tool-takes-over-from-mcp-server.md) | A new repository, `dotnet-tool`, takes over from `mcp-server` | Accepted | 2026-12-28 |
| [D5](0005-the-tool-absorbs-detect-tfm-and-download-and-the-npm-package-is-retired.md) | The tool absorbs `detect-tfm` and `download`, and the npm package is retired | Accepted | 2026-12-28 |
| [D6](0006-the-command-line-ships-complete-in-1-0.md) | The command line ships complete in 1.0 | Accepted | 2026-12-28 |
| [D7](0007-windows-linux-and-macos-are-first-class-platforms.md) | Windows, Linux and macOS are first-class platforms | Accepted | 2026-12-28 |
| [D8](0008-no-almcp-proxy.md) | No almcp proxy: Microsoft's server is registered next to ALCops | Accepted | 2026-12-28 |
| [D9](0009-configuration-is-explicit.md) | Configuration is explicit | Accepted | 2026-12-28 |
| [D10](0010-the-per-call-analyzers-parameter-is-removed.md) | The per-call `analyzers` parameter is removed | Accepted | 2026-12-19 |
| [D11](0011-projects-are-exact-folders-fixed-at-startup.md) | Projects are exact folders, fixed at startup | Superseded by D24 | 2026-12-28 |
| [D12](0012-build-parity-with-the-real-compiler-comes-first.md) | Build parity with the real compiler comes first | Accepted | 2026-12-28 |
| [D13](0013-analyze-runs-inside-the-tool.md) | `analyze` runs inside the tool | Accepted | 2026-12-19 |
| [D14](0014-changes-go-through-writers-disk-dry-run-and-edit-host.md) | Changes go through writers: disk, dry run and edit host | Accepted | 2026-12-19 |
| [D15](0015-in-vs-code-the-devtools-come-only-from-the-al-language-extension.md) | In VS Code, the DevTools come only from the AL Language extension | Accepted | 2026-12-19 |
| [D16](0016-the-vs-code-extension-downloads-the-package-and-runs-it-on-the-net-runtime.md) | The VS Code extension downloads the package and runs it on the .NET runtime | Accepted | 2026-12-19 |
| [D17](0017-in-vs-code-the-extension-applies-the-edits.md) | In VS Code, the extension applies the edits | Accepted | 2026-12-19 |
| [D18](0018-vs-code-updates-follow-the-update-channel-inside-a-supported-range.md) | VS Code updates follow the update channel, inside a supported range | Accepted | 2026-12-19 |
| [D19](0019-dependencies-mcp-sdk-2-and-system-commandline-3.md) | Dependencies: MCP SDK 2.x and System.CommandLine 3.x | Accepted | 2026-12-23 |
| [D20](0020-breaking-changes-until-1-0-shipped-in-one-release-with-a-migration-guide.md) | Breaking changes until 1.0, shipped in one release with a migration guide | Accepted | 2026-12-23 |
| [D21](0021-analyzers-are-never-bundled.md) | Analyzers are never bundled | Accepted (carried over) | 2026-12-28 |
| [D22](0022-compile-against-the-lowest-supported-devtools.md) | Compile against the lowest supported DevTools | Accepted (carried over) | 2026-12-28 |
| [D23](0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md) | Five public contracts under SemVer, and the engine stays internal | Accepted | 2026-12-30 |
| [D24](0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md) | Projects are named, never scanned, and may be added at runtime (supersedes D11) | Accepted | 2026-12-30 |
| [D25](0025-exit-codes-0-to-4-and-the-compilers-text-format.md) | Exit codes 0 to 4, and the compiler's text format | Accepted | 2026-12-30 |
| [D26](0026-analyze-takes-files-and-returns-one-document-for-all-projects.md) | `analyze` takes files and returns one document for all projects | Accepted | 2026-12-30 |
| [D27](0027-al-style-option-names-and-one-name-per-concept.md) | `al`-style option names, and one name per concept | Accepted | 2026-12-30 |
| [D28](0028-parity-fixtures-declare-dependencies-and-ci-downloads-symbols.md) | The parity fixtures declare their dependencies, and CI downloads the symbols | Proposed | 2026-12-31 |
| [D29](0029-match-microsofts-hosts-by-default.md) | Match Microsoft's hosts by default | Accepted | 2027-01-01 |
| [D30](0030-packages-load-in-the-order-in-which-the-projects-were-added.md) | Packages load in the order in which the projects were added | Accepted | 2027-01-01 |
| [D31](0031-version-1-of-the-config-file-has-five-settings-per-project.md) | Version 1 of the `--config` file has five settings per project and nothing else | Proposed | 2027-01-02 |
| [D32](0032-add-project-refuses-a-dependency-cycle-and-a-duplicate-app-id.md) | `add_project` refuses a dependency cycle and a duplicate app ID with `Invalid` | Accepted | 2027-01-01 |
