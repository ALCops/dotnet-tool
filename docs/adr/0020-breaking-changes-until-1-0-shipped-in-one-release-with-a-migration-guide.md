# D20. Breaking changes until 1.0, shipped in one release with a migration guide

- **Status:** Accepted
- **Date:** 2026-12-23

- **Decision:** until 1.0.0, breaking changes are allowed, and they reach users together in the 1.0.0 release of `ALCops`, with one migration guide for users of `ALCops.Mcp` and `@alcops/core`.
- **Rationale:** both packages are below 1.0 with few users, and one migration is easier than several.
- **Rejected:** keep `ALCops.Mcp` compatible while redesigning.
- **Consequences:** the migration guide covers the package, the command, the configuration, the projects, the removed proxy, the removed `analyzers` parameter and the `@alcops/core` commands (ARCHITECTURE.md section 15).
- **Affects:** WP12, WP13.
