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

    /// <summary>The projects whose load failures are in the log. Only used inside <see cref="_symbolGate"/>.</summary>
    private readonly HashSet<ProjectId> _loadFailuresLogged = [];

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
    /// refresh has overtaken.
    /// </summary>
    public void AddProject(ProjectInfo projectInfo) => OnProjectAdded(projectInfo);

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
    /// one project at a time; later compilations of the project reuse what it found.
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
            LogLoadFailuresOnce(project, compilation, ct);
            return compilation;
        }
        finally
        {
            _symbolGate.Release();
        }
    }

    private void LogLoadFailuresOnce(Project project, Compilation compilation, CancellationToken ct)
    {
        if (_loadFailuresLogged.Contains(project.Id))
            return;

        var failures = DependencyLoadFailures.Of(compilation, ct);
        _loadFailuresLogged.Add(project.Id);

        if (failures.Count > 0)
        {
            Console.Error.WriteLine(
                $"Warning: {Path.GetFullPath(project.FilePath!)}: packages of dependencies could not be loaded, so diagnostics and fixes " +
                $"can be missing: {string.Join("; ", failures)}");
        }
    }
}
