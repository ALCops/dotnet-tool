# D3. One package, `ALCops`, is both a .NET tool and an MCP server

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** the tool ships as one NuGet package with the ID `ALCops` and the command `alcops`, marked with the package types `DotnetTool` and `McpServer` and carrying a `.mcp/server.json`.
- **Rationale:** NuGet's `McpServer` type always comes with `DotnetTool`, so one package is both an installable tool and a listed MCP server, and nuget.org shows a ready-made configuration that starts it with `dnx` (F22). One package serves agents, scripts, CI and the VS Code extension. The ID doesn't name one interface, so future subcommands fit without another rename.
- **Rejected:** keep `ALCops.Mcp`, or rename it to `ALCops.Cli` (each names one interface); `ALCops.Tools` or `ALCops.Tool` (the plain ID was preferred); two packages, one for the command line and one for the MCP server (a .NET tool package carries all its dependencies, so two copies of the engine to publish and version, F17).
- **Consequences:** `server.json` passes `mcp` through `packageArguments`. `ALCops.Mcp` is deprecated on NuGet with `ALCops` as the alternative, and the `ALCops.` ID prefix reservation is requested, because no ALCops package is prefix-verified today (F22). The package description and README say that the analyzers are `ALCops.Analyzers`, because the plain ID can read like the umbrella package.
- **Affects:** WP10, WP12, WP13.
