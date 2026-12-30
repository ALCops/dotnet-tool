# D9. Configuration is explicit

- **Status:** Accepted
- **Date:** 2026-12-28

- **Decision:** a project's analyzers, ruleset, external-ruleset setting, package cache and probing paths come only from command-line flags, a `--config` file, or a settings file the user names (`--settingspath` or `--workspacefile`); nothing is discovered from disk.
- **Rationale:** a file scan can't see the user, workspace-file and folder settings that VS Code resolves (F4), and 0.x reads config from four places that can disagree (F11). Microsoft's tools are explicit too (F6, F7). The two pointers let users reuse their VS Code settings without copying them into `.mcp.json`, while they still name the file.
- **Rejected:** discovery with a priority order (still blind to settings outside the project folder); flags and `--config` only (copies drift from what VS Code uses).
- **Consequences:** options shared with Microsoft's tools use `al`'s names: `--codeanalyzers`, `--ruleset`, `--packagecachepath`, `--assemblyprobingpaths`. One config applies to all projects; only `--config` can differ per project. Flags win over `--settingspath`, which wins over a workspace file's inline settings; Microsoft lets the settings file override flags instead (F7). `--config` can't be combined with the pointers. Relative paths resolve against each project folder, and the tool resolves `${CodeCop}`-style variables and `${analyzerFolder}`. A folder's own `.vscode/settings.json` inside a workspace isn't read. Missing or invalid config stops startup with a message that names the fix, and the effective config is logged. The 0.x Quick Start without arguments stops working (D20).
- **Affects:** WP06, WP10, WP12; vscode-extension work.
