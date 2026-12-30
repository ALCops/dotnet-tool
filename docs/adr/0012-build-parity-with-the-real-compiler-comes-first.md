# D12. Build parity with the real compiler comes first

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** before other changes, the tool's compilation is made to match the real build: one workspace holds all projects, created with `FileBasedWorkspace`'s manifest helpers (references, compiler and parse options, InternalsVisibleTo, probing paths), with project references between the loaded projects.
- **Rationale:** in 0.x the tool's own compilation declares no references, so it has no dependency symbols, and it ignores app.json's compiler options (F12). Each project is compiled alone (F13), and new symbols aren't picked up until a restart (F15). Diagnostics from almcp and fixes from the tool can therefore disagree, and the in-process `analyze` (D13) would inherit the gap. The helpers exist at the 18.0.41 floor (F21).
- **Rejected:** patch `ProjectLoader` one option at a time (the next missing option would surface as another mismatch); reuse almcp's workspace (it's internal to almcp, which the tool no longer starts, D8).
- **Consequences:** a test first confirms F12 (WP01, spike a). Sessions reload when app.json, the package cache or the config changes. A dependency cycle stops startup and duplicate app IDs are reported, as Microsoft's planner does (F7). Rulesets stay the tool's own implementation, because the compiler's ruleset reader is internal (F21), and a CI test compares the results with `al compile`.
- **Affects:** WP01, WP04.
