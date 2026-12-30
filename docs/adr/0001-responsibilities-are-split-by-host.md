# D1. Responsibilities are split by host

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** inside VS Code the AL Language extension stays responsible for build, diagnostics, symbols, publish and debugging, and ALCops adds `analyze`, the rule list and the code fix tools; outside VS Code, `alcops mcp` offers the same five tools next to Microsoft's AL MCP server.
- **Rationale:** the AL extension already registers ten language model tools for build, diagnostics and symbols, and already offers the ALCops code fixes in the editor (F1, F2). What agents lack is what ALCops adds: analysis with every configured analyzer, the rule list and code fixes; almcp has no fix tool. Repeating the rest would give agents duplicate tools and load every project a second time (F6).
- **Rejected:** proxy almcp in every host (duplicate tools and a second full workspace in memory, F1, F6, F25); native VS Code tools on the AL language server's code actions instead of an MCP server (the code actions carry no diagnostics, so the fix for a given rule can't be targeted; no preview; a second fix implementation, F2).
- **Consequences:** every host gets the same five tools (D8). The VS Code extension starts the tool and applies its edits (D15 to D18). Microsoft's server stays the agents' source for symbols, build, publish and tests.
- **Affects:** WP07, WP08, WP12; vscode-extension work.
