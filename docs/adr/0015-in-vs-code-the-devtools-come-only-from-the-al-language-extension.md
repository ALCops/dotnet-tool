# D15. In VS Code, the DevTools come only from the AL Language extension

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** the VS Code extension always passes the AL Language extension's `bin` folder as the DevTools path, and doesn't offer the server when that folder is unusable.
- **Rationale:** users expect the compiler and analyzers of their AL extension, and a globally installed NuGet DevTools can be a different version entirely (F20).
- **Rejected:** fall back to the tool's own DevTools search (the editor and the agent would silently use different compilers).
- **Consequences:** AL Language extension 18 or later is required. The extension passes `--alcops-analyzers off`, because it installs the ALCops analyzers into that folder itself.
- **Affects:** WP12 (host contract); vscode-extension work.
