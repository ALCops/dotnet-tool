# D25. Exit codes 0 to 4, and the compiler's text format

- **Status:** Accepted
- **Date:** 2026-12-30

- **Decision:** every verb exits with 0 (completed, nothing to report), 1 (completed, something to report), 2 (usage or configuration error), 3 (the environment is unavailable) or 4 (an internal fault); a code of 2 or higher never comes with a result document; `--format text` prints each diagnostic as `path(line,col): severity ID: message [analyzer]`.
- **Rationale:** habit-hooks must tell "completed" from "did not complete" by the exit code alone (R1, R7). Scripts can tell "fix your configuration" (2) from "install the DevTools" (3) from "report a bug" (4) without parsing stderr. The text line is the compiler's own canonical format, which VS Code's `msCompile` problem matcher and most CI log parsers already read.
- **Rejected:** three codes, 0, 1 and 2 for everything else (scripts parse stderr to tell a configuration mistake from a missing DevTools install); failing on errors only by default with a `--fail-on` severity (one more option in the 1.0 contract, and exit 1 would mean "at or above a threshold" that habit-hooks must set explicitly; it stays additive for 1.x); exit 0 with diagnostics in the document (R1 forbids it).
- **Consequences:** `analyze` exits 1 whenever the filtered result holds any diagnostic, so CI narrows with `--severities`; for the fix verbs, exit 1 covers a conflict, no fix found, and a fix refused as `Stale` or `Ambiguous`; `Invalid` maps to 2, `Unavailable` (no DevTools, an analyzer that failed to load or crashed, missing symbols) to 3, and `Faulted` to 4; for 2 and up, stdout stays empty and stderr carries the error envelope; `detect-tfm` and `download` use the same table; the codes and the text format are pinned by snapshot tests (D23); a `--fail-on` threshold and new codes can be added in 1.x, and consumers treat any unknown code of 2 or higher as "not completed".
- **Affects:** WP07, WP10, WP11, WP12; habit-hooks-al.
