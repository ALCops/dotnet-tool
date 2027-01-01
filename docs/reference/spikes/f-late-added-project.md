# Spike f. A late-added project

Tests what [D24](../../adr/0024-projects-are-named-never-scanned-and-may-be-added-at-runtime.md) assumes about the compiler's workspace, for the one workspace of [D12](../../adr/0012-build-parity-with-the-real-compiler-comes-first.md). Run on 2026-12-30, issue #36.

## Question

When a project is added to a running `FileBasedWorkspace`, do the loaded projects that depend on it switch to a project reference? Is a second add of the same folder a no-op?

## Answer

No to both: the workspace does neither by itself. It does accept both steps from the tool, so D24 stands.

- **A late add changes nothing for the loaded projects.** They keep their symbol reference, their errors and even their compilation. Once the tool replaces the symbol reference by a project reference, the dependent project compiles clean, under the same `ProjectId`.
- **A second add of the same folder makes a second project**, with a new `ProjectId` and its own compilation. When a project then references both, it no longer compiles.
- **The order of the adds doesn't matter.** With the dependency loaded first, the workspace doesn't find it either.
- **A cycle is only noticed when the references are added**, and by then the late project is in the workspace.

What the tool has to do is under [For WP04 and WP06](#for-wp04-and-wp06).

## Method

The tests are in `tests/ALCops.Mcp.Tests/Spikes/LateAddedProjectSpikeTests.cs` (`dotnet test --filter "Spike=f"`). They use a minimal subclass of `FileBasedWorkspace` that adds a folder with the protected manifest helpers (F21) and gives every dependency in app.json as a symbol reference. The steps the workspace lacks are separate methods of that subclass: `SynchronizeReferences` and `AddOnce`.

> **Since WP04.3 (#116, 2026-12-31)** the tests call the tool's own steps instead: `AlProjectWorkspace.AddProject` and `SynchronizeProjectReferences`, and the lookup in `ProjectSessionManager`. They prove the same. That step does not use `TryApplyChanges`, as item 4 below proposed: it applies the references one by one, so another call can see a project with both. The tests `Cycle_IsRefusedBeforeTheAdd` and `SecondAdd_IsRefusedForItsAppId` are new. A chain of three, InternalsVisibleTo between projects and two folders that differ only in case are now covered by `AlProjectWorkspaceTests`. On DevTools 18.x, a package in the cache that uses the loaded dependency loses sight of it once the project reference is there; that is F31.

The fixtures are those of [spike a](a-missing-dependency-symbols.md), instead of the new pair that the issue names: `DependencyConsumer` (A) depends on `Dependency` (B) and uses its table and its codeunit. "Compiles clean" means no errors or warnings. "The same compilation" means the same `Compilation` object.

Every statement below is one of these:

- **Measured:** by the test named with it.
- **Code:** read in the decompiled DevTools (`../nav-sdk-source`) at the tag given.

## Versions

| DevTools | Where | Result |
|---|---|---|
| 18.0.41.39415 (the compile floor) | Windows 11 locally; Windows, Ubuntu and macOS in CI | as below |
| 18.1.43.24897 (the newest stable) | Windows 11 locally; Ubuntu in CI | the same |
| 18.0.41.62505 and 18.0.43.1464 | Ubuntu in CI | the same |
| 30.0.42.11883-beta to 30.0.47.38153-beta, all seven | Ubuntu in CI, the last one also on Windows 11 locally | the same, except for two references to one app ID |

The matrix runs the build made at the floor with the three DevTools DLLs of each version.

Code: `FileBasedWorkspace.cs` and `Workspace.cs` are identical at `v18.0.41.39415` and `v30.0.47.38153-prerelease`, and `Solution.cs` differs only in an external reference loader and one null check.

## Observations

### The dependency added late

All measured. The last column names the test.

| Situation | A's references | A's compilation | Test |
|---|---|---|---|
| B first, then A with a project reference | project | clean | `DependencyFirst_AReferenceGivenAtTheAddIsEnough` |
| B first, then A without one | symbol | the errors below | `DependencyFirst_TheWorkspaceDoesNotFindTheDependencyItself` |
| A alone | symbol | the errors below | `ConsumerAlone_TheDependencyIsAMissingPackage` |
| A, then B | symbol | the same compilation, with the errors below | `LateAdd_ChangesNothingForTheLoadedProject` |
| A, then B, then synchronized | project | a new one, clean | `LateAdd_SynchronizingTheReferencesConnectsTheLoadedProject` |
| Synchronized again | project | the same compilation, and the same `Solution` | `LateAdd_SynchronizingAgainIsANoOp` |

The errors are AL1022 (no package found) without a location, AL0185 for the table and for the codeunit, and AL0247 for the table extension.

- **Synchronizing keeps what's there.** Measured, in the same test: A keeps its `ProjectId` and its `DocumentId`s, and B keeps its compilation.
- **There's nothing to re-order.** Measured, in the same test: `ProjectIds` stays in the order of the adds, and `GetTopologicallySortedProjects` puts B before A.
- **An edit of B reaches A.** Measured (`LateAdd_AnEditOfTheDependencyReachesTheConsumer`): when B's procedure is renamed in the workspace, A reports AL0132 at the call.
- **A package hides the missing step.** Measured (`LateAdd_WithAPackageInTheCache_TheSourceReplacesThePackageOnlyAfterSynchronizing`): with B's package in A's `.alpackages`, A compiles clean against the package, also after B is added with newer source that A's code doesn't fit. Only after synchronizing does A report AL0132. The project then wins over the package, whether or not the symbol reference stays.
- **The workspace accepts a project that is too old.** Measured (`LateAdd_TheWorkspaceAcceptsAProjectThatIsTooOld`): A asks for version 2.0.0.0 and B is 1.0.0.0. With a project reference to B, A finds B's objects. AL1022 stays as long as the symbol reference does, and without it A compiles clean. `SymbolReferenceSpecification.IsSatisfiedBy` is public and gives the right answer beforehand.

### A cycle

B's app.json depends on A as well.

- **`Solution.AddProjectReference` refuses the second reference.** Measured (`Cycle_AddingTheReferencesFailsAfterTheProjectIsAdded`): `InvalidOperationException`, "already transitively references the target project". Nothing is applied, but B is in the workspace, without its references.
- **`Solution.WithProjectReferences` doesn't check.** Measured (`Cycle_WithProjectReferencesIsRefusedHalfwayWhenItIsApplied`): `TryApplyChanges` then throws `ArgumentException`, "will cause a circular reference", after it applied one of the two references.

### The same folder again

- **It's a second project.** Measured (`SecondAdd_MakesASecondProject`), for the same path, a trailing separator, a `..` segment and, on Windows, another casing. The projects that were there keep their compilation.
- **Two references to one app ID break the project.** Measured (`SecondAdd_ReferencingBothBreaksTheConsumer`): on 18.x, A reports AL0275 (ambiguous reference) for each object of B. On 30.x, A reports only AL0999, an internal compiler error ("An item with the same key has already been added"), so all its other diagnostics are gone. Code: the dictionary by app ID behind it, in `ProjectReferencesReferenceManager.cs`, is in every 30.x tag from `v30.0.42.11883-prerelease` on and in no 18.x tag.
- **Only a `ProjectId` can be a duplicate for the workspace.** Measured (`SecondAdd_OnlyTheSameProjectIdIsRefused`): the same `ProjectInfo` twice gives `ArgumentException`. Code (`FileBasedWorkspace.cs`, `v18.0.41.39415`): `CreateProjectInfo` makes a new `ProjectId` on every call.
- **`Solution.FindProject(folder)` finds a loaded folder**, but it compares text. Measured (`FindProject_FindsTheFolderOnlyByItsNormalizedPath`): it doesn't find the folder with a trailing separator or a `..` segment, and it ignores case on every platform. On Linux, two folders that differ only in case are therefore one to it, so it isn't a safe guard.
- **With a lookup of the normalized path in front, the second add is a no-op.** Measured (`SecondAdd_BehindALookupOfTheNormalizedPathIsANoOp`), for the same spellings: the same `ProjectId`, the same `Solution` and the same compilations. The path first goes through `Path.GetFullPath` and `Path.TrimEndingDirectorySeparator`, and is then compared with the folders of the loaded projects: ignoring case on Windows and macOS, ordinally on Linux. The test treats macOS as its default, case-insensitive volume, but no test gives the guard another casing there: that spelling is Windows-only. The tool must follow the casing of the volume.

### What Microsoft does

All from the code.

| | 18.x (`v18.0.41.39415`, `v18.1.43.24897`) | 30.x (from `v30.0.42.11883-prerelease`) |
|---|---|---|
| almcp's MCP mode, after an add | nothing: no project references at all | `SynchronizeLoadedProjectReferences` after every add and after a reload |
| The language server mode | project references from the plan made at startup, so only for projects it was given (none for a scanned root) | the same |

- **The synchronization** (`ALMcpWorkspace.cs`, `v30.0.47.38153-prerelease`) goes over all loaded projects. A symbol reference becomes a project reference when a loaded project has its app ID and satisfies its version (`IsSatisfiedBy`). The rest stay symbol references. F7 said that both modes make project references; it's corrected: the language server mode only for projects it was given (none for a scanned root), the MCP mode only from 30.0.42 on.
- **The guard** (`CompilationService.AddProject`, all three tags) looks the full path up in its own list, ignoring case, and then with `FindProject`. It doesn't trim a trailing separator.
- **No check for a cycle or a duplicate app ID in MCP mode** (`CompilationService.cs`, `ALMcpWorkspace.cs`, all three tags). Those are in `AlLspProjectPlanner.cs`, which `LaunchLspServerCommand.cs` calls before the language server starts, and only when it was given projects. The planner and its `CompilationGraph` are in altool, not in the compiler DLLs that this tool uses. Its graph also counts InternalsVisibleTo and propagated dependencies as edges.

## For WP04 and WP06

After `add_project`, the tool does this itself, one add at a time, because looking up and adding are separate calls:

1. **Look the folder up.** Normalize the path (`GetFullPath`, `TrimEndingDirectorySeparator`) and look it up in the tool's own list, with the path casing of the platform: ordinal on a case-sensitive file system (Linux), ignoring case on Windows and on a default macOS volume. When it's there, return the known project and change nothing. Don't use `FindProject`: with `/w/App` loaded, it would answer an add of the other project `/w/app` with `/w/App`, and that project would never be loaded, without an error.
2. **Read app.json and check before the add.** A project whose app ID another folder already has can't be added next to it. A cycle with the loaded projects is an error. The workspace accepts the project in both cases, so after `OnProjectAdded` the tool would have to remove it again.
3. **Add the project**, with a project reference to each loaded project that satisfies a dependency, and a symbol reference for the rest.
4. **Synchronize the loaded projects.** Replace each symbol reference that the new project satisfies (app ID and `IsSatisfiedBy`) by a project reference. Use `AddProjectReference`, which checks for a cycle before anything is applied, and one `TryApplyChanges`.

Re-ordering isn't needed. Steps 3 and 4 are the same operation as at startup, so WP04 needs only one: add the projects in any order, then synchronize.

- **`add_project` can change the results of other projects.** A project that compiled against a package now compiles against the source, and its diagnostics can differ without an edit of its own. That's the intent of D12, and worth a sentence in the tool's description.
- **WP06 decides** what `add_project` returns for a duplicate app ID and for a cycle.

Not covered: InternalsVisibleTo and propagated dependencies between projects, a chain of more than two projects, two folders that differ only in case on Linux, a folder reached through a symbolic link (a different path text, so only the app ID check catches it), adds that run at the same time, and a change of app.json after the add.
