# D7. Windows, Linux and macOS are first-class platforms

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** the tool supports Windows, Linux and macOS on x64 and arm64, and CI builds and tests it on all three operating systems.
- **Rationale:** maximum compatibility is a goal, and parts of the design differ per operating system: the edit host uses a named pipe on Windows and a Unix socket elsewhere, file names are case-sensitive on Linux, and file locks behave differently. CI runs on Ubuntu only today (F19).
- **Rejected:** Ubuntu-only CI with manual checks on the other systems.
- **Consequences:** CI runs on Windows, Ubuntu and macOS; the DevTools version matrix may stay on Ubuntu to keep CI time reasonable. No Windows-only dependency is accepted. The documentation covers agents started outside a terminal that lack `~/.dotnet/tools` on their PATH, with the full tool path or `dnx` as the way out.
- **Affects:** WP02, WP09, WP10, WP11, WP12.

> **Clarification (2026-12-30):** [spike c](../reference/spikes/c-agent-launch-environment.md) measured how Claude Code and Copilot CLI, started from a terminal, start the tool on Windows, and the decision stands. For an agent that lacks `~/.dotnet/tools` on its PATH, the way out is the full tool path. `dnx` is one only when `dotnet` is on PATH, and it needs a connection, so the documentation shows it for trying the tool out. Codex, Linux and macOS, and agents started from the desktop weren't measured (issue #41).
