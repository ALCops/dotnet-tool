# D18. VS Code updates follow the update channel, inside a supported range

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** the VS Code extension updates the tool according to `alcops.updates.channel` and `alcops.updates.mode`, with prompts, but never offers a version outside the range its own release declares.
- **Rationale:** the launch line, the config file, the edit host protocol and the tool schemas form a contract between the extension and the tool (ARCHITECTURE.md section 13), so a version that breaks it must not reach a released extension, not even on the alpha channel.
- **Rejected:** silent updates within a pinned range (the update channel model was preferred); the latest version on the channel without a range.
- **Consequences:** the tool follows SemVer, and the edit host handshake carries a protocol version the extension checks.
- **Affects:** WP12; vscode-extension work.
