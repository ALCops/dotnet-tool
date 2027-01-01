# Spike a. Missing dependency symbols

Confirms F12 for [D12](../../adr/0012-build-parity-with-the-real-compiler-comes-first.md). Run on 2026-12-30, issue #31.

## Question

Does the tool's own compilation (`ProjectLoader`, which `get_fixes`, `apply_fix` and `apply_fix_all` run on) miss what `al compile` reports when a rule needs a symbol from a dependency in `.alpackages`? And does it ignore the compiler options in app.json?

## Answer

Yes, both.

- **Dependency symbols are missing**, although the package is in `.alpackages` and the path is passed on. The tool reports missing-symbol errors that `al compile` doesn't, and `get_fixes` answers `NoDiagnosticAtPosition` for a rule that `al compile` reports at that position. Declaring the references of app.json on the project is enough to close this.
- **`preprocessorSymbols`, `suppressWarnings`, `runtime` and `features` are ignored**, as F12 says. **So is `target`**, which F12 didn't list: the tool compiles every app for the cloud.
- The gap works in both directions. The tool misses fixes, and it also offers fixes for rules that the build suppresses.

D12 stands: the compiler's own manifest helpers close every gap found here.

## Method

The tests are in `tests/ALCops.Mcp.Tests/Spikes/DependencySymbolsSpikeTests.cs` (`dotnet test --filter "Spike=a"`). Each one loads a fixture through `ProjectSessionManager.GetOrLoadProjectAsync` and compiles the same folder with the real compiler.

- **The comparison tests** compare all errors and warnings of the two: file (relative to the project), line, column, severity and ID, and how often each is reported.
- **The `get_fixes` tests** check its answer at the position where `alc` reports the rule. The one that declares the references of app.json also checks that the tool then reports no errors or warnings.

The set-up:

- **The reference is `alc`,** from the same DevTools package. `al compile` passes its arguments straight to it (`CompileCommand` in altool). almcp wasn't used, because WP08 removes it and these tests have to outlive that.
- **The dependency package is built by the test:** `alc` compiles the fixture `Dependency` into the `.alpackages` of the fixture `DependencyConsumer`. Nothing binary is committed and nothing is downloaded. The fixtures leave `platform` and `application` out of app.json, so they need no Microsoft symbols.
- **The options** use the fixture `AppJsonOptionsProject`. Without any option, the tool and `alc` report the same diagnostics; each test then sets one property.
- **The rule with a fix** is PC0037 (use Validate for a field assignment). It needs the table of the field. The same assignment on a table of the project itself is the control.

## Versions

| DevTools | Result |
|---|---|
| 18.0.41.39415 (the compile floor) | as below |
| 18.1.43.24897 (the newest stable) | the same |
| 30.0.47.38153-beta | the same |

Run on Windows 11 with .NET 10 and `ALCops.Analyzers` 1.3.1. CI runs the tests on Ubuntu, Windows and macOS at the floor and across the DevTools matrix on Ubuntu.

## Observations

| Case | `al compile` | The tool |
|---|---|---|
| Table and codeunit of a dependency | no diagnostics | AL0185 twice, AL0247 once |
| PC0037 on a field of the dependency's table | reported | `get_fixes`: `NotFound` / `NoDiagnosticAtPosition` |
| PC0037 on a field of the project's own table (control) | reported | the fix is returned |
| `preprocessorSymbols`: code inside `#if` | compiled, AL0432 reported | not compiled, nothing reported |
| `suppressWarnings`: AL0432 | not reported | reported |
| `suppressWarnings`: PC0037 | not reported | `get_fixes` returns the fix |
| `runtime` 13.0 with syntax from 14.0 | AL0666 (error) | nothing reported |
| `features`: `NoImplicitWith` | AL0118 (error) | AL0604 (warning) |
| `target`: `OnPrem` with an implicit `with` | nothing reported | AL0604 (warning) |

Three tests isolate the cause by changing only the loaded project, not the fixture:

- With `ProjectManifest.GetAllReferences()` set as the project's symbol references, the errors are gone and `get_fixes` returns the fix.
- With `CompilationOptions.WithManifestOptions` and `WithMergedWarningSuppressions`, and `ParseOptions.WithManifestOptions(manifest, includeRuntimeVersion: true)`, all five option cases match `al compile`. These are the calls inside `FileBasedWorkspace`'s helpers (F21).
- With the same calls, `get_fixes` for PC0037 in `suppressWarnings` answers `NotFound` / `NoDiagnosticAtPosition`, where it returned the fix before.

## For WP04

- The tests named `Today_*` pass while the gap exists and fail once it's closed; each message states the outcome that replaces the assertion. The other tests hold before and after. (Done on 2026-12-31 by WP04.2, #115: they assert parity now, under names without the prefix, and stay in this folder with the `Spike` trait.)
- `target` is part of parity. `CreateCompilationOptionsFromManifest` already applies it.
- `al compile` stops at the first stage with errors (parse, declaration, and so on) and leaves out what later stages would report. The tool reports all stages. A comparison needs `/continuebuildonerror+`, or an app with one error looks like a mismatch.
- `alc` resolves an analyzer's dependencies only among the paths it's given. Without `ALCops.Common.dll` and `Microsoft.Dynamics.Nav.Analyzers.Common.dll` it reports AD0001 instead of the rules.
- For open question 3: building the dependency at test time works for our own fixtures, without a download. Fixtures that need the System or Base Application symbols still need another source; this spike didn't test one.

Not covered: `apply_fix` and `apply_fix_all` weren't run separately (they use the same session), nor were InternalsVisibleTo, probing paths and references between loaded projects (F13).
