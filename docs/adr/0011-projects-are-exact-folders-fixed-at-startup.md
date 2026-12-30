# D11. Projects are exact folders, fixed at startup

- **Status:** Superseded by [D24](0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md) on 2026-12-30
- **Date:** 2026-12-28

- **Decision:** projects come only from `--projects`, where every entry must contain app.json, or from `--workspacefile`, whose folders without app.json are skipped and logged; one of the two is required, nothing is scanned, and the set doesn't change while the tool runs.
- **Rationale:** Microsoft's MCP server also loads exactly the folders it's given (F6). The working directory is whatever the agent chose, and a wrong guess would scan the wrong folder without anyone noticing. Every project needs config (D9).
- **Rejected:** scan below named folders with almcp's rules (F7); scan the working directory by default, as 0.x does; an add-project tool like `al_addproject`.
- **Consequences:** repositories with several apps list each app or point at their workspace file. Zero projects stops startup. Tools accept only these projects, `projectPath` is inferred from `filePath` where possible, and `analyze` without `projectPath` covers all projects, where 0.x checks only the first (F14). In VS Code, the extension passes exactly the folders the AL extension treats as projects, and updates the server definition when they change.
- **Affects:** WP06, WP07; vscode-extension work.
