# D2. One engine library and one `alcops` command

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** the code is split into `ALCops.Engine`, a .NET 10 library with no MCP or command-line dependency, and one executable whose command `alcops` hosts both the MCP server (`alcops mcp`) and the command-line verbs.
- **Rationale:** Microsoft builds one core with several front-ends: the AL extension's tools, almcp, and the `al` command, which starts almcp's server in its own process and prints the same JSON as the tools (F8). One shared engine gives every front-end the same config, compilation and results, and a new front-end is only a thin translation.
- **Rejected:** the command line in the Analyzers repository (the analyzers are libraries the compiler loads, built for several target frameworks; the tool is a .NET 10 application with its own dependencies and test matrix, and must never bundle the analyzers, D21); an MCP server that calls the command line for each tool call (a new process and a fresh project load per call, losing warm sessions); one executable per front-end (several entry points to install and version).
- **Consequences:** operations in the engine return a result or a `ToolError`, and the hosts only translate them. A test asserts that the engine doesn't reference the MCP SDK. Commands that don't use BC types (`detect-tfm` and `download`, D5) must start without BC DevTools, so the DevTools assembly resolver is registered per subcommand, before any code touches BC types.
- **Affects:** WP05, WP10, WP11.
