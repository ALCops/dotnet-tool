# D22. Compile against the lowest supported DevTools

- **Status:** Accepted (carried over from ALCops/mcp-server)
- **Date:** 2026-12-28

- **Decision:** the tool compiles against the lowest supported stable BC DevTools, 18.0.41.39415 today, and CI tests the same build against every newer stable release and the upcoming prereleases; the DevTools DLLs never enter the package.
- **Rationale:** compiling against the floor keeps the tool working with every newer DevTools. Microsoft's DLLs are proprietary, so they're referenced without being copied to the output (`Private=false`) and found at runtime.
- **Rejected:** compile against the latest DevTools (it would break on older installations).
- **Consequences:** an API that only exists in newer DevTools needs a runtime check. At runtime the DevTools come from `--devtools-path`, `BCDEVELOPMENTTOOLSPATH` or the dotnet tool store; `detect-tfm` and `download` need none (D5).
- **Affects:** all work packages.
