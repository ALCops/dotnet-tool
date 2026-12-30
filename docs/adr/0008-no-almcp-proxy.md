# D8. No almcp proxy: Microsoft's server is registered next to ALCops

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** the tool never starts Microsoft's almcp; users who want Microsoft's tools register Microsoft's server (`al launchmcpserver`) next to ALCops.
- **Rationale:** once `analyze` runs inside the tool (D13), ALCops needs nothing from almcp. almcp loads every project when it starts and runs with server garbage collection (F6); users who already register Microsoft's server would see every tool twice (F25); and every host gets the same five tools (D1). Dropping the proxy also drops its process management, argument builder, tool-list wait and reconnect logic.
- **Rejected:** proxy only `al_downloadsymbols` by default (a full almcp process for one tool); proxy everything by default, as 0.x does (duplicates, and 16 extra tool descriptions); an opt-in `--proxy` in 1.0 (code kept for little gain; it can still be added in 1.x without breaking anyone).
- **Consequences:** symbols come from Microsoft's server or VS Code. The shell command `al downloadsymbols` is no alternative, because it only exists in prerelease DevTools (F10). `analyze` stops with guidance when a project's package cache lacks its symbols. The error reasons `NoProxy`, `AlmcpNotFound`, `AlmcpNotReady` and `AlmcpCallFailed` disappear.
- **Affects:** WP07, WP08, WP12.

> **Clarification (2026-12-30):** this record does not make ALCops a replacement for Microsoft's server. ALCops relies on it for everything except analysis and fixes (build, symbols, publish, tests, object ids, symbol search), and agents register both side by side. What the record rejects is only wrapping it: starting almcp as a child process and re-exposing its tools. ALCops compiles in-process because its code fix providers need the compilation in the same process, and Microsoft's server has no fix tool (F27).
