using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.CommandLine;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces.Host;

namespace ALCops.Mcp.Services;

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
    /// The symbol references that <see cref="SynchronizeProjectReferences"/> has taken away, for when one is
    /// needed after all. Only used under the caller's gate, as is <see cref="_packageManifests"/>.
    /// </summary>
    private readonly Dictionary<ProjectId, ImmutableList<SymbolReferenceSpecification>> _replacedReferences = [];

    private readonly PackageManifests _packageManifests = new();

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
    /// text of its app.json, declares it, without documents and without adding it. Every dependency is a symbol reference that is looked up
    /// in <paramref name="packageCachePaths"/>. What the compiler has to say about app.json goes into
    /// <paramref name="diagnostics"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The compiler cannot read app.json.</exception>
    public ProjectInfo CreateProject(
        string projectPath,
        string appJson,
        IReadOnlyList<string> packageCachePaths,
        IReadOnlyList<string> assemblyProbingPaths,
        List<Diagnostic> diagnostics)
    {
        var manifest = ReadManifest(projectPath, appJson, diagnostics);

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
    /// What <see cref="FileBasedWorkspace.LoadProjectManifest"/> does, on a text instead of the file. That
    /// helper reads app.json itself, and never returns when a save has truncated it since the caller
    /// checked it.
    /// </summary>
    private static ProjectManifest ReadManifest(string projectPath, string appJson, List<Diagnostic> diagnostics)
    {
        var appJsonPath = Path.Combine(projectPath, "app.json");
        var props = ProjectManifestProps.LoadFromFile(projectPath, diagnostics);
        var manifest = ProjectManifest.ReadFromString(appJsonPath, appJson, props, diagnostics)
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
        ThrowIfConflicting(projectInfo);
        OnProjectAdded(projectInfo);
    }

    /// <summary>
    /// Adds a project reference for every dependency that a loaded project satisfies, by app ID and version, so
    /// that the project compiles against the source and no longer against a package. The compiler's workspace
    /// never does this itself, so it has to run after every add. Does nothing when there is nothing to change.
    /// One call at a time, as for <see cref="AddProject"/>; a refresh may run meanwhile.
    /// <para>
    /// The symbol reference on that dependency goes, except where <see cref="FindNeededSymbolReferences"/> says
    /// that a package needs it. The project wins over it, but the compiler makes symbols of the source for it,
    /// which fails (AL1024) while the dependency has an extension of an object that cannot be found.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">The references would make a cycle. Nothing is changed.</exception>
    public void SynchronizeProjectReferences()
    {
        var solution = CurrentSolution;
        var added = (
            from project in solution.Projects
            from target in solution.Projects
            where target.Id != project.Id
                && DependenciesOf(project).Any(symbol => IsSatisfiedBy(symbol, target))
                && project.ProjectReferences.All(reference => reference.ProjectId != target.Id)
            select (Project: project, Target: target, Reference: new ProjectReference(target.Id, target.FilePath!))).ToList();

        // Looks for a cycle in the references together, before the first one is applied.
        var connected = added.Aggregate(solution, (fork, a) => fork.AddProjectReference(a.Project.Id, a.Reference));

        // Not TryApplyChanges, for the same reason as in AddProject. The project references come first: a
        // compilation in between has both references, and never none.
        foreach (var (project, target, reference) in added)
        {
            OnProjectReferenceAdded(project.Id, reference);
            Console.Error.WriteLine($"{FolderOf(project)} now compiles against the source of {target.Name} in {FolderOf(target)}.");
        }

        var changed = added.Select(a => a.Project.Id).Concat(SynchronizeSymbolReferences(connected)).ToHashSet();

        // A project that was compiled before keeps what it found for its symbol references, so also the error
        // for the package that the loaded project now replaces. The projects that depend on it have kept what
        // it propagates.
        var graph = CurrentSolution.GetProjectDependencyGraph();
        foreach (var id in changed.SelectMany(id => graph.GetProjectsThatTransitivelyDependOnThisProject(id).Prepend(id)).Distinct())
            LookUpSymbolsAgain(id);
    }

    /// <summary>
    /// Makes the projects that depend on <paramref name="edited"/> look up their symbols again. A symbol
    /// reference on a loaded project gives the symbols of the source at the first compilation, or the failure
    /// to make them, and the project keeps that whatever happens to the source. A project without such a
    /// reference needs nothing: it sees the source through its project references.
    /// <para>
    /// The caller has the refresh gate of the edited project, so that the next call for it, or for a project
    /// that depends on it, waits for this too. Below that gate only the workspace's own lock is taken, as for
    /// a change of a document. The load gate is not needed, and must not be taken here: a refresh gate and the
    /// load gate are never held together.
    /// </para>
    /// </summary>
    public void OnSourceChanged(ProjectId edited)
    {
        var solution = CurrentSolution;
        foreach (var id in solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(edited))
        {
            var project = solution.GetProject(id)!;
            if (project.SymbolReferences.Any(symbol => ReferencedProjects(solution, project).Any(p => IsSatisfiedBy(symbol, p))))
                LookUpSymbolsAgain(id);
        }
    }

    /// <summary>Setting the same package cache makes the project's next compilation load its symbol references again.</summary>
    private void LookUpSymbolsAgain(ProjectId id) =>
        OnPackageCachePathsChanged(id, CurrentSolution.GetProject(id)!.PackageCachePaths);

    /// <summary>
    /// Takes away, or gives back, the symbol references next to the project references of
    /// <paramref name="solution"/>. Returns the projects that changed.
    /// </summary>
    private List<ProjectId> SynchronizeSymbolReferences(Solution solution)
    {
        var changed = new List<ProjectId>();
        var needed = FindNeededSymbolReferences(solution);
        foreach (var project in solution.Projects)
        {
            foreach (var symbol in DependenciesOf(project).ToList())
            {
                if (ReferencedProjects(solution, project).FirstOrDefault(p => IsSatisfiedBy(symbol, p)) is not { } target)
                    continue;

                var isNeeded = needed.Contains((project.Id, target.Id));
                if (isNeeded == project.SymbolReferences.Contains(symbol))
                    continue;

                var replaced = _replacedReferences.GetValueOrDefault(project.Id, []);
                if (isNeeded)
                {
                    OnSymbolReferenceAdded(project.Id, symbol);
                    _replacedReferences[project.Id] = replaced.Remove(symbol);
                }
                else
                {
                    OnSymbolReferenceRemoved(project.Id, symbol);
                    _replacedReferences[project.Id] = replaced.Add(symbol);
                }

                changed.Add(project.Id);
            }
        }

        return changed;
    }

    /// <summary>
    /// The project references that need a symbol reference next to them. The compiler looks for the types that
    /// a package uses only among the symbol references of the project that uses the package.
    /// </summary>
    private HashSet<(ProjectId Project, ProjectId Dependency)> FindNeededSymbolReferences(Solution solution)
    {
        var graph = solution.GetProjectDependencyGraph();
        var needed = new HashSet<(ProjectId, ProjectId)>();
        foreach (var project in solution.Projects.Where(p => p.ProjectReferences.Any()))
        {
            // The package's dependency can be further away than the project's own: then every project in
            // between has to pass it on.
            var below = graph.GetProjectsThatThisProjectTransitivelyDependsOn(project.Id).Select(id => solution.GetProject(id)!).ToList();
            needed.UnionWith(
                from used in FindProjectsThatPackagesUse(project, below)
                from between in below.Prepend(project)
                from target in between.ProjectReferences
                where target.ProjectId == used
                    || graph.GetProjectsThatThisProjectTransitivelyDependsOn(target.ProjectId).Contains(used)
                select (between.Id, target.ProjectId));
        }

        return needed;
    }

    /// <summary>
    /// Which of <paramref name="loaded"/>, the projects that <paramref name="project"/> depends on, the packages
    /// that it compiles against depend on, themselves or through another package. A package that is not in the
    /// package cache has no dependencies.
    /// </summary>
    private HashSet<ProjectId> FindProjectsThatPackagesUse(Project project, List<Project> loaded)
    {
        var packages = new Queue<SymbolReferenceSpecification>(
            DependenciesOf(project).Where(symbol => !loaded.Any(p => IsSatisfiedBy(symbol, p))));
        if (packages.Count == 0)
            return [];

        var manifests = _packageManifests.ReadAll(project.PackageCachePaths);
        var seen = new HashSet<SymbolReferenceSpecification>();
        var used = new HashSet<ProjectId>();
        while (packages.TryDequeue(out var package))
        {
            if (!seen.Add(package))
                continue;

            // The compiler takes the highest version. That one is among these.
            var dependencies = manifests
                .Where(m => package.IsSatisfiedBy(m.AppPublisher, m.AppName, m.AppId, m.AppVersion))
                .SelectMany(m => m.GetAllReferences());
            foreach (var dependency in dependencies)
            {
                if (loaded.FirstOrDefault(p => HasAppId(p.ProjectDefinition, dependency.AppId)) is { } usedProject)
                    used.Add(usedProject.Id);
                else
                    packages.Enqueue(dependency);
            }
        }

        return used;
    }

    /// <summary>What app.json asks for, also where <see cref="SynchronizeProjectReferences"/> has taken the symbol reference away.</summary>
    private IEnumerable<SymbolReferenceSpecification> DependenciesOf(Project project) =>
        project.SymbolReferences.Concat(_replacedReferences.GetValueOrDefault(project.Id, []));

    private static IEnumerable<Project> ReferencedProjects(Solution solution, Project project) =>
        project.ProjectReferences.Select(reference => solution.GetProject(reference.ProjectId)!);

    private static bool IsSatisfiedBy(SymbolReferenceSpecification symbol, Project project) =>
        project.ProjectDefinition is { } app
        && HasAppId(app, symbol.AppId)
        && symbol.IsSatisfiedBy(app.Publisher, app.Name, app.AppId, app.Version);

    /// <summary>An app.json without an id gives the empty one, which identifies nothing.</summary>
    private static bool HasAppId(ProjectDefinition? app, Guid appId) => appId != Guid.Empty && app?.AppId == appId;

    private static string FolderOf(Project project) => Path.GetDirectoryName(project.FilePath)!;

    private void ThrowIfConflicting(ProjectInfo added)
    {
        var solution = CurrentSolution;
        var app = added.ProjectDefinition!;
        var folder = Path.GetDirectoryName(added.FilePath)!;

        if (solution.Projects.FirstOrDefault(p => HasAppId(p.ProjectDefinition, app.AppId)) is { } duplicate)
        {
            throw new ProjectConflictException(
                ProjectConflictKind.DuplicateAppId,
                folder,
                [FolderOf(duplicate)],
                $"Cannot load {folder}: its app ID {app.AppId} is also the app ID of {FolderOf(duplicate)}, which is " +
                "loaded already. Two projects with one app ID cannot be loaded together. Change the id in " +
                $"{Path.Combine(folder, "app.json")}, or restart the server to use this folder instead. Also restart the " +
                "server after changing the app.json of a loaded project, which is not read again.");
        }

        if (FindCycle(solution, added) is { } cycle)
        {
            var steps = cycle.Select(p => $"{p.Name} ({FolderOf(p)})");
            throw new ProjectConflictException(
                ProjectConflictKind.DependencyCycle,
                folder,
                [.. cycle.Select(FolderOf)],
                $"Cannot load {folder}: its dependencies make a cycle with the loaded projects: " +
                $"{string.Join(" -> ", [$"{added.Name} ({folder})", .. steps, added.Name])}. " +
                $"Remove the dependency from {Path.Combine(folder, "app.json")}, or restart the server after changing " +
                "the app.json of a loaded project, which is not read again.");
        }
    }

    /// <summary>
    /// The loaded projects between <paramref name="added"/> and itself, in the order of the dependencies, or
    /// null. By app ID only: a project that is too old to satisfy a dependency is on the cycle as well. A
    /// project that depends on itself is not a cycle here; the compiler reports that about app.json.
    /// </summary>
    private List<Project>? FindCycle(Solution solution, ProjectInfo added)
    {
        var visited = new HashSet<ProjectId>();
        var path = new List<Project>();

        return Loaded(added.SymbolReferences).Any(LeadsBack) ? path : null;

        bool LeadsBack(Project project)
        {
            if (!visited.Add(project.Id))
                return false;

            path.Add(project);
            if (DependenciesOf(project).Any(r => HasAppId(added.ProjectDefinition, r.AppId))
                || Loaded(DependenciesOf(project)).Any(LeadsBack))
            {
                return true;
            }

            path.RemoveAt(path.Count - 1);
            return false;
        }

        IEnumerable<Project> Loaded(IEnumerable<SymbolReferenceSpecification> references) =>
            from reference in references
            from project in solution.Projects
            where HasAppId(project.ProjectDefinition, reference.AppId)
            select project;
    }

    public Task AddDocumentAsync(DocumentInfo info) => OnDocumentAdded(info);

    public Task RemoveDocumentAsync(DocumentId id) => OnDocumentRemoved(id);

    public Task UpdateDocumentTextAsync(DocumentId id, SourceText text) =>
        OnDocumentTextChanged(id, text, PreservationMode.PreserveValue);

    /// <summary>
    /// The compilation of <paramref name="project"/>, with its symbol references loaded.
    /// <para>
    /// The compiler loads them on first use, through one loader for the whole workspace that is pointed
    /// at one project's package cache at a time. Two projects that load at the same moment can therefore
    /// look in each other's cache, and a package missed that way stays missing. So the load happens here,
    /// one project at a time; later compilations of the project reuse what it found. The lookup loads the
    /// references of the loaded projects it depends on as well.
    /// </para>
    /// <para>The first compilation of a project logs the dependencies that could not be loaded.</para>
    /// </summary>
    public async ValueTask<Compilation> GetCompilationAsync(Project project, CancellationToken ct)
    {
        await _symbolGate.WaitAsync(ct);
        try
        {
            var compilation = await project.GetCompilationAsync(ct)
                ?? throw new InvalidOperationException($"Failed to get the compilation of {project.Name}.");

            // Any lookup across modules loads the references; the name does not have to exist.
            _ = compilation.GetApplicationObjectTypeSymbolsByNameAcrossModulesAndNamespaces(SymbolKind.Table, "");

            // That load cannot be cancelled and is not repeated, so what it reported is recorded before the token counts.
            RecordLoadFailures(project, compilation);
            ct.ThrowIfCancellationRequested();
            return compilation;
        }
        finally
        {
            _symbolGate.Release();
        }
    }

    /// <summary>
    /// The dependencies of the project that could not be loaded (<see cref="DependencyLoadFailures"/>), as they were
    /// when its references loaded. Empty before the first <see cref="GetCompilationAsync"/>.
    /// </summary>
    public IReadOnlyList<string> GetLoadFailures(ProjectId projectId) =>
        _loadFailures.TryGetValue(projectId, out var recorded) ? recorded.Failures : [];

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
