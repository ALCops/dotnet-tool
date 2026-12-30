# D6. The command line ships complete in 1.0

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** 1.0 ships `alcops mcp` together with the verbs `analyze`, `rules`, `fixes`, `fix`, `fix-all`, `detect-tfm` and `download`, which print JSON by default (`--format text` for people) and return documented exit codes.
- **Rationale:** agents that prefer the shell, such as Codex and Claude Code, spend no context on tool descriptions until they run a command; scripts and CI get code fixes from the command line, which no AL tool offers today (F9). The verbs print the same JSON as the MCP tools, so there is one contract to test.
- **Rejected:** `alcops mcp` in 1.0 and the verbs in 1.x (a smaller 1.0, but the whole command belongs in the first stable contract); no command line, keeping `alcops-mcp`.
- **Consequences:** the options, the output and the exit codes are part of the 1.0 contract. Each call loads its projects from scratch, which is acceptable for scripts and CI. The command changes from `alcops-mcp` to `alcops mcp`, so every MCP configuration changes once (D20).
- **Affects:** WP10, WP11, WP12.
