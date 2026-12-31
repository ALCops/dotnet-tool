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
    /// Adds a project reference for every symbol reference that a loaded project satisfies, by app ID and
    /// version, so that the project compiles against the source and no longer against a package. The
    /// compiler's workspace never does this itself, so it has to run after every add. Does nothing when
    /// there is nothing to connect. One call at a time, as for <see cref="AddProject"/>; a refresh may run
    /// meanwhile.
    /// <para>
    /// The symbol reference stays. The project wins over it, and the compiler also needs it: a package that
    /// uses a type of the dependency finds that type only among the consumer's symbol references.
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
                && project.SymbolReferences.Any(symbol => IsSatisfiedBy(symbol, target))
                && project.ProjectReferences.All(reference => reference.ProjectId != target.Id)
            select (Project: project, Target: target, Reference: new ProjectReference(target.Id, target.FilePath!))).ToList();

        // Looks for a cycle in the references together, before the first one is applied.
        _ = added.Aggregate(solution, (fork, a) => fork.AddProjectReference(a.Project.Id, a.Reference));

        // Not TryApplyChanges, for the same reason as in AddProject.
        foreach (var (project, target, reference) in added)
        {
            OnProjectReferenceAdded(project.Id, reference);
            Console.Error.WriteLine($"{FolderOf(project)} now compiles against the source of {target.Name} in {FolderOf(target)}.");
        }

        // A project that was compiled before keeps what it found for its symbol references, so also the error
        // for the package that the loaded project now replaces. Setting the same package cache makes it look
        // again. The projects that depend on it have kept what it propagates.
        var graph = CurrentSolution.GetProjectDependencyGraph();
        var stale = added
            .SelectMany(a => graph.GetProjectsThatTransitivelyDependOnThisProject(a.Project.Id).Prepend(a.Project.Id))
            .Distinct()
            .ToList();
        foreach (var id in stale)
            OnPackageCachePathsChanged(id, CurrentSolution.GetProject(id)!.PackageCachePaths);
    }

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
    private static List<Project>? FindCycle(Solution solution, ProjectInfo added)
    {
        var visited = new HashSet<ProjectId>();
        var path = new List<Project>();

        return Loaded(added.SymbolReferences).Any(LeadsBack) ? path : null;

        bool LeadsBack(Project project)
        {
            if (!visited.Add(project.Id))
                return false;

            path.Add(project);
            if (project.SymbolReferences.Any(r => HasAppId(added.ProjectDefinition, r.AppId))
                || Loaded(project.SymbolReferences).Any(LeadsBack))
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
            return compilation;
        }
        finally
        {
            _symbolGate.Release();
        }
    }
}
