# D10. The per-call `analyzers` parameter is removed

- **Status:** Accepted
- **Date:** 2026-12-19

- **Decision:** `get_fixes`, `apply_fix`, `apply_fix_all` and `list_rules` lose their `analyzers` parameter; the startup config decides which analyzers load.
- **Rationale:** the host owns the config, not the agent (D9). The parameter never chose the diagnostic: `filePath`, `diagnosticId`, `line` and `column` do, and they stay. The engine already narrows to the analyzers that report the requested rule (F16). `analyze` uses the same name for a result filter, which gave one name two meanings.
- **Rejected:** keep the parameter.
- **Consequences:** `list_rules` can't list the rules of an analyzer the project doesn't configure; its `copFilter` stays. `analyze` keeps its result filter, possibly renamed to match `copFilter` (ARCHITECTURE.md, open question 4).
- **Affects:** WP06.
