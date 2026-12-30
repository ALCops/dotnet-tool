# D27. `al`-style option names, and one name per concept

- **Status:** Accepted
- **Date:** 2026-12-30

- **Decision:** every option is spelled as Microsoft's `al` spells its own, lowercase without separators (`--devtoolspath`, `--alcopsanalyzers`, `--edithost`, `--projects`, `--config`, `--settingspath`, `--workspacefile`, `--format`, `--severities`, `--analyzers`, `--ruleids`, `--limit`), and one concept has one name across tools and verbs: `analyzers` is the filter on both `analyze` and `list_rules`, and `hasFix` the field on both.
- **Rationale:** D9 already fixed the shared options to `al`'s spelling, so a second style would give one tool two rules. An AL developer can copy options between `al` and `alcops`. R12 pins every name in 1.0, so the rule is chosen once. Agents learn one filter name and one field name.
- **Rejected:** kebab-case with `al`'s spelling as hidden aliases for the shared options (two spellings forever, and our help shows one while Microsoft's docs show the other); both spellings everywhere (the contract doubles, and the docs pick one anyway); `copFilter` on both tools (jargon in the command line, and the break lands on `analyze`, the more used tool); keeping both names (two names for one concept in the 1.0 contract).
- **Consequences:** `list_rules`' `copFilter`, a single name, becomes `analyzers`, a list; a value that looks like an analyzer spec (`${CodeCop}`, a path, a `.dll` name) is `Invalid` with guidance, so a 0.x caller of the removed `analyzers` parameter (D10) gets a clear error instead of an empty list; `list_rules`' `hasCodeFix` becomes `hasFix`; a test over the tool schemas enforces the naming rule; 0.x's `--devtools-path` becomes `--devtoolspath`; the environment variables `BCDEVELOPMENTTOOLSPATH`, `ALCOPS_ANALYZERS` and `ALCOPS_ANALYZERS_CACHE` keep their names; the launch line in the host contract uses the new spellings.
- **Affects:** WP06, WP10, WP12; vscode-extension work (the launch line); habit-hooks-al (R12).
