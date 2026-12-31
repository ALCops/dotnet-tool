using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces.Host;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// Spike f (D24): a project that is added to a running <see cref="FileBasedWorkspace"/> after the project
/// that depends on it. See docs/reference/spikes/f-late-added-project.md.
///
/// <para>The tests pin what Microsoft's workspace does and doesn't do by itself. WP04 and WP06 build on
/// it, so a test that fails on a new DevTools version means that one of their steps has to change.
/// The fixtures are those of spike a: <c>DependencyConsumer</c> depends on <c>Dependency</c>.</para>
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
    private readonly SpikeWorkspace _workspace = new();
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

    [Fact]
    public async Task DependencyFirst_AReferenceGivenAtTheAddIsEnough()
    {
        var dependency = _workspace.Add(_dependency);
        var consumer = _workspace.Add(_consumer, dependency);

        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>The order doesn't matter: without the reference, the loaded dependency isn't found either.</summary>
    [Fact]
    public async Task DependencyFirst_TheWorkspaceDoesNotFindTheDependencyItself()
    {
        _workspace.Add(_dependency);
        var consumer = _workspace.Add(_consumer);

        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));
    }

    // --- The dependency added late ---------------------------------------------------------------

    [Fact]
    public async Task ConsumerAlone_TheDependencyIsAMissingPackage()
    {
        var consumer = _workspace.Add(_consumer);

        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));
    }

    [Fact]
    public async Task LateAdd_ChangesNothingForTheLoadedProject()
    {
        var consumer = _workspace.Add(_consumer);
        var before = await CompileAsync(consumer);

        _workspace.Add(_dependency);

        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));
        Assert.Same(before, await CompileAsync(consumer));
    }

    [Fact]
    public async Task LateAdd_SynchronizingTheReferencesConnectsTheLoadedProject()
    {
        var consumer = _workspace.Add(_consumer);
        var consumerBefore = await CompileAsync(consumer);
        var documentsBefore = _workspace.Project(consumer).DocumentIds.ToList();
        var dependency = _workspace.Add(_dependency);
        var dependencyBefore = await CompileAsync(dependency);

        _workspace.SynchronizeReferences();

        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
        // Only the project that depends on it is compiled again, and it keeps its identity.
        Assert.NotSame(consumerBefore, await CompileAsync(consumer));
        Assert.Same(dependencyBefore, await CompileAsync(dependency));
        Assert.Equal(documentsBefore, _workspace.Project(consumer).DocumentIds);
        // The order comes from the references, not from the order of the adds.
        Assert.Equal([consumer, dependency], _workspace.CurrentSolution.ProjectIds);
        Assert.Equal([dependency, consumer],
            _workspace.CurrentSolution.GetProjectDependencyGraph().GetTopologicallySortedProjects(_cts.Token));
    }

    [Fact]
    public async Task LateAdd_SynchronizingAgainIsANoOp()
    {
        var consumer = _workspace.Add(_consumer);
        _workspace.Add(_dependency);
        _workspace.SynchronizeReferences();
        var solution = _workspace.CurrentSolution;
        var compilation = await CompileAsync(consumer);

        _workspace.SynchronizeReferences();

        Assert.Same(solution, _workspace.CurrentSolution);
        Assert.Same(compilation, await CompileAsync(consumer));
    }

    [Fact]
    public async Task LateAdd_AnEditOfTheDependencyReachesTheConsumer()
    {
        var consumer = _workspace.Add(_consumer);
        var dependency = _workspace.Add(_dependency);
        _workspace.SynchronizeReferences();
        Assert.Empty(await DiagnosticsAsync(consumer));

        _workspace.ReplaceText(dependency, "GetDescription", "GetText");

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
        var consumer = _workspace.Add(_consumer);
        Assert.Empty(await DiagnosticsAsync(consumer));

        var source = Path.Combine(_dependency, "DependencyMgt.al");
        File.WriteAllText(source, File.ReadAllText(source).Replace("GetDescription", "GetText", StringComparison.Ordinal));
        var dependency = _workspace.Add(_dependency);
        Assert.Empty(await DiagnosticsAsync(consumer));

        // The project wins over the package, whether or not the symbol reference stays.
        _workspace.SynchronizeReferences(keepSymbolReferences: true);
        AssertReferences(consumer, projects: [dependency], symbols: ["Dependency"]);
        Assert.Equal([MissingProcedure], await DiagnosticsAsync(consumer));

        _workspace.SynchronizeReferences();
        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Equal([MissingProcedure], await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The version check is the caller's: a project that is too old is accepted as a reference and its
    /// objects are found. The version is only reported as long as the symbol reference is there.
    /// </summary>
    [Fact]
    public async Task LateAdd_TheWorkspaceAcceptsAProjectThatIsTooOld()
    {
        EditAppJson(_consumer, app => app["dependencies"]![0]!["version"] = "2.0.0.0");
        var consumer = _workspace.Add(_consumer);
        var dependency = _workspace.Add(_dependency);

        // With the check, the reference stays a missing package.
        _workspace.SynchronizeReferences();
        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Equal(MissingDependency, await DiagnosticsAsync(consumer));

        Assert.True(_workspace.TryApplyChanges(
            _workspace.CurrentSolution.AddProjectReference(consumer, _workspace.ReferenceTo(dependency))));
        Assert.Equal([new("", 0, 0, "error", "AL1022")], await DiagnosticsAsync(consumer));

        Assert.True(_workspace.TryApplyChanges(_workspace.CurrentSolution
            .RemoveSymbolReference(consumer, _workspace.Project(consumer).SymbolReferences.Single())));
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    // --- A cycle ---------------------------------------------------------------------------------

    /// <summary>
    /// Building the new solution fails, so nothing is applied, but the late project is already in the
    /// workspace. The check has to come before the add.
    /// </summary>
    [Fact]
    public void Cycle_AddingTheReferencesFailsAfterTheProjectIsAdded()
    {
        MakeTheDependencyDependOnTheConsumer();
        var consumer = _workspace.Add(_consumer);
        var dependency = _workspace.Add(_dependency);
        var solution = _workspace.CurrentSolution;

        var exception = Assert.Throws<InvalidOperationException>(() => _workspace.SynchronizeReferences());

        AssertMessage("already transitively references the target project", exception.Message);
        Assert.Same(solution, _workspace.CurrentSolution);
        Assert.Equal([consumer, dependency], _workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>
    /// <see cref="Solution.WithProjectReferences"/> doesn't look for a cycle. Applying the result does, but
    /// one reference at a time, so the workspace is left with half of the change.
    /// </summary>
    [Fact]
    public void Cycle_WithProjectReferencesIsRefusedHalfwayWhenItIsApplied()
    {
        var consumer = _workspace.Add(_consumer);
        var dependency = _workspace.Add(_dependency);
        var cyclic = _workspace.CurrentSolution
            .WithProjectReferences(consumer, [_workspace.ReferenceTo(dependency)])
            .WithProjectReferences(dependency, [_workspace.ReferenceTo(consumer)]);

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

    [Theory]
    [MemberData(nameof(SpellingsOfTheSameFolder))]
    public async Task SecondAdd_MakesASecondProject(string spelling)
    {
        var consumer = _workspace.Add(_consumer);
        var first = _workspace.Add(_dependency);
        _workspace.SynchronizeReferences();
        var consumerBefore = await CompileAsync(consumer);
        var firstBefore = await CompileAsync(first);

        var second = _workspace.Add(Spell(_dependency, spelling));

        Assert.NotEqual(first, second);
        Assert.Equal([consumer, first, second], _workspace.CurrentSolution.ProjectIds);
        Assert.NotSame(firstBefore, await CompileAsync(second));
        // The projects that were there keep their compilation.
        Assert.Same(firstBefore, await CompileAsync(first));
        Assert.Same(consumerBefore, await CompileAsync(consumer));
    }

    /// <summary>
    /// What two projects with one app id cost once both are referenced. On DevTools 18.x every object of the
    /// dependency is ambiguous; on 30.x the compiler fails (AL0999) and reports nothing else.
    /// </summary>
    [Fact]
    public async Task SecondAdd_ReferencingBothBreaksTheConsumer()
    {
        var consumer = _workspace.Add(_consumer);
        var first = _workspace.Add(_dependency);
        var second = _workspace.Add(_dependency);

        Assert.True(_workspace.TryApplyChanges(_workspace.CurrentSolution
            .AddProjectReference(consumer, _workspace.ReferenceTo(first))
            .AddProjectReference(consumer, _workspace.ReferenceTo(second))));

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
        var info = _workspace.CreateInfo(_dependency);
        _workspace.AddInfo(info);

        Assert.Throws<ArgumentException>(() => _workspace.AddInfo(info));
        Assert.Single(_workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>
    /// Why the guard has its own lookup: <see cref="Solution.FindProject"/> compares the text of the paths,
    /// and it ignores case on every platform, also where another casing is another folder.
    /// </summary>
    [Fact]
    public void FindProject_FindsTheFolderOnlyByItsNormalizedPath()
    {
        var dependency = _workspace.Add(_dependency);

        Assert.Equal(dependency, _workspace.CurrentSolution.FindProject(_dependency)?.Id);
        Assert.Equal(dependency, _workspace.CurrentSolution.FindProject(_dependency.ToUpperInvariant())?.Id);
        Assert.Null(_workspace.CurrentSolution.FindProject(Spell(_dependency, "trailing separator")));
        Assert.Null(_workspace.CurrentSolution.FindProject(Spell(_dependency, "parent segment")));
    }

    [Theory]
    [MemberData(nameof(SpellingsOfTheSameFolder))]
    public async Task SecondAdd_BehindALookupOfTheNormalizedPathIsANoOp(string spelling)
    {
        var consumer = _workspace.Add(_consumer);
        var first = _workspace.AddOnce(_dependency);
        _workspace.SynchronizeReferences();
        var consumerBefore = await CompileAsync(consumer);
        var firstBefore = await CompileAsync(first);
        var solution = _workspace.CurrentSolution;

        var second = _workspace.AddOnce(Spell(_dependency, spelling));
        _workspace.SynchronizeReferences();

        Assert.Equal(first, second);
        Assert.Same(solution, _workspace.CurrentSolution);
        Assert.Same(firstBefore, await CompileAsync(first));
        Assert.Same(consumerBefore, await CompileAsync(consumer));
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
        var project = _workspace.Project(id);
        Assert.Equal(projects, project.ProjectReferences.Select(reference => reference.ProjectId));
        Assert.Equal(symbols, project.SymbolReferences.Select(reference => reference.Name));
    }

    private async Task<Compilation> CompileAsync(ProjectId id) =>
        await _workspace.Project(id).GetCompilationAsync(_cts.Token)
            ?? throw new InvalidOperationException("The workspace returned no compilation.");

    private async Task<IReadOnlyList<ReportedDiagnostic>> DiagnosticsAsync(ProjectId id)
    {
        var project = _workspace.Project(id);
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

    /// <summary>
    /// The smallest workspace on <see cref="FileBasedWorkspace"/>: its manifest helpers, and nothing it
    /// doesn't do itself except in the methods that say so.
    /// </summary>
    private sealed class SpikeWorkspace() : FileBasedWorkspace(HostServices.DefaultHost, "ALCops.SpikeF")
    {
        public override bool CanApplyChange(ApplyChangesKind feature) => true;

        public Project Project(ProjectId id) =>
            CurrentSolution.GetProject(id) ?? throw new InvalidOperationException($"{id} is not in the workspace.");

        public ProjectReference ReferenceTo(ProjectId id) => new(id, Project(id).FilePath!);

        /// <summary>Everything app.json says, with each dependency as a symbol reference unless it's in <paramref name="dependencies"/>.</summary>
        public ProjectInfo CreateInfo(string folder, params ProjectId[] dependencies)
        {
            var manifest = LoadProjectManifest(folder, []).Manifest;
            var given = dependencies.Select(id => Project(id).ProjectDefinition!.AppId).ToHashSet();
            return CreateProjectInfo(
                folder,
                packageCachePaths: [PackageCache(folder)],
                options: CreateCompilationOptionsFromManifest(manifest),
                parseOptions: CreateParseOptionsFromManifest(manifest),
                projectReferences: dependencies.Select(ReferenceTo),
                symbolReferences: manifest.GetAllReferences().Where(reference => !given.Contains(reference.AppId)),
                projectDefinition: CreateProjectDefinitionFromManifest(manifest));
        }

        public void AddInfo(ProjectInfo info) => OnProjectAdded(info);

        public ProjectId Add(string folder, params ProjectId[] dependencies)
        {
            var info = CreateInfo(folder, dependencies);
            AddInfo(info);
            AddDocumentsFromProjectPath(folder, info.Id);
            return info.Id;
        }

        /// <summary>
        /// The guard that the workspace doesn't have. It isn't <see cref="Solution.FindProject"/>, which takes
        /// two folders that differ only in case for one, also on Linux. The guard treats macOS as its
        /// default, case-insensitive volume, but no test gives the guard another casing there. The tool
        /// must follow the casing of the volume.
        /// </summary>
        public ProjectId AddOnce(string folder)
        {
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var casing = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            var known = CurrentSolution.Projects.FirstOrDefault(project =>
                string.Equals(Path.GetDirectoryName(project.FilePath), normalized, casing));
            return known?.Id ?? Add(normalized);
        }

        /// <summary>
        /// The step after an add that the workspace doesn't do: each symbol reference that a loaded project
        /// satisfies becomes a project reference.
        /// </summary>
        public void SynchronizeReferences(bool keepSymbolReferences = false)
        {
            var matches =
                from project in CurrentSolution.Projects
                from symbol in project.SymbolReferences
                from target in CurrentSolution.Projects
                where target.ProjectDefinition is { } app && app.AppId == symbol.AppId
                    && symbol.IsSatisfiedBy(app.Publisher, app.Name, app.AppId, app.Version)
                select (project.Id, Symbol: symbol, Reference: ReferenceTo(target.Id));

            var solution = CurrentSolution;
            foreach (var (id, symbol, reference) in matches.ToList())
            {
                if (!solution.GetProject(id)!.ProjectReferences.Contains(reference))
                    solution = solution.AddProjectReference(id, reference);
                if (!keepSymbolReferences)
                    solution = solution.RemoveSymbolReference(id, symbol);
            }

            Assert.True(TryApplyChanges(solution));
        }

        public void ReplaceText(ProjectId id, string oldText, string newText)
        {
            foreach (var document in Project(id).Documents)
            {
                var text = File.ReadAllText(document.FilePath!);
                if (text.Contains(oldText, StringComparison.Ordinal))
                {
                    OnDocumentTextChanged(
                        document.Id,
                        SourceText.From(text.Replace(oldText, newText, StringComparison.Ordinal)),
                        PreservationMode.PreserveValue);
                }
            }
        }
    }
}
