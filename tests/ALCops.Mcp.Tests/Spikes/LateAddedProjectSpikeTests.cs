using System.Diagnostics;
using System.Text.Json.Nodes;
using ALCops.Mcp.Services;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;
using Xunit;
using Xunit.Abstractions;
using ProjectLoader = ALCops.Mcp.Services.ProjectLoader;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// Spike f (D24): a project that is added to a running <see cref="FileBasedWorkspace"/> after the project
/// that depends on it. See docs/reference/spikes/f-late-added-project.md.
///
/// <para>Since WP04.3 these are the regression tests of the tool's own steps, in <see cref="AlProjectWorkspace"/>:
/// <c>AddProject</c>, <c>SynchronizeProjectReferences</c> and the lookup of <see cref="ProjectSessionManager"/>.
/// They also pin what Microsoft's workspace does and doesn't do by itself, which is why those steps exist;
/// such a test uses the workspace's public API and says so. A test that fails on a new DevTools version means
/// that one of the steps has to change. The fixtures are those of spike a: <c>DependencyConsumer</c> depends
/// on <c>Dependency</c>.</para>
/// </summary>
[Trait("Spike", "f")]
public sealed class LateAddedProjectSpikeTests : IDisposable
{
    /// <summary>The DevTools the test runs on, which the CI matrix swaps after the build.</summary>
    private static readonly FileVersionInfo DevTools =
        FileVersionInfo.GetVersionInfo(typeof(FileBasedWorkspace).Assembly.Location);

    private readonly ITestOutputHelper _output;
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-spike-f-{Guid.NewGuid():N}");
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(120));
    private readonly AlProjectWorkspace _workspace = new();
    private readonly string _consumer;
    private readonly string _dependency;

    public LateAddedProjectSpikeTests(ITestOutputHelper output)
    {
        _output = output;
        _consumer = CopyFixture("DependencyConsumer");
        _dependency = CopyFixture("Dependency");
        // The compiler reports a package cache folder that doesn't exist (AL1045) instead of the package.
        Directory.CreateDirectory(PackageCache(_consumer));
        _output.WriteLine($"DevTools {DevTools.FileVersion}");
    }

    public void Dispose()
    {
        _workspace.Dispose();
        _cts.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    // --- The dependency first --------------------------------------------------------------------

    /// <summary>The engine never gives a reference at the add; it synchronizes afterwards, with the same result.</summary>
    [Fact]
    public async Task DependencyFirst_AReferenceGivenAtTheAddIsEnough()
    {
        var dependency = await AddAsync(_dependency);
        var info = CreateInfo(_consumer).WithProjectReferences([ReferenceTo(dependency)]).WithSymbolReferences([]);

        _workspace.AddProject(info);

        AssertReferences(info.Id, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(info.Id));
    }

    /// <summary>The order doesn't matter: without the reference, the loaded dependency isn't found either.</summary>
    [Fact]
    public async Task DependencyFirst_TheWorkspaceDoesNotFindTheDependencyItself()
    {
        var dependency = await AddAsync(_dependency);
        var consumer = await AddAsync(_consumer);

        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));

        _workspace.SynchronizeProjectReferences();
        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    // --- The dependency added late ---------------------------------------------------------------

    [Fact]
    public async Task ConsumerAlone_TheDependencyIsAMissingPackage()
    {
        var consumer = await AddAsync(_consumer);

        _workspace.SynchronizeProjectReferences();

        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));
    }

    [Fact]
    public async Task LateAdd_ChangesNothingForTheLoadedProject()
    {
        var consumer = await AddAsync(_consumer);
        var before = await CompileAsync(consumer);

        await AddAsync(_dependency);

        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));
        Assert.Same(before, await CompileAsync(consumer));
    }

    [Fact]
    public async Task LateAdd_SynchronizingTheReferencesConnectsTheLoadedProject()
    {
        var consumer = await AddAsync(_consumer);
        var consumerBefore = await CompileAsync(consumer);
        var documentsBefore = Project(consumer).DocumentIds.ToList();
        var dependency = await AddAsync(_dependency);
        var dependencyBefore = await CompileAsync(dependency);

        _workspace.SynchronizeProjectReferences();

        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
        // Only the project that depends on it is compiled again, and it keeps its identity.
        Assert.NotSame(consumerBefore, await CompileAsync(consumer));
        Assert.Same(dependencyBefore, await CompileAsync(dependency));
        Assert.Equal(documentsBefore, Project(consumer).DocumentIds);
        // The order comes from the references, not from the order of the adds.
        Assert.Equal([consumer, dependency], _workspace.CurrentSolution.ProjectIds);
        Assert.Equal([dependency, consumer],
            _workspace.CurrentSolution.GetProjectDependencyGraph().GetTopologicallySortedProjects(_cts.Token));
    }

    [Fact]
    public async Task LateAdd_SynchronizingAgainIsANoOp()
    {
        var consumer = await AddAsync(_consumer);
        await AddAsync(_dependency);
        _workspace.SynchronizeProjectReferences();
        var solution = _workspace.CurrentSolution;
        var compilation = await CompileAsync(consumer);

        _workspace.SynchronizeProjectReferences();

        Assert.Same(solution, _workspace.CurrentSolution);
        Assert.Same(compilation, await CompileAsync(consumer));
    }

    [Fact]
    public async Task LateAdd_AnEditOfTheDependencyReachesTheConsumer()
    {
        var consumer = await AddAsync(_consumer);
        var dependency = await AddAsync(_dependency);
        _workspace.SynchronizeProjectReferences();
        Assert.Empty(await DiagnosticsAsync(consumer));

        var document = Project(dependency).Documents.Single(d => d.Name == "DependencyMgt.al");
        var text = (await document.GetTextAsync(_cts.Token)).ToString();
        await _workspace.UpdateDocumentTextAsync(
            document.Id, SourceText.From(text.Replace("GetDescription", "GetText", StringComparison.Ordinal)));

        Assert.Equal([MissingProcedure], await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The usual case in practice: the package of the dependency is in the cache, and its source is newer.
    /// Without the project reference the consumer silently keeps compiling against the package.
    /// </summary>
    [AlCompilerFact]
    public async Task LateAdd_WithAPackageInTheCache_TheSourceReplacesThePackageOnlyAfterSynchronizing()
    {
        var package = Path.Combine(PackageCache(_consumer), "ALCops_Dependency_1.0.0.0.app");
        Assert.Empty(await AlCompiler.CompileAsync(_dependency, package, ct: _cts.Token));
        var consumer = await AddAsync(_consumer);
        Assert.Empty(await DiagnosticsAsync(consumer));

        var source = Path.Combine(_dependency, "DependencyMgt.al");
        File.WriteAllText(source, File.ReadAllText(source).Replace("GetDescription", "GetText", StringComparison.Ordinal));
        var dependency = await AddAsync(_dependency);
        Assert.Empty(await DiagnosticsAsync(consumer));

        // The project wins over the package while the symbol reference is still there, so the state between
        // the two steps of the synchronization is a valid one.
        Apply(_workspace.CurrentSolution.AddProjectReference(consumer, ReferenceTo(dependency)));
        AssertReferences(consumer, projects: [dependency], symbols: ["Dependency"]);
        Assert.Equal([MissingProcedure], await DiagnosticsAsync(consumer));

        _workspace.SynchronizeProjectReferences();
        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Equal([MissingProcedure], await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// Why the engine checks the version: the workspace accepts a project that is too old as a reference, and
    /// its objects are found. The version is only reported as long as the symbol reference is there.
    /// </summary>
    [Fact]
    public async Task LateAdd_TheWorkspaceAcceptsAProjectThatIsTooOld()
    {
        EditAppJson(_consumer, app => app["dependencies"]![0]!["version"] = "2.0.0.0");
        var consumer = await AddAsync(_consumer);
        var dependency = await AddAsync(_dependency);

        _workspace.SynchronizeProjectReferences();
        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));

        Apply(_workspace.CurrentSolution.AddProjectReference(consumer, ReferenceTo(dependency)));
        Assert.Equal([new("", 0, 0, "error", "AL1022")], await DiagnosticsAsync(consumer));

        Apply(_workspace.CurrentSolution
            .RemoveSymbolReference(consumer, Project(consumer).SymbolReferences.Single()));
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    // --- A cycle ---------------------------------------------------------------------------------

    [Fact]
    public async Task Cycle_IsRefusedBeforeTheAdd()
    {
        MakeTheDependencyDependOnTheConsumer();
        await AddAsync(_consumer);
        var solution = _workspace.CurrentSolution;

        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => AddAsync(_dependency));

        Assert.Equal(ProjectConflictKind.DependencyCycle, refused.Kind);
        Assert.Same(solution, _workspace.CurrentSolution);
    }

    /// <summary>
    /// Why the check comes before the add: without it, the synchronization refuses the cycle and applies
    /// nothing, but the late project is already in the workspace.
    /// </summary>
    [Fact]
    public async Task Cycle_AddingTheReferencesFailsAfterTheProjectIsAdded()
    {
        MakeTheDependencyDependOnTheConsumer();
        var consumer = await AddAsync(_consumer);
        var dependency = AddUnchecked(_dependency);
        var solution = _workspace.CurrentSolution;

        var exception = Assert.Throws<InvalidOperationException>(_workspace.SynchronizeProjectReferences);

        AssertMessage("already transitively references the target project", exception.Message);
        Assert.Same(solution, _workspace.CurrentSolution);
        Assert.Equal([consumer, dependency], _workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>
    /// Why the synchronization uses <see cref="Solution.AddProjectReference"/>:
    /// <see cref="Solution.WithProjectReferences"/> doesn't look for a cycle. Applying the result does, but
    /// one reference at a time, so the workspace is left with half of the change.
    /// </summary>
    [Fact]
    public async Task Cycle_WithProjectReferencesIsRefusedHalfwayWhenItIsApplied()
    {
        var consumer = await AddAsync(_consumer);
        var dependency = await AddAsync(_dependency);
        var cyclic = _workspace.CurrentSolution
            .WithProjectReferences(consumer, [ReferenceTo(dependency)])
            .WithProjectReferences(dependency, [ReferenceTo(consumer)]);

        var exception = Assert.Throws<ArgumentException>(() => _workspace.TryApplyChanges(cyclic));

        AssertMessage("will cause a circular reference", exception.Message);
        Assert.Single(_workspace.CurrentSolution.Projects.SelectMany(project => project.ProjectReferences));
    }

    // --- The same folder again -------------------------------------------------------------------

    public static TheoryData<string> SpellingsOfTheSameFolder()
    {
        var spellings = new TheoryData<string> { "same", "trailing separator", "parent segment" };
        if (OperatingSystem.IsWindows())
            spellings.Add("other casing");
        return spellings;
    }

    /// <summary>Why there is a lookup: to the workspace, the same folder is a second project.</summary>
    [Theory]
    [MemberData(nameof(SpellingsOfTheSameFolder))]
    public async Task SecondAdd_MakesASecondProject(string spelling)
    {
        var consumer = await AddAsync(_consumer);
        var first = await AddAsync(_dependency);
        _workspace.SynchronizeProjectReferences();
        var consumerBefore = await CompileAsync(consumer);
        var firstBefore = await CompileAsync(first);

        var second = AddUnchecked(Spell(_dependency, spelling));

        Assert.NotEqual(first, second);
        Assert.Equal([consumer, first, second], _workspace.CurrentSolution.ProjectIds);
        Assert.NotSame(firstBefore, await CompileAsync(second));
        // The projects that were there keep their compilation.
        Assert.Same(firstBefore, await CompileAsync(first));
        Assert.Same(consumerBefore, await CompileAsync(consumer));
    }

    /// <summary>
    /// Why the engine refuses a second project with one app id: what it costs once both are referenced. On
    /// DevTools 18.x every object of the dependency is ambiguous; on 30.x the compiler fails (AL0999) and
    /// reports nothing else.
    /// </summary>
    [Fact]
    public async Task SecondAdd_ReferencingBothBreaksTheConsumer()
    {
        var consumer = await AddAsync(_consumer);
        var first = await AddAsync(_dependency);
        var second = AddUnchecked(_dependency);

        Apply(_workspace.CurrentSolution
            .AddProjectReference(consumer, ReferenceTo(first))
            .AddProjectReference(consumer, ReferenceTo(second)));

        ReportedDiagnostic[] ambiguous =
        [
            new("ConsumerMgt.al", 5, 26, "error", "AL0275"),
            new("ConsumerMgt.al", 6, 24, "error", "AL0275"),
            new("ConsumerTableExt.al", 1, 51, "error", "AL0275"),
        ];
        ReportedDiagnostic[] internalError = [new("", 0, 0, "error", "AL0999")];
        var fails = DevTools.FileMajorPart >= 30;
        Assert.Equal(fails ? internalError : ambiguous, await DiagnosticsAsync(consumer));

        // AL0999 is any internal error, and any dictionary can have a duplicate key, so the message has to
        // name the app id that both projects have.
        if (fails)
        {
            var appId = JsonNode.Parse(File.ReadAllText(Path.Combine(_dependency, "app.json")))!["id"]!.GetValue<string>();
            var diagnostics = (await CompileAsync(consumer)).GetDiagnostics(_cts.Token);
            AssertMessage(
                $"An item with the same key has already been added. Key: {appId}",
                diagnostics.Single(diagnostic => diagnostic.Id == "AL0999").GetMessage());
        }
    }

    /// <summary>The workspace only refuses a <see cref="ProjectId"/> it has, and every add creates a new one.</summary>
    [Fact]
    public void SecondAdd_OnlyTheSameProjectIdIsRefused()
    {
        var info = CreateInfo(_dependency);
        Apply(_workspace.CurrentSolution.AddProject(info));

        Assert.Throws<InvalidOperationException>(() => _workspace.CurrentSolution.AddProject(info));
        Assert.Single(_workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>The app id check of the engine stops a second project that the lookup did not recognize.</summary>
    [Theory]
    [MemberData(nameof(SpellingsOfTheSameFolder))]
    public async Task SecondAdd_IsRefusedForItsAppId(string spelling)
    {
        await AddAsync(_dependency);
        var solution = _workspace.CurrentSolution;

        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => AddAsync(Spell(_dependency, spelling)));

        Assert.Equal(ProjectConflictKind.DuplicateAppId, refused.Kind);
        Assert.Same(solution, _workspace.CurrentSolution);
    }

    /// <summary>
    /// Why the lookup is the tool's own: <see cref="Solution.FindProject"/> compares the text of the paths,
    /// and it ignores case on every platform, also where another casing is another folder.
    /// </summary>
    [Fact]
    public async Task FindProject_FindsTheFolderOnlyByItsNormalizedPath()
    {
        var dependency = await AddAsync(_dependency);

        Assert.Equal(dependency, _workspace.CurrentSolution.FindProject(_dependency)?.Id);
        Assert.Equal(dependency, _workspace.CurrentSolution.FindProject(_dependency.ToUpperInvariant())?.Id);
        Assert.Null(_workspace.CurrentSolution.FindProject(Spell(_dependency, "trailing separator")));
        Assert.Null(_workspace.CurrentSolution.FindProject(Spell(_dependency, "parent segment")));
    }

    [Theory]
    [MemberData(nameof(SpellingsOfTheSameFolder))]
    public async Task SecondAdd_BehindALookupOfTheNormalizedPathIsANoOp(string spelling)
    {
        using var sessions = new ProjectSessionManager(new ProjectLoader());
        var consumer = await sessions.GetOrLoadProjectAsync(_consumer, _cts.Token);
        var first = await sessions.GetOrLoadProjectAsync(_dependency, _cts.Token);
        var consumerBefore = await consumer.GetCompilationAsync(_cts.Token);
        var firstBefore = await first.GetCompilationAsync(_cts.Token);
        var solution = first.Workspace.CurrentSolution;

        var second = await sessions.GetOrLoadProjectAsync(Spell(_dependency, spelling), _cts.Token);

        Assert.Same(first, second);
        Assert.Same(solution, first.Workspace.CurrentSolution);
        Assert.Same(firstBefore, await first.GetCompilationAsync(_cts.Token));
        Assert.Same(consumerBefore, await consumer.GetCompilationAsync(_cts.Token));
    }

    // --- Plumbing --------------------------------------------------------------------------------

    /// <summary>What the consumer reports while its dependency isn't there: the package, and every object of it.</summary>
    private static readonly ReportedDiagnostic[] MissingDependency =
    [
        new("", 0, 0, "error", "AL1022"),
        new("ConsumerMgt.al", 5, 26, "error", "AL0185"),
        new("ConsumerMgt.al", 6, 24, "error", "AL0185"),
        new("ConsumerTableExt.al", 1, 51, "error", "AL0247"),
    ];

    /// <summary>The call of <c>GetDescription</c>, once the dependency no longer has it.</summary>
    private static readonly ReportedDiagnostic MissingProcedure = new("ConsumerMgt.al", 8, 54, "error", "AL0132");

    /// <summary>Looks for the phrase only, and names the DevTools version and the whole text when it isn't there.</summary>
    private void AssertMessage(string phrase, string message)
    {
        _output.WriteLine(message);
        Assert.True(
            message.Contains(phrase, StringComparison.Ordinal),
            $"DevTools {DevTools.FileVersion} doesn't say \"{phrase}\" but \"{message}\".");
    }

    private void AssertReferences(ProjectId id, ProjectId[] projects, string[] symbols)
    {
        var project = Project(id);
        Assert.Equal(projects, project.ProjectReferences.Select(reference => reference.ProjectId));
        Assert.Equal(symbols, project.SymbolReferences.Select(reference => reference.Name));
    }

    /// <summary>
    /// The workspace's own compilation, which reports an internal error as a diagnostic. In
    /// <see cref="AlProjectWorkspace.GetCompilationAsync"/> the same error is an exception.
    /// </summary>
    private async Task<Compilation> CompileAsync(ProjectId id) =>
        await Project(id).GetCompilationAsync(_cts.Token)
            ?? throw new InvalidOperationException("The workspace returned no compilation.");

    private async Task<IReadOnlyList<ReportedDiagnostic>> DiagnosticsAsync(ProjectId id)
    {
        var project = Project(id);
        var folder = Path.GetDirectoryName(project.FilePath)!;
        return ReportedDiagnostic.From(folder, (await CompileAsync(id)).GetDiagnostics(_cts.Token));
    }

    private static string Spell(string folder, string spelling) => spelling switch
    {
        "same" => folder,
        "trailing separator" => folder + Path.DirectorySeparatorChar,
        "parent segment" => Path.Combine(folder, "..", Path.GetFileName(folder)),
        "other casing" => folder.ToUpperInvariant(),
        _ => throw new ArgumentOutOfRangeException(nameof(spelling), spelling, null),
    };

    private void MakeTheDependencyDependOnTheConsumer()
    {
        var consumer = JsonNode.Parse(File.ReadAllText(Path.Combine(_consumer, "app.json")))!;
        EditAppJson(_dependency, app => app["dependencies"] = new JsonArray(new JsonObject
        {
            ["id"] = consumer["id"]!.GetValue<string>(),
            ["name"] = consumer["name"]!.GetValue<string>(),
            ["publisher"] = consumer["publisher"]!.GetValue<string>(),
            ["version"] = consumer["version"]!.GetValue<string>(),
        }));
    }

    private static void EditAppJson(string project, Action<JsonNode> edit)
    {
        var path = Path.Combine(project, "app.json");
        var app = JsonNode.Parse(File.ReadAllText(path))!;
        edit(app);
        File.WriteAllText(path, app.ToJsonString());
    }

    private static string PackageCache(string project) => Path.Combine(project, ".alpackages");

    private string CopyFixture(string name)
    {
        var destination = Path.Combine(_root, name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), destination);
        return destination;
    }

    private Project Project(ProjectId id) =>
        _workspace.CurrentSolution.GetProject(id) ?? throw new InvalidOperationException($"{id} is not in the workspace.");

    private ProjectReference ReferenceTo(ProjectId id) => new(id, Project(id).FilePath!);

    /// <summary>The engine's add, without the synchronization that follows it in <see cref="ProjectSessionManager"/>.</summary>
    private async Task<ProjectId> AddAsync(string folder) =>
        (await new ProjectLoader().LoadProjectAsync(_workspace, folder, _cts.Token)).ProjectId;

    /// <summary>Adds the project with the workspace's own API, so without the checks of <see cref="AlProjectWorkspace.AddProject"/>.</summary>
    private ProjectId AddUnchecked(string folder)
    {
        var info = CreateInfo(folder);
        Apply(_workspace.CurrentSolution.AddProject(info));
        return info.Id;
    }

    private ProjectInfo CreateInfo(string folder)
    {
        var info = _workspace.CreateProject(
            folder, File.ReadAllText(Path.Combine(folder, "app.json")), [PackageCache(folder)], [], []);
        return info.WithDocuments(ProjectLoader.EnumerateAlFiles(folder)
            .Select(file => ProjectLoader.CreateDocumentInfo(info.Id, file, File.ReadAllText(file))));
    }

    private void Apply(Solution solution) => Assert.True(_workspace.TryApplyChanges(solution));
}
