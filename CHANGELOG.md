# Changelog

Changes to the tool's public contracts ([D23](docs/adr/0023-five-public-contracts-under-semver-and-the-engine-stays-internal.md)) and other changes that users notice. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- `tools/list` no longer has `execution.taskSupport`. ModelContextProtocol 2.0 moved tasks to a separate package. The server never declared the `tasks` capability, so no client could use it.
- `tools/list` lists the native tools in name order. The order used to depend on the compiler and the processor count.
- The server also speaks MCP protocol 2026-07-28, where `serverInfo` is in `_meta` under `io.modelcontextprotocol/serverInfo`. `initialize` asking for 2026-07-28, or for a version that sorts after it, now gets error -32022 instead of an answer with 2025-11-25. Apart from the two changes above, the answers to clients of older versions are unchanged.
- `get_fixes`, `apply_fix` and `apply_fix_all` compile a project with the references and options of its app.json, as `al compile` does ([D12](docs/adr/0012-build-parity-with-the-real-compiler-comes-first.md)). They see the symbols of dependencies and follow `suppressWarnings`, `features`, `preprocessorSymbols`, `runtime`, `target` and `internalsVisibleTo`, so they can find other diagnostics and fixes than before.
- The `NotFound` error of these three tools has `detail` when packages of dependencies could not be loaded: one line per compiler error, such as `AL1022: ...`. `error` and `reason` are unchanged. Only the reasons that missing symbols can explain have it: `NoDiagnosticAtPosition`, `NoFixForDiagnostic`, `NoFixForEquivalenceKey` and `UnsupportedFix`.
- Every answer of `apply_fix_all` that is not an error has the same lines in `warning` when packages of dependencies could not be loaded, after a sentence that says that occurrences can be missing: with and without occurrences, dry runs included. The other fields are unchanged, so zero occurrences is still a success with `applied: false` and `diagnosticsFound: 0`.
- The `warning` of `apply_fix_all` about a `filePath` that is ignored with `scope='project'` now says that the scope is the whole project. It used to say that the fix was applied, also on a dry run and without occurrences.
- `al.assemblyProbingPaths` in `.vscode/settings.json` is now used, by these three tools and by `analyze` and the `al_*` tools. A `dotnet` type in one of those folders is no longer reported as missing.
- For these three tools, a dependency on another project that is loaded in the same server compiles against its source instead of its package, so its latest changes count and it needs no package. The loaded project must have at least the version that app.json asks for; when it is older, the package is still used ([D24](docs/adr/0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md)). A project is loaded when one of these tools is first called for it.
- These three tools answer with an error that names the folders when a project cannot be loaded next to the loaded ones: a second folder with the same app ID, such as another checkout of the same app, or a dependency cycle. To use the other folder, restart the server.
