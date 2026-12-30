# D13. `analyze` runs inside the tool

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** `analyze` computes compiler and analyzer diagnostics from the tool's own session instead of calling almcp's `al_compile`.
- **Rationale:** analyze, fix and verify then share one engine, one config and one snapshot of the files. VS Code never starts almcp (D1, D8), so `analyze` must work without it. It also removes 0.x's caveat that `analyze` can be stale right after a fix, while almcp's file watcher catches up.
- **Rejected:** keep `analyze` on almcp (it needs the proxy, and VS Code would have no `analyze`).
- **Consequences:** depends on build parity (D12). A CI test compares the results with `al compile` across the DevTools version matrix, and time and memory are measured on the Base Application before 1.0. The 0.x rule that duplicating almcp is a regression no longer applies.
- **Affects:** WP07.
