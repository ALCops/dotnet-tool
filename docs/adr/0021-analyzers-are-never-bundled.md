# D21. Analyzers are never bundled

- **Status:** Accepted (carried over from ALCops/mcp-server)
- **Date:** 2026-12-28

- **Decision:** the tool never ships analyzer DLLs: Microsoft's cops and third-party analyzers come from the configured DevTools and paths, and ALCops' own analyzers are downloaded at runtime for the detected target framework.
- **Rationale:** cop DLLs pinned beside a different `Microsoft.Dynamics.Nav.CodeAnalysis` caused `AD0001` and `MissingMethodException` failures (mcp-server issue #10).
- **Rejected:** bundling the analyzers in the package.
- **Consequences:** `ALCops.Analyzers` is referenced by the tests only. `--alcops-analyzers` controls the download (`latest`, `prerelease`, a version, or `off`), and the cache lives in `~/.alcops/analyzers/<tfm>/<version>/`.
- **Affects:** all work packages.
