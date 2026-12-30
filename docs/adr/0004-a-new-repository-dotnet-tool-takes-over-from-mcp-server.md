# D4. A new repository, `dotnet-tool`, takes over from `mcp-server`

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** the tool lives in a new repository, `ALCops/dotnet-tool`, which starts with the design documents; the code of `ALCops/mcp-server` moves in with its history and tags, and `mcp-server` is archived at the 1.0 release.
- **Rationale:** the organization names repositories after their distribution channel (`vscode-extension`, `azure-devops-extension`, `npm-package`), and this is the .NET tool. "ALCops" alone is ambiguous with the project, and "DevTools" means Microsoft's BC development tools throughout this code. Starting with the documents follows the `rulebook` repository.
- **Rejected:** rename `mcp-server` (it keeps the issues and redirects old URLs, but a fresh repository that starts from the design was preferred); `tools` (vague, since the npm package is also a tool); `cli` or `mcp` (each names one interface); `alcops-tool` (no other repository repeats the organization's name).
- **Consequences:** WP02 merges `mcp-server`'s history with `git merge --allow-unrelated-histories` and pushes its tags, so `git blame` and GitVersion keep working, and transfers the open issues. An archived repository stays readable, so links to `mcp-server` keep working, but GitHub doesn't redirect them as it would after a rename.
- **Affects:** WP00, WP02, WP13.
