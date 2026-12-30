# D16. The VS Code extension downloads the package and runs it on the .NET runtime

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** the VS Code extension downloads the `ALCops` package from NuGet with its existing download code, extracts it into one folder per version in its global storage, and starts `dotnet <EntryPoint> mcp` on the .NET 10 runtime: the system `dotnet` when it qualifies, otherwise `dotnet.acquire`.
- **Rationale:** AL 18 already needs the .NET 10 runtime (F5), and the package needs only the runtime (F17). `dotnet tool install` needs the .NET SDK, and on Windows a running tool locks its launcher during updates.
- **Rejected:** `dotnet tool install` (vscode-extension PR #112); bundling the tool in the extension's VSIX (it would tie the two release cycles together).
- **Consequences:** `EntryPoint` is read from the package's `DotnetToolSettings.xml`, not hardcoded. Old versions stay until no process uses them.
- **Affects:** WP10, WP13; vscode-extension work.
