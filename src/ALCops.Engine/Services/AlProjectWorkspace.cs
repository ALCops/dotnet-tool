using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.CommandLine;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces.Host;

namespace ALCops.Engine.Services;

/// <summary>
/// The one workspace that holds every loaded AL project. <see cref="ProjectSessionManager"/> owns it.
/// It is built on <see cref="FileBasedWorkspace"/> for that class's manifest helpers, which map app.json
/// to a project the way the compiler does (D12).
/// </summary>
internal sealed class AlProjectWorkspace : FileBasedWorkspace
{
    /// <summary>See <see cref="GetCompilationAsync"/>. Never disposed: it holds no wait handle, and a call may still be in it.</summary>
    private readonly SemaphoreSlim _symbolGate = new(1, 1);

    /// <summary>
    /// Held by everything that changes the solution. <see cref="SynchronizeProjectReferences"/> and
    /// <see cref="ReloadProjectAsync"/> replace the whole solution, and a change that they do not know about would get
    /// lost. The workspace has a lock of its own for the other changes, but does not share it.
    /// </summary>
    private readonly Lock _solutionLock = new();

    /// <summary>
    /// Per project the references that its app.json declares: <see cref="DeclaredReferences"/>. Read and written inside
    /// <see cref="_solutionLock"/>.
    /// </summary>
    private readonly Dictionary<ProjectId, IReadOnlyList<SymbolReferenceSpecification>> _declaredReferences = [];

    /// <summary>
    /// The projects in the order in which they were added: <see cref="WithLoadedDependencies"/>. The solution does not
    /// keep that order, because a reloaded project becomes its last one. Read and written inside
    /// <see cref="_solutionLock"/>; whatever removes a project for good has to remove it here too.
    /// </summary>
    private readonly List<ProjectId> _addOrder = [];

    /// <summary>
    /// Per project what the compiler reported when it loaded the references, and which of that is about a dependency.
    /// Written inside <see cref="_symbolGate"/>.
    /// </summary>
    private readonly ConcurrentDictionary<ProjectId, (ImmutableArray<Diagnostic> Reported, IReadOnlyList<string> Failures)> _loadFailures = new();

    public AlProjectWorkspace()
        : base(HostServices.DefaultHost, "ALCops.Mcp")
    {
    }

    public override bool CanApplyChange(ApplyChangesKind feature) => true;

    /// <summary>
    /// Describes the project at <paramref name="projectPath"/> (absolute) as <paramref name="appJson"/>, the
    /// text of its app.json, declares it, without documents and without adding it. <paramref name="props"/> is the
    /// Directory.App.Props.json that fills it in (<see cref="ProjectInputs.Props"/>). Every dependency is a symbol reference that
    /// is looked up in <paramref name="packageCachePaths"/>. What the compiler has to say about app.json goes into
    /// <paramref name="diagnostics"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The compiler cannot read app.json.</exception>
    public ProjectInfo CreateProject(
        string projectPath,
        string appJson,
        (string Path, string Text)? props,
        IReadOnlyList<string> packageCachePaths,
        IReadOnlyList<string> assemblyProbingPaths,
        List<Diagnostic> diagnostics)
    {
        var manifest = ReadManifest(projectPath, appJson, props, diagnostics);

        return CreateProjectInfo(
            projectPath,
            assemblyName: manifest.AppManifest.AppName,
            packageCachePaths: [.. packageCachePaths],
            options: CreateCompilationOptionsFromManifest(manifest),
            parseOptions: CreateParseOptionsFromManifest(manifest),
            symbolReferences: manifest.GetAllReferences(),
            internalsVisibleToModules: manifest.AppManifest.GetInternalsVisibleToModules(),
            probingFolders: [.. assemblyProbingPaths],
            projectDefinition: CreateProjectDefinitionFromManifest(manifest));
    }

    /// <summary>
    /// What <see cref="FileBasedWorkspace.LoadProjectManifest"/> does, on texts instead of the files. That
    /// helper reads app.json and its props file itself. It never returns when a save has truncated app.json since the
    /// caller checked it, and goes on without the variables when that happens to the other.
    /// </summary>
    private static ProjectManifest ReadManifest(
        string projectPath, string appJson, (string Path, string Text)? props, List<Diagnostic> diagnostics)
    {
        var appJsonPath = Path.Combine(projectPath, "app.json");
        var manifestProps = props is { } file ? ProjectManifestProps.ReadFromString(file.Path, file.Text, diagnostics) : null;
        var manifest = ProjectManifest.ReadFromString(appJsonPath, appJson, manifestProps, diagnostics)
            ?? throw new InvalidOperationException(
                $"The compiler cannot read {appJsonPath}: " +
                string.Join("; ", diagnostics.Select(d => d.GetMessage())));

        manifest.AppManifest.Validate(appJsonPath, new RelativeFileSystem(projectPath), diagnostics);
        return manifest;
    }

    /// <summary>
    /// Adds the project, its documents included, in one step under the workspace's own lock. Not
    /// <see cref="Workspace.TryApplyChanges"/>, which refuses a solution that another project's add or
    /// refresh has overtaken. It references no other project until
    /// <see cref="SynchronizeProjectReferences"/>. One add at a time: the caller has the gate.
    /// </summary>
    /// <exception cref="ProjectConflictException">
    /// A loaded project has the same app ID, or depends on this one while this one depends on it. The
    /// workspace itself accepts both. Nothing is added.
    /// </exception>
    public void AddProject(ProjectInfo projectInfo)
    {
        lock (_solutionLock)
        {
            ThrowIfConflicting(projectInfo, "load");
            OnProjectAdded(projectInfo);
            _addOrder.Add(projectInfo.Id);
        }
    }

    /// <summary>
    /// Replaces everything but the documents of the loaded project <paramref name="id"/> by what
    /// <paramref name="described"/>, from <see cref="CreateProject"/>, says, and synchronizes the project references of
    /// all projects. It is one step for the same reason as <see cref="SynchronizeProjectReferences"/>, and the project and
    /// its documents keep their ids, so that a call that is working on the old state still finds them. One reload at a
    /// time: the caller has the gate.
    /// <para>
    /// The reloaded project and the projects that depend on it load their packages again. The compiler's shared
    /// loader gives them the modules it has, so <paramref name="packagesChanged"/> first makes it forget those that
    /// the project declares. What it cannot be made to forget through a public API is the list of dependencies of a
    /// package, which it also keeps for a package it did not find (F15, #123).
    /// </para>
    /// </summary>
    /// <exception cref="ProjectConflictException">As for <see cref="AddProject"/>. Nothing is changed.</exception>
    public async Task ReloadProjectAsync(
        ProjectId id, ProjectInfo described, bool packagesChanged, CancellationToken ct)
    {
        IReadOnlyList<(Project Project, Project Target)> connected;

        // No project loads packages now, which could put the old ones back into the shared loader.
        await _symbolGate.WaitAsync(ct);
        try
        {
            lock (_solutionLock)
            {
                var solution = CurrentSolution;
                var loaded = solution.GetProject(id)!;
                var reloaded = WithId(described, id).WithDocuments(CreateProjectInfo(loaded).Documents);
                ThrowIfConflicting(reloaded, "reload");

                // Only for its effect on the loader: the solution that it returns is not used.
                if (packagesChanged)
                    _ = solution.RemoveSymbolReferences(id, [.. DeclaredReferences(loaded), .. reloaded.SymbolReferences]);

                _declaredReferences[id] = reloaded.SymbolReferences;
                var changed = Synchronize(solution.RemoveProject(id).AddProject(reloaded), out connected);

                // Setting the package caches, here to what they are, is what makes the compiler load references again.
                changed = changed.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(id)
                    .Aggregate(changed, (fork, dependent) =>
                        fork.WithProjectPackageCachePath(dependent, fork.GetProject(dependent)!.PackageCachePaths));

                _ = RaiseWorkspaceChangedEventAsync(
                    WorkspaceChangeKind.ProjectReloaded, solution, SetCurrentSolution(changed), id);

                // The reloaded project gets all its project references anew. Only those that it did not have are news.
                connected = [.. connected.Where(c => c.Project.Id != id
                    || loaded.ProjectReferences.All(reference => reference.ProjectId != c.Target.Id))];
            }

            _loadFailures.TryRemove(id, out _);
        }
        finally
        {
            _symbolGate.Release();
        }

        LogConnected(connected);
    }

    /// <summary>What <see cref="CreateProject"/> sets, with another id: <see cref="ProjectInfo"/> cannot change it.</summary>
    private static ProjectInfo WithId(ProjectInfo info, ProjectId id) =>
        ProjectInfo.Create(
            id,
            info.Version,
            info.Name,
            info.AssemblyName,
            info.Language,
            info.FilePath,
            packageCachePaths: info.PackageCachePaths,
            compilationOptions: info.CompilationOptions,
            parseOptions: info.ParseOptions,
            symbolReferences: info.SymbolReferences,
            internalsVisibleToModules: info.InternalsVisibleToModules,
            assemblyProbingPaths: info.AssemblyProbingPaths,
            projectDefinition: info.ProjectDefinition);

    /// <summary>
    /// Replaces every symbol reference that a loaded project satisfies, by app ID and version, by a project
    /// reference, as Microsoft's hosts do (D29): the project then compiles against the source and no longer
    /// against a package. The compiler's workspace never does this itself, so it has to run after every add.
    /// A project reference that no longer satisfies what app.json declares becomes that symbol reference again.
    /// Does nothing when there is nothing to replace.
    /// <para>
    /// All references change in one step, so that no snapshot has a project reference next to the symbol reference
    /// it replaces: the compiler then converts the dependency's source for the symbol reference, which can fail
    /// (AL1024). <see cref="Workspace.TryApplyChanges"/> is not one step. It applies reference by reference, and every
    /// one is visible to other calls.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">The references would make a cycle. Nothing is changed.</exception>
    public void SynchronizeProjectReferences()
    {
        IReadOnlyList<(Project Project, Project Target)> connected;
        lock (_solutionLock)
        {
            var solution = CurrentSolution;
            var synchronized = Synchronize(solution, out connected);
            if (synchronized == solution)
                return;

            _ = RaiseWorkspaceChangedEventAsync(
                WorkspaceChangeKind.SolutionChanged, solution, SetCurrentSolution(synchronized));
        }

        LogConnected(connected);
    }

    /// <summary>
    /// <paramref name="solution"/> with the references of <see cref="SynchronizeProjectReferences"/>, and in
    /// <paramref name="connected"/> the project references that are new.
    /// </summary>
    private Solution Synchronize(Solution solution, out IReadOnlyList<(Project Project, Project Target)> connected)
    {
        var references = (
            from project in solution.Projects
            from symbol in DeclaredReferences(project)
            select (Project: project, Symbol: symbol, Target: solution.Projects.FirstOrDefault(
                target => target.Id != project.Id && IsSatisfiedBy(symbol, target)))).ToLookup(r => r.Project.Id);

        // All that go before any that come: the order of a dependency that turned around.
        var added = new List<(Project Project, Project Target)>();
        var synchronized = solution;
        foreach (var project in solution.Projects)
        {
            // app.json can declare a dependency twice.
            var targets = references[project.Id].Select(r => r.Target).OfType<Project>().Distinct().ToList();
            added.AddRange(targets
                .Where(target => project.ProjectReferences.All(reference => reference.ProjectId != target.Id))
                .Select(target => (project, target)));
            synchronized = project.ProjectReferences
                .Where(reference => targets.All(target => target.Id != reference.ProjectId))
                .Aggregate(synchronized, (fork, reference) => fork.RemoveProjectReference(project.Id, reference));
        }

        // Looks for a cycle in all references together.
        synchronized = added.Aggregate(synchronized, (fork, a) =>
            fork.AddProjectReference(a.Project.Id, new ProjectReference(a.Target.Id, a.Target.FilePath!)));

        foreach (var project in solution.Projects)
        {
            var symbols = references[project.Id].Where(r => r.Target is null).Select(r => r.Symbol).ToList();
            var replaced = project.SymbolReferences.Except(symbols).ToList();
            if (replaced.Count > 0)
                synchronized = synchronized.RemoveSymbolReferences(project.Id, replaced);
            if (!symbols.SequenceEqual(synchronized.GetProject(project.Id)!.SymbolReferences))
                synchronized = synchronized.WithProjectSymbolReferences(project.Id, symbols);
        }

        connected = added;
        return synchronized;
    }

    /// <summary>
    /// The references of app.json. Once a project reference has replaced one of them, the solution no longer has it nor
    /// the version that was asked for. <see cref="Synchronize"/> does that and calls this first, so the references are
    /// complete when they are recorded.
    /// </summary>
    private IReadOnlyList<SymbolReferenceSpecification> DeclaredReferences(Project project)
    {
        if (!_declaredReferences.TryGetValue(project.Id, out var references))
            _declaredReferences[project.Id] = references = project.SymbolReferences;
        return references;
    }

    private static void LogConnected(IReadOnlyList<(Project Project, Project Target)> connected)
    {
        foreach (var (project, target) in connected)
            Console.Error.WriteLine($"{FolderOf(project)} now compiles against the source of {target.Name} in {FolderOf(target)}.");
    }

    private static bool IsSatisfiedBy(SymbolReferenceSpecification symbol, Project project) =>
        project.ProjectDefinition is { } app
        && HasAppId(app, symbol.AppId)
        && symbol.IsSatisfiedBy(app.Publisher, app.Name, app.AppId, app.Version);

    /// <summary>An app.json without an id gives the empty one, which identifies nothing.</summary>
    private static bool HasAppId(ProjectDefinition? app, Guid appId) => appId != Guid.Empty && app?.AppId == appId;

    private static string FolderOf(Project project) => Path.GetDirectoryName(project.FilePath)!;

    /// <summary>
    /// Compares <paramref name="project"/>, a new one or a loaded one with another app.json, with the other loaded
    /// projects. <paramref name="action"/> is what the message says cannot be done: "load" or "reload".
    /// </summary>
    private void ThrowIfConflicting(ProjectInfo project, string action)
    {
        var others = CurrentSolution.Projects.Where(p => p.Id != project.Id).ToList();
        var app = project.ProjectDefinition!;
        var folder = Path.GetDirectoryName(project.FilePath)!;
        var appJson = Path.Combine(folder, "app.json");

        if (others.FirstOrDefault(p => HasAppId(p.ProjectDefinition, app.AppId)) is { } duplicate)
        {
            var loaded = FolderOf(duplicate);
            throw new ProjectConflictException(
                ProjectConflictKind.DuplicateAppId,
                folder,
                [loaded],
                $"Cannot {action} {folder}: its app ID {app.AppId} is also the app ID of {loaded}, which is loaded already" +
                DuplicateAdvice(folder, loaded));
        }

        if (FindCycle(others, project) is { } cycle)
        {
            var steps = cycle.Select(p => $"{p.Name} ({FolderOf(p)})");
            throw new ProjectConflictException(
                ProjectConflictKind.DependencyCycle,
                folder,
                [.. cycle.Select(FolderOf)],
                $"Cannot {action} {folder}: its dependencies make a cycle with the loaded projects: " +
                $"{string.Join(" -> ", [$"{project.Name} ({folder})", .. steps, project.Name])}. " +
                $"Remove a dependency from {appJson} or from the app.json of another project in the cycle.");
        }
    }

    /// <summary>
    /// The rest of the sentence about a duplicate app ID, and what to do. The two folders can be one app: the loaded one
    /// has moved, or both paths lead to the same folder. The second is only named as a possibility, not looked up.
    /// </summary>
    private static string DuplicateAdvice(string folder, string loaded)
    {
        var loadedAppJson = Path.Combine(loaded, "app.json");
        return File.Exists(loadedAppJson)
            ? $". Two projects with one app ID cannot be loaded together. If they are two folders, change the id in " +
              $"{Path.Combine(folder, "app.json")} or in {loadedAppJson}, or restart the server to use this folder instead. " +
              $"If {folder} is the same folder under another path (a link, junction, mapped drive or UNC path), " +
              $"nothing is wrong with app.json: use {loaded}."
            : $". No app.json can be found there any more, so it was probably renamed or moved: restart the server to load " +
              $"the project from {folder}.";
    }

    /// <summary>
    /// The loaded projects between <paramref name="project"/> and itself, in the order of the dependencies, or
    /// null. By app ID only: a project that is too old to satisfy a dependency is on the cycle as well. A
    /// project that depends on itself is not a cycle here; the compiler reports that about app.json.
    /// </summary>
    private List<Project>? FindCycle(IReadOnlyCollection<Project> others, ProjectInfo project)
    {
        var visited = new HashSet<ProjectId>();
        var path = new List<Project>();

        return Loaded(project.SymbolReferences).Any(LeadsBack) ? path : null;

        bool LeadsBack(Project dependency)
        {
            if (!visited.Add(dependency.Id))
                return false;

            path.Add(dependency);
            var references = DeclaredReferences(dependency);
            if (references.Any(r => HasAppId(project.ProjectDefinition, r.AppId)) || Loaded(references).Any(LeadsBack))
                return true;

            path.RemoveAt(path.Count - 1);
            return false;
        }

        IEnumerable<Project> Loaded(IEnumerable<SymbolReferenceSpecification> references) =>
            from reference in references
            from other in others
            where HasAppId(other.ProjectDefinition, reference.AppId)
            select other;
    }

    // The solution has changed when these return; the task is about the workspace's event.

    public Task AddDocumentAsync(DocumentInfo info)
    {
        lock (_solutionLock)
            return OnDocumentAdded(info);
    }

    public Task RemoveDocumentAsync(DocumentId id)
    {
        lock (_solutionLock)
            return OnDocumentRemoved(id);
    }

    public Task UpdateDocumentTextAsync(DocumentId id, SourceText text)
    {
        lock (_solutionLock)
            return OnDocumentTextChanged(id, text, PreservationMode.PreserveValue);
    }

    /// <summary>
    /// The compilation of <paramref name="project"/>, with its symbol references loaded.
    /// <para>
    /// The compiler loads them on first use, through one loader for the whole workspace that is pointed
    /// at one project's package cache at a time. Two projects that load at the same moment can therefore
    /// look in each other's cache, and a package missed that way stays missing. So the load happens here,
    /// one project at a time; later compilations of the project reuse what it found. The packages of the loaded
    /// projects it depends on load with it, project by project in the order in which they were added to the workspace. A
    /// reload keeps a project's place in that order. A project loads completely, with the projects it references, before
    /// the next one.
    /// <paramref name="project"/> can be from before a reload: the loader takes the package caches from the current
    /// solution and not from the snapshot, so that the old ones are not read again.
    /// </para>
    /// <para>
    /// The first compilation of a project logs the dependencies that could not be loaded, for that project and for
    /// the loaded projects it depends on.
    /// </para>
    /// </summary>
    public async ValueTask<Compilation> GetCompilationAsync(Project project, CancellationToken ct)
    {
        await _symbolGate.WaitAsync(ct);
        try
        {
            var compilation = await project.GetCompilationAsync(ct)
                ?? throw new InvalidOperationException($"Failed to get the compilation of {project.Name}.");

            // The shared loader keeps what the first project finds or misses, so the order decides what the others get
            // (F13). This is the order in which almcp compiles the projects (D30). The loads cannot be cancelled and are
            // not repeated, so what they reported is recorded before the token counts.
            foreach (var loaded in WithLoadedDependencies(project))
            {
                // The compilations that the project references, so this compiles nothing again.
                if (await loaded.GetCompilationAsync(CancellationToken.None) is not { } referenced)
                    continue;

                // Asking for the load errors of a project loads its own packages. That comes first, because the lookup
                // starts with the projects it references (#142).
                RecordLoadFailures(loaded, referenced);

                // On 30.x a project with a project reference gets its module symbols from a second reference manager,
                // which knows the referenced modules and loads packages too. Asking for load errors does not load that
                // one; a lookup across modules does, for the projects it references too. It happens here and not after
                // the loop, so that the project does not find the packages of the next one. The name does not have to
                // exist.
                _ = referenced.GetApplicationObjectTypeSymbolsByNameAcrossModulesAndNamespaces(SymbolKind.Table, "");
            }

            ct.ThrowIfCancellationRequested();
            return compilation;
        }
        finally
        {
            _symbolGate.Release();
        }
    }

    /// <summary>
    /// The dependencies that could not be loaded (<see cref="DependencyLoadFailures"/>), as they were when the
    /// references loaded: first those of the project itself, then those of the loaded projects it depends on, whose
    /// source it compiles against. Each of the latter ends with the name and the folder of the project it belongs to.
    /// Empty before the first <see cref="GetCompilationAsync"/>.
    /// </summary>
    public IReadOnlyList<string> GetLoadFailures(ProjectId projectId)
    {
        return
        [
            .. Recorded(projectId),
            .. from dependency in LoadedDependencies(CurrentSolution.GetProject(projectId)!)
               from failure in Recorded(dependency.Id)
               select $"{failure} (in {dependency.Name}, {FolderOf(dependency)})",
        ];

        IReadOnlyList<string> Recorded(ProjectId id) =>
            _loadFailures.TryGetValue(id, out var recorded) ? recorded.Failures : [];
    }

    /// <summary>The loaded projects that <paramref name="project"/> depends on, indirect ones included, by folder.</summary>
    private static IEnumerable<Project> LoadedDependencies(Project project) =>
        project.Solution.GetProjectDependencyGraph()
            .GetProjectsThatThisProjectTransitivelyDependsOn(project.Id)
            .Select(id => project.Solution.GetProject(id)!)
            .OrderBy(dependency => dependency.FilePath, StringComparer.Ordinal);

    /// <summary>
    /// <paramref name="project"/> and the loaded projects that it depends on, in the order in which they were added to
    /// the workspace, whether or not they were reloaded since.
    /// </summary>
    private IReadOnlyList<Project> WithLoadedDependencies(Project project)
    {
        lock (_solutionLock)
            return [.. LoadedDependencies(project).Append(project).OrderBy(p => _addOrder.IndexOf(p.Id))];
    }

    /// <summary>
    /// Decides and logs once per load what failed. A later compilation has the errors of the load it reuses, and the
    /// files can have changed since; other errors mean that the references were loaded again.
    /// </summary>
    private void RecordLoadFailures(Project project, Compilation compilation)
    {
        var reported = DependencyLoadFailures.Reported(compilation);
        if (_loadFailures.TryGetValue(project.Id, out var recorded) && recorded.Reported.SequenceEqual(reported))
            return;

        var failures = DependencyLoadFailures.Describe(reported);
        _loadFailures[project.Id] = (reported, failures);

        if (failures.Count > 0)
        {
            Console.Error.WriteLine(
                $"Warning: {Path.GetFullPath(project.FilePath!)}: packages of dependencies could not be loaded, so diagnostics and fixes " +
                $"can be missing: {string.Join("; ", failures)}");
        }
    }
}
