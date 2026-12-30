# D17. In VS Code, the extension applies the edits

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** when the VS Code extension starts the tool, the tool sends its edits through the edit host (D14), and the extension refuses them on unsaved changes or a hash mismatch, or else applies them as one `WorkspaceEdit` and saves.
- **Rationale:** writes from outside the editor collide with unsaved changes and can't be undone in the editor; the diagnostics refresh either way (F3).
- **Rejected:** disk writes in the first release and the edit host later (the collision risk would ship first); the extension as an MCP client with its own VS Code tools (more code, and every tool schema repeated in the extension).
- **Consequences:** saving can run format-on-save and code-actions-on-save, so results report the final file on disk, not only the computed fix. A large fix-all loads every changed file into VS Code, as the AL extension's own fix-all does.
- **Affects:** WP09; vscode-extension work.
