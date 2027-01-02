using System.Text.Json;
using ALCops.Engine.Services;
using ALCops.Mcp.Tests.Spikes;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;
using Xunit;
using ProjectLoader = ALCops.Engine.Services.ProjectLoader;

namespace ALCops.Mcp.Tests;

/// <summary>The .NET type that the fixture <c>DotNetProject</c> declares; the test puts this assembly on its probing path.</summary>
public static class ProbedType
{
    public static int GetValue() => 1;
}

/// <summary>
/// The one workspace for all projects (D12): what app.json declares reaches the project, and the projects
/// in it do not get in each other's way, except that a project compiles against the loaded projects it
/// depends on (D24, WP04.3). The comparison with <c>al compile</c> is in
/// <see cref="DependencySymbolsSpikeTests"/>; most tests here need no compiler process.
/// </summary>
public sealed class AlProjectWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-workspace-test-{Guid.NewGuid():N}");
    private readonly ProjectSessionManager _sessions = new(new ProjectLoader());
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(120));

    public void Dispose()
    {
        _cts.Dispose();
        _sessions.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    // --- The options of app.json -----------------------------------------------------------------

    /// <summary>The control: what the fixture reports without the options that the tests below set.</summary>
    [Fact]
    public async Task WithoutOptions_ReportsTheImplicitWithAndTheObsoleteCall()
    {
        var session = await LoadAsync(CopyFixture("AppJsonOptionsProject"));

        Assert.Equal([ImplicitWith, ObsoleteCall], await DiagnosticsAsync(session));
    }

    [Fact]
    public async Task Runtime_SetsTheLanguageVersion()
    {
        var session = await LoadOptionsProjectAsync("runtime", "\"13.0\"");

        Assert.Equal(new Version(13, 0), session.GetProject().ParseOptions.RuntimeVersion);
        Assert.Equal(
            [ImplicitWith, new("Runtime.al", 5, 14, "error", "AL0666"), ObsoleteCall],
            await DiagnosticsAsync(session));
    }

    [Fact]
    public async Task Features_SetTheCompilerFeatures()
    {
        var session = await LoadOptionsProjectAsync("features", """["NoImplicitWith"]""");

        Assert.True(session.GetProject().CompilationOptions.CompilerFeatures.HasFlag(CompilerFeatures.NoImplicitWith));
        Assert.Equal(
            [ImplicitWith with { Severity = "error", Id = "AL0118" }, ObsoleteCall],
            await DiagnosticsAsync(session));
    }

    [Fact]
    public async Task Target_SetsTheCompilationTarget()
    {
        var session = await LoadOptionsProjectAsync("target", "\"OnPrem\"");

        Assert.Equal(CompilationTarget.OnPrem, session.GetProject().CompilationOptions.Target);
        Assert.Equal([ObsoleteCall], await DiagnosticsAsync(session));
    }

    [Fact]
    public async Task SuppressWarnings_SuppressesTheRule()
    {
        var session = await LoadOptionsProjectAsync("suppressWarnings", """["AL0432"]""");

        Assert.Equal(
            ReportDiagnostic.Suppress,
            session.GetProject().CompilationOptions.SpecificDiagnosticOptions["AL0432"]);
        Assert.Equal([ImplicitWith], await DiagnosticsAsync(session));
    }

    /// <summary>Also in a file that the refresh adds later.</summary>
    [Fact]
    public async Task PreprocessorSymbols_CompileTheConditionalCode()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        TestAnalyzers.SetAppJson(project, "preprocessorSymbols", """["SPIKE_SYMBOL"]""");
        var session = await LoadAsync(project);
        ReportedDiagnostic conditional = new("PreprocessorSymbols.al", 8, 26, "warning", "AL0432");

        Assert.Equal([ImplicitWith, conditional, ObsoleteCall], await DiagnosticsAsync(session));

        var added = await File.ReadAllTextAsync(Path.Combine(project, "PreprocessorSymbols.al"), _cts.Token);
        await File.WriteAllTextAsync(
            Path.Combine(project, "Added.al"),
            added.Replace("50101 \"Conditional Caller\"", "50110 \"Added Caller\"", StringComparison.Ordinal),
            _cts.Token);

        Assert.Same(session, await LoadAsync(project));
        Assert.Equal(
            [conditional with { File = "Added.al" }, ImplicitWith, conditional, ObsoleteCall],
            await DiagnosticsAsync(session));
    }

    /// <summary>
    /// A file that is still being written. The compiler's reader loops forever on it, so this must not
    /// reach the compiler; the load runs in a task of its own to turn that hang into a failure.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("{ \"name\": ")]
    [InlineData("{ \"name\": \"App\", ")]
    public async Task ATruncatedAppJson_FailsInsteadOfHanging(string json)
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var original = await File.ReadAllTextAsync(Path.Combine(project, "app.json"), _cts.Token);
        await File.WriteAllTextAsync(Path.Combine(project, "app.json"), json, _cts.Token);

        var failure = await Assert.ThrowsAsync<JsonException>(
            () => Task.Run(() => LoadAsync(project)).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains(Path.Combine(project, "app.json"), failure.Message, StringComparison.Ordinal);

        // The failure leaves nothing behind: once the file is complete, the project loads.
        await File.WriteAllTextAsync(Path.Combine(project, "app.json"), original, _cts.Token);
        var session = await LoadAsync(project);
        Assert.Equal([session.ProjectId], session.Workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>
    /// app.json is read once: the compiler gets the text that was checked, and not what a save has made of
    /// the file since. In a task of its own for the same reason as above.
    /// </summary>
    [Fact]
    public async Task AnAppJsonRewrittenAfterTheCheck_DoesNotReachTheCompiler()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var appJson = Path.Combine(project, "app.json");
        TestAnalyzers.SetAppJson(project, "runtime", "\"13.0\"");
        var checkedText = await ProjectLoader.ReadAppJsonAsync(appJson, _cts.Token);
        await File.WriteAllTextAsync(appJson, "{ \"name\": ", _cts.Token);
        using var workspace = new AlProjectWorkspace();
        var diagnostics = new List<Diagnostic>();

        var info = await Task.Run(() => workspace.CreateProject(project, checkedText, null, [], [], diagnostics))
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("AppJsonOptions", info.AssemblyName);
        Assert.Equal(new Version(13, 0), info.ParseOptions!.RuntimeVersion);
        Assert.Empty(diagnostics);
    }

    /// <summary>
    /// The two things the compiler's own file reader does besides parsing: it fills in the variables of a
    /// Directory.App.Props.json in a folder above, and it validates the values.
    /// </summary>
    [Fact]
    public async Task TheManifest_UsesDirectoryPropsAndIsValidated()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        await File.WriteAllTextAsync(
            Path.Combine(Path.GetDirectoryName(project)!, "Directory.App.Props.json"),
            """{ "variables": { "AppName": "From Props" } }""", _cts.Token);
        TestAnalyzers.SetAppJson(project, "name", "\"$(AppName)\"");
        TestAnalyzers.SetAppJson(project, "publisher", "\" ALCops\"");
        using var workspace = new AlProjectWorkspace();
        var diagnostics = new List<Diagnostic>();

        var inputs = await ProjectInputs.ReadAsync(project, previous: null, _cts.Token);
        var info = workspace.CreateProject(
            project, await File.ReadAllTextAsync(Path.Combine(project, "app.json"), _cts.Token), inputs.Props, [], [], diagnostics);

        Assert.Equal("From Props", info.AssemblyName);
        Assert.Contains("publisher", Assert.Single(diagnostics).GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAppJsonTheCompilerRefuses_FailsWithWhatItSays()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        await File.WriteAllTextAsync(Path.Combine(project, "app.json"), "[]", _cts.Token);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => LoadAsync(project));

        Assert.Contains(Path.Combine(project, "app.json"), failure.Message, StringComparison.Ordinal);
        Assert.Contains("The manifest file is not valid", failure.Message, StringComparison.Ordinal);
    }

    // --- References, InternalsVisibleTo and probing paths ----------------------------------------

    [Fact]
    public async Task Dependencies_BecomeSymbolReferences()
    {
        var session = await LoadAsync(CopyFixture("DependencyConsumer"));

        var reference = Assert.Single(session.GetProject().SymbolReferences);
        Assert.Equal("Dependency", reference.Name);
        Assert.Empty(session.GetProject().ProjectReferences);
    }

    /// <summary>
    /// The provider's grant, seen from the consumer. There is no package here, so what lets the consumer
    /// through is the grant on the loaded project.
    /// </summary>
    [Theory]
    [InlineData("InternalsProvider", "InternalsConsumer")]
    [InlineData("InternalsConsumer", "InternalsProvider")]
    public async Task InternalsVisibleTo_GivesAnotherLoadedProjectAccess(string first, string second)
    {
        var sessions = new[] { await LoadAsync(CopyFixture(first)), await LoadAsync(CopyFixture(second)) };
        var provider = sessions.Single(s => s.GetProject().Name == "InternalsProvider");
        var consumer = sessions.Single(s => s.GetProject().Name == "InternalsConsumer");

        Assert.Equal("InternalsConsumer", Assert.Single(provider.GetProject().InternalsVisibleToModules).Name);
        AssertReferences(consumer, projects: [provider], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>The control for the test above: without the grant the same call is an access error.</summary>
    [Fact]
    public async Task WithoutInternalsVisibleTo_TheCallIsAnAccessError()
    {
        var providerPath = CopyFixture("InternalsProvider");
        TestAnalyzers.SetAppJson(providerPath, "internalsVisibleTo", "[]");
        await LoadAsync(providerPath);
        var consumer = await LoadAsync(CopyFixture("InternalsConsumer"));

        Assert.Equal([new("InternalCaller.al", 7, 26, "error", "AL0161")], await DiagnosticsAsync(consumer));
    }

    /// <summary>The same when the provider is not loaded, but a package in the consumer's cache.</summary>
    [AlCompilerFact]
    public async Task InternalsVisibleTo_InAPackageGivesTheConsumerAccess()
    {
        var consumer = CopyFixture("InternalsConsumer");
        await BuildPackageAsync(CopyFixture("InternalsProvider"), consumer);

        Assert.Empty(await AlCompiler.CompileAsync(consumer, OutputPackage, ct: _cts.Token));
        Assert.Empty(await DiagnosticsAsync(await LoadAsync(consumer)));
    }

    [Fact]
    public async Task AssemblyProbingPaths_ResolveADotNetType()
    {
        var project = CopyFixture("DotNetProject");
        CreateProbingFolder(project);
        WriteSettings(project, """{ "al.assemblyProbingPaths": ["./probing", "does-not-exist"] }""");

        var session = await LoadAsync(project);

        Assert.Equal(
            [Path.Combine(project, "probing"), Path.Combine(project, "does-not-exist")],
            session.GetProject().AssemblyProbingPaths);
        Assert.Empty(await DiagnosticsAsync(session));
    }

    /// <summary>The control for the test above, and the default: no setting, no probing paths.</summary>
    [Fact]
    public async Task WithoutAssemblyProbingPaths_TheDotNetTypeIsMissing()
    {
        var project = CopyFixture("DotNetProject");
        CreateProbingFolder(project);

        var session = await LoadAsync(project);

        Assert.Empty(session.GetProject().AssemblyProbingPaths);
        Assert.Contains(await DiagnosticsAsync(session), d => d.File == "DotNetTypes.al" && d.Severity == "error");
    }

    [AlCompilerFact]
    public async Task AssemblyProbingPaths_AgreeWithTheCompiler()
    {
        var project = CopyFixture("DotNetProject");
        var probing = CreateProbingFolder(project);

        DependencySymbolsSpikeTests.AssertAgrees(
            await AlCompiler.CompileAsync(project, OutputPackage, ct: _cts.Token),
            await DiagnosticsAsync(await LoadAsync(project)),
            "without a probing path");

        var configured = CopyFixture("DotNetProject");
        TestAnalyzers.SetAppJson(configured, "id", $"\"{Guid.NewGuid()}\"");
        WriteSettings(configured, $$"""{ "al.assemblyProbingPaths": "{{probing.Replace('\\', '/')}}" }""");
        DependencySymbolsSpikeTests.AssertAgrees(
            await AlCompiler.CompileAsync(configured, OutputPackage, assemblyProbingPath: probing, ct: _cts.Token),
            await DiagnosticsAsync(await LoadAsync(configured)),
            "with a probing path");
    }

    // --- Project references between loaded projects ----------------------------------------------

    /// <summary>
    /// WP04's acceptance: neither project has a package of the dependency, so only the reference to the loaded
    /// project can resolve its symbols. The order in which the tools happen to ask for them does not matter.
    /// </summary>
    [Theory]
    [InlineData("Dependency", "DependencyConsumer")]
    [InlineData("DependencyConsumer", "Dependency")]
    public async Task TwoApps_CompileWithoutMissingSymbolsInEitherOrder(string first, string second)
    {
        var sessions = new Dictionary<string, ProjectSession>
        {
            [first] = await LoadAsync(CopyFixture(first)),
            [second] = await LoadAsync(CopyFixture(second)),
        };

        var consumer = sessions["DependencyConsumer"];
        AssertReferences(consumer, projects: [sessions["Dependency"]], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
        Assert.Empty(await DiagnosticsAsync(sessions["Dependency"]));
    }

    /// <summary>
    /// The last project uses the first one through the one in the middle, which propagates its dependencies.
    /// Every order: a project in the middle is connected on both sides. Each project is compiled before the
    /// next one is loaded, as in a sequence of tool calls, and must not keep what it could not find then.
    /// </summary>
    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    public async Task AChainOfThree_CompilesInEveryOrder(int first, int second, int third)
    {
        string[] chain = [CopyFixture("Dependency"), CopyFixture("DependencyPropagator"), CreatePropagatorConsumer()];
        var sessions = new ProjectSession[3];
        foreach (var i in new[] { first, second, third })
        {
            sessions[i] = await LoadAsync(chain[i]);
            await DiagnosticsAsync(sessions[i]);
        }

        AssertReferences(sessions[0], projects: [], symbols: []);
        AssertReferences(sessions[1], projects: [sessions[0]], symbols: []);
        AssertReferences(sessions[2], projects: [sessions[1]], symbols: []);
        foreach (var session in sessions)
            Assert.Empty(await DiagnosticsAsync(session));
    }

    /// <summary>The control for the test above: a dependency that is not propagated stays out of reach, as for <c>al compile</c>.</summary>
    [AlCompilerFact]
    public async Task AChainOfThree_WithoutPropagationTheFirstProjectIsOutOfReach()
    {
        var dependency = CopyFixture("Dependency");
        var middle = CopyFixture("DependencyPropagator");
        TestAnalyzers.SetAppJson(middle, "propagateDependencies", "false");
        await BuildPackageAsync(dependency, middle);
        var consumer = CreatePropagatorConsumer();
        await BuildPackageAsync(dependency, consumer);
        await BuildPackageAsync(middle, consumer, "middle.app");

        await LoadAsync(dependency);
        await LoadAsync(middle);
        var diagnostics = await DiagnosticsAsync(await LoadAsync(consumer));

        Assert.NotEmpty(diagnostics);
        Assert.Equal(await AlCompiler.CompileAsync(consumer, OutputPackage, ct: _cts.Token), diagnostics);
    }

    /// <summary>Only what a loaded project satisfies is replaced. The other symbol references stay as they are.</summary>
    [Fact]
    public async Task ADependencyThatIsNotLoaded_KeepsItsSymbolReference()
    {
        var consumerPath = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumerPath, "dependencies",
            $"[{DependencyOn("00000000-0000-0000-0000-000000000006", "Dependency")}, {DependencyOn(Guid.NewGuid().ToString(), "Missing")}]");
        Directory.CreateDirectory(Path.Combine(consumerPath, ".alpackages"));

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(CopyFixture("Dependency"));

        AssertReferences(consumer, projects: [dependency], symbols: ["Missing"]);
        Assert.Equal([new("", 0, 0, "error", "AL1022")], await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// A call for the consumer can take a snapshot at any moment. With both references in it, the compiler converts
    /// the dependency's source for the symbol reference, which can fail (AL1024). Many dependencies are replaced by
    /// one synchronization here, so that a state in between would last long enough to be seen.
    /// </summary>
    [Fact]
    public async Task TheSynchronization_ShowsNoSnapshotWithBothReferences()
    {
        var (consumer, lastDependency) = await LoadConsumerAndAddDependenciesAsync();
        await consumer.GetCompilationAsync(_cts.Token);
        var workspace = consumer.Workspace;
        var watching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var done = new CancellationTokenSource();
        var watcher = Task.Factory.StartNew(
            () =>
            {
                var snapshots = new List<Solution> { workspace.CurrentSolution };
                watching.SetResult();
                while (!done.IsCancellationRequested)
                {
                    var snapshot = workspace.CurrentSolution;
                    if (snapshot != snapshots[^1])
                        snapshots.Add(snapshot);
                }

                return snapshots;
            },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await watching.Task;

        try
        {
            await LoadAsync(lastDependency);
        }
        finally
        {
            // Also when the load fails: the loop would keep a core busy for the rest of the test run.
            await done.CancelAsync();
            await watcher;
        }

        var states = (await watcher).Append(workspace.CurrentSolution)
            .Select(solution => solution.GetProject(consumer.ProjectId)!)
            .Select(project => (Projects: project.ProjectReferences.Count(), Symbols: project.SymbolReferences.Count))
            .Distinct();
        Assert.Equal([(0, ManyDependencies), (ManyDependencies, 0)], states);
    }

    /// <summary>A refresh does not wait for the load gate. What it changes during a synchronization must not get lost.</summary>
    [Fact]
    public async Task ARefreshDuringTheSynchronization_KeepsItsChanges()
    {
        var (consumer, lastDependency) = await LoadConsumerAndAddDependenciesAsync();
        var workspace = consumer.Workspace;
        var refreshing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var done = new CancellationTokenSource();
        var refresh = Task.Run(async () =>
        {
            var added = new List<DocumentId>();
            while (!done.IsCancellationRequested)
            {
                var document = ProjectLoader.CreateDocumentInfo(
                    consumer.ProjectId, Path.Combine(consumer.ProjectPath, $"Added{added.Count}.al"), "");
                await workspace.AddDocumentAsync(document);
                added.Add(document.Id);
                refreshing.TrySetResult();
            }

            return added;
        });
        await refreshing.Task;

        try
        {
            await LoadAsync(lastDependency);
        }
        finally
        {
            await done.CancelAsync();
            await refresh;
        }

        Assert.Empty((await refresh).Except(consumer.GetProject().DocumentIds));
        Assert.Equal(ManyDependencies, consumer.GetProject().ProjectReferences.Count());
    }

    // --- A package that uses a loaded project (F31) ----------------------------------------------
    //
    // A package in the consumer's cache has a type of the loaded dependency in a signature. From DevTools 30.0.42
    // the compiler resolves it from the loaded project. Before that it looks among symbol files only, where the
    // dependency no longer is once the project reference has replaced its symbol reference (D29). `al compile`
    // with packages of the same sources reports nothing. So the tests named Today_* assert a gap with it on 18.x, and parity
    // on 30.x; the last one asserts a gap on both, which almcp 30.0.47 has too.

    /// <summary>Parity: no diagnostic, whatever the order of the loads and whether the dependency's own package is there.</summary>
    [AlCompilerTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Today_APackageThatUsesALoadedDependency_FindsItsTypesOnlyFrom30(bool dependencyFirst, bool dependencyCached)
    {
        var dependencyPath = CopyFixture("Dependency");
        var consumerPath = await CreateConsumerOfAPackageThatUsesAsync(dependencyPath, UseTheTable);
        Assert.Empty(await AlCompiler.CompileAsync(consumerPath, OutputPackage, ct: _cts.Token));
        if (!dependencyCached)
            File.Delete(Path.Combine(consumerPath, ".alpackages", "dependency.app"));

        if (dependencyFirst)
            await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        await DiagnosticsAsync(consumer);
        var dependency = await LoadAsync(dependencyPath);

        AssertReferences(consumer, projects: [dependency], symbols: ["DependencyPropagator"]);
        AssertPackageGap([TableOfThePackage], await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// Parity: no diagnostic. The source of the dependency has a procedure that its package lacks, and the
    /// consumer calls it directly as well, which works on every version.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_APackageThatUsesALoadedDependency_SeesItsSourceOnlyFrom30()
    {
        var dependency = CopyFixture("Dependency");
        var consumer = await CreateConsumerOfAPackageThatUsesAsync(dependency, CallTheNewProcedure);
        await ReplaceInFileAsync(dependency, "DependencyMgt.al", "GetDescription", "GetNewDescription");
        await ReplaceInFileAsync(consumer, "ConsumerMgt.al", "GetDescription", "GetNewDescription");

        var session = await LoadAsync(consumer);
        Assert.Equal(
            [new("ConsumerMgt.al", 8, 54, "error", "AL0132"), ProcedureThroughThePackage],
            await DiagnosticsAsync(session));

        await LoadAsync(dependency);

        AssertPackageGap([ProcedureThroughThePackage], await DiagnosticsAsync(session));
    }

    /// <summary>
    /// Parity: no diagnostic after the edit. The consumer sees the dependency through the package as well, and
    /// that view follows an edit too. The consumer in the second case is one project further away.
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Today_AnEditOfTheDependency_ReachesTheConsumerThroughAPackageOnlyFrom30(
        bool callForTheDependency, bool throughAPropagator)
    {
        var dependency = CopyFixture("Dependency");
        var consumer = await CreateConsumerOfAPackageThatUsesAsync(dependency, CallTheNewProcedure);
        await LoadAsync(dependency);
        if (throughAPropagator)
        {
            DependOnTheLoadedPropagator(consumer);
            await LoadAsync(CreateLoadedPropagator());
        }

        var session = await LoadAsync(consumer);
        Assert.Equal([ProcedureThroughThePackage], await DiagnosticsAsync(session));

        await AddTheNewProcedureAsync(dependency);
        await LoadAsync(callForTheDependency ? dependency : consumer);

        AssertPackageGap([ProcedureThroughThePackage], await DiagnosticsAsync(session));
    }

    /// <summary>
    /// Parity: no diagnostic. The dependency is loaded last, below a project that the consumer depends on, and
    /// both were compiled before. They do not keep what they found then: the synchronization needs no step for that.
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Today_ADependencyLoadedBelowACompiledProject_ReachesThePackageOnlyFrom30(bool propagatorFirst)
    {
        var dependencyPath = CopyFixture("Dependency");
        var consumerPath = await CreateConsumerOfAPackageThatUsesAsync(dependencyPath, UseTheTable);
        DependOnTheLoadedPropagator(consumerPath);
        var propagatorPath = CreateLoadedPropagator();

        foreach (var path in propagatorFirst ? [propagatorPath, consumerPath] : new[] { consumerPath, propagatorPath })
            await DiagnosticsAsync(await LoadAsync(path));
        await LoadAsync(dependencyPath);

        Assert.Empty(await DiagnosticsAsync(await LoadAsync(propagatorPath)));
        AssertPackageGap([TableOfThePackage], await DiagnosticsAsync(await LoadAsync(consumerPath)));
    }

    /// <summary>
    /// Parity: no diagnostic. It is a loaded project that has the package and propagates it, and that project
    /// depends on the loaded dependency as well.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_APackageThatALoadedProjectPropagates_FindsTheTypesOfALoadedProjectOnlyFrom30()
    {
        var (dependencyPath, propagatorPath, consumerPath) = await CreatePropagatedPackageAsync(propagatorDeclaresTheDependency: true);

        var dependency = await LoadAsync(dependencyPath);
        var propagator = await LoadAsync(propagatorPath);
        var consumer = await LoadAsync(consumerPath);

        AssertReferences(propagator, projects: [dependency], symbols: ["DependencyPropagator"]);
        AssertReferences(consumer, projects: [dependency, propagator], symbols: []);
        Assert.Empty(await DiagnosticsAsync(propagator));
        AssertPackageGap([TableOfThePackage], await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// Parity: no diagnostic. As above, but the project that propagates the package does not depend on the loaded
    /// dependency. The compiler then does not find the package's table in the consumer, also on 30.x: almcp 30.0.47
    /// reports the same AL0133 for these projects.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_APackageThatALoadedProjectPropagates_MissesTheTypesOfAProjectItDoesNotDependOn()
    {
        var (dependencyPath, propagatorPath, consumerPath) = await CreatePropagatedPackageAsync(propagatorDeclaresTheDependency: false);
        await BuildPackageAsync(propagatorPath, consumerPath, "loaded-propagator.app");
        Assert.Empty(await AlCompiler.CompileAsync(consumerPath, OutputPackage, ct: _cts.Token));

        var dependency = await LoadAsync(dependencyPath);
        var propagator = await LoadAsync(propagatorPath);
        var consumer = await LoadAsync(consumerPath);

        AssertReferences(propagator, projects: [], symbols: ["DependencyPropagator"]);
        AssertReferences(consumer, projects: [dependency, propagator], symbols: []);
        Assert.Empty(await DiagnosticsAsync(propagator));
        AssertGap(
            today: [TableOfThePackage],
            await DiagnosticsAsync(consumer),
            parity: "no diagnostic, as for al compile.",
            issue: "F31");
    }

    /// <summary>
    /// The compiler cannot make symbols of a dependency with such an object, which every edit passes through,
    /// and reports AL1024 for a symbol reference on it. The consumer has none next to its project reference, and
    /// reports what <c>al compile</c> reports with the last good package of the dependency.
    /// </summary>
    [Theory]
    [InlineData("tableextension 50201 \"Broken\" extends \"Nope\" { }")]
    [InlineData("pageextension 50201 \"Broken\" extends \"Nope\" { }")]
    [InlineData("enumextension 50201 \"Broken\" extends \"Nope\" { }")]
    [InlineData("tableextension 50201 \"Broken\" extends")]
    public async Task ABrokenExtensionInTheDependency_StaysThere(string brokenExtension)
    {
        var dependencyPath = CopyFixture("Dependency");
        await File.WriteAllTextAsync(Path.Combine(dependencyPath, "Broken.al"), brokenExtension, _cts.Token);

        var consumer = await LoadAsync(CopyFixture("DependencyConsumer"));
        var dependency = await LoadAsync(dependencyPath);

        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.NotEmpty(await DiagnosticsAsync(dependency));
        Assert.Empty(await DiagnosticsAsync(consumer));

        File.Delete(Path.Combine(dependencyPath, "Broken.al"));

        Assert.Empty(await DiagnosticsAsync(await LoadAsync(consumer.ProjectPath)));
        Assert.Empty(await DiagnosticsAsync(dependency));
    }

    /// <summary>
    /// The same with a package that uses the dependency. A symbol reference next to the project reference would
    /// make the compiler convert the source for the package, and give AL1024 here.
    /// </summary>
    [AlCompilerTheory]
    [InlineData("")]
    [InlineData(UseTheTable)]
    public async Task ABrokenExtensionInTheDependency_StaysThereWithAPackageThatUsesIt(string statement)
    {
        var dependency = CopyFixture("Dependency");
        var consumer = await CreateConsumerOfAPackageThatUsesAsync(dependency, statement);
        var broken = Path.Combine(dependency, "Broken.al");
        await File.WriteAllTextAsync(broken, "tableextension 50201 \"Broken\" extends \"Nope\" { }", _cts.Token);
        await LoadAsync(dependency);
        var session = await LoadAsync(consumer);

        AssertConsumerIsClean(await DiagnosticsAsync(session));

        File.Delete(broken);
        await LoadAsync(consumer);

        AssertConsumerIsClean(await DiagnosticsAsync(session));

        // On 18.x the call is the gap of the Today_* tests above, whatever the state of the dependency.
        void AssertConsumerIsClean(IReadOnlyList<ReportedDiagnostic> diagnostics)
        {
            if (statement.Length == 0)
                Assert.Empty(diagnostics);
            else
                AssertPackageGap([TableOfThePackage], diagnostics);
        }
    }

    /// <summary>
    /// A loaded project propagates a package, and the consumer needs no symbol reference on the project to find it.
    /// </summary>
    [AlCompilerFact]
    public async Task APackageThatALoadedDependencyPropagates_IsFound()
    {
        var dependency = CopyFixture("Dependency");
        var propagatorPath = CopyFixture("DependencyPropagator");
        await BuildPackageAsync(dependency, propagatorPath);
        var consumerPath = CreatePropagatorConsumer();
        await BuildPackageAsync(dependency, consumerPath);

        var propagator = await LoadAsync(propagatorPath);
        var consumer = await LoadAsync(consumerPath);

        AssertReferences(consumer, projects: [propagator], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The source on disk, not the text that was loaded: an edit of the dependency reaches the next call for
    /// the consumer, whoever made it. The consumer's own files do not change.
    /// </summary>
    [Fact]
    public async Task AnEditOfTheDependencyOnDisk_ReachesTheNextCallForTheConsumer()
    {
        var dependency = CopyFixture("Dependency");
        var consumer = CopyFixture("DependencyConsumer");
        await LoadAsync(dependency);
        Assert.Empty(await DiagnosticsAsync(await LoadAsync(consumer)));

        await ReplaceInFileAsync(dependency, "DependencyMgt.al", "GetDescription", "GetText");

        Assert.Equal(
            [new("ConsumerMgt.al", 8, 54, "error", "AL0132")],
            await DiagnosticsAsync(await LoadAsync(consumer)));
    }

    [Fact]
    public async Task ADependencyThatIsGoneFromDisk_DoesNotFailTheConsumer()
    {
        var dependency = CopyFixture("Dependency");
        var consumer = CopyFixture("DependencyConsumer");
        await LoadAsync(dependency);
        var session = await LoadAsync(consumer);
        Directory.Delete(dependency, recursive: true);

        Assert.Same(session, await LoadAsync(consumer));
        Assert.Empty(await DiagnosticsAsync(session));
    }

    /// <summary>The compiler accepts both entries, and both name the same loaded project.</summary>
    [Fact]
    public async Task ADependencyDeclaredTwice_BecomesOneProjectReference()
    {
        const string Id = "00000000-0000-0000-0000-000000000006";
        var consumerPath = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumerPath, "dependencies",
            $"[{DependencyOn(Id, "Dependency")}, {DependencyOn(Id, "Dependency")}, {DependencyOn(Id, "Dependency", "0.9.0.0")}]");

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(CopyFixture("Dependency"));

        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The refused project is on a cycle with both loaded projects. They stay as they were, and once its
    /// app.json is corrected it loads and connects.
    /// </summary>
    [Fact]
    public async Task ACycle_IsRefusedBeforeTheAdd()
    {
        var dependency = CopyFixture("Dependency");
        var middle = await LoadAsync(CopyFixture("DependencyPropagator"));
        var consumer = await LoadAsync(CreatePropagatorConsumer());
        TestAnalyzers.SetAppJson(dependency, "dependencies",
            $"[{DependencyOn(consumer.GetProject().ProjectDefinition!.AppId.ToString(), "DependencyConsumer")}]");
        var solution = consumer.Workspace.CurrentSolution;

        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => LoadAsync(dependency));

        Assert.Equal(ProjectConflictKind.DependencyCycle, refused.Kind);
        Assert.Equal(dependency, refused.ProjectPath);
        Assert.Equal([consumer.ProjectPath, middle.ProjectPath], refused.LoadedProjectPaths);
        Assert.Contains(
            $"Dependency ({dependency}) -> DependencyConsumer ({consumer.ProjectPath}) -> " +
            $"DependencyPropagator ({middle.ProjectPath}) -> Dependency.",
            refused.Message, StringComparison.Ordinal);
        AssertTellsWhichAppJsonToEdit(refused, "from the app.json of another project in the cycle");
        Assert.Same(solution, consumer.Workspace.CurrentSolution);
        Assert.Same(consumer, await LoadAsync(consumer.ProjectPath));

        TestAnalyzers.SetAppJson(dependency, "dependencies", "[]");
        AssertReferences(middle, projects: [await LoadAsync(dependency)], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>The apps depend on each other, although the loaded one is too old to become a project reference.</summary>
    [Fact]
    public async Task ACycle_IsRefusedWhateverTheVersions()
    {
        await LoadAsync(CopyFixture("DependencyConsumer"));
        var dependency = CopyFixture("Dependency");
        TestAnalyzers.SetAppJson(dependency, "dependencies",
            $"[{DependencyOn("00000000-0000-0000-0000-000000000007", "DependencyConsumer", "2.0.0.0")}]");

        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => LoadAsync(dependency));

        Assert.Equal(ProjectConflictKind.DependencyCycle, refused.Kind);
    }

    /// <summary>The compiler reports this mistake about app.json, and no other project is involved.</summary>
    [Fact]
    public async Task AProjectThatDependsOnItself_IsNotRefused()
    {
        var project = CopyFixture("Dependency");
        TestAnalyzers.SetAppJson(project, "dependencies",
            $"[{DependencyOn("00000000-0000-0000-0000-000000000006", "Dependency")}]");

        var session = await LoadAsync(project);

        AssertReferences(session, projects: [], symbols: ["Dependency"]);
    }

    /// <summary>
    /// The refusal is what keeps the consumer compiling: with both projects referenced it does not
    /// (<c>SecondAdd_ReferencingBothBreaksTheConsumer</c> in <see cref="LateAddedProjectSpikeTests"/>).
    /// </summary>
    [Fact]
    public async Task ASecondFolderWithTheSameAppId_IsRefusedAndTheFirstProjectStays()
    {
        var consumer = await LoadAsync(CopyFixture("DependencyConsumer"));
        var first = await LoadAsync(CopyFixture("Dependency"));
        var second = CopyFixture("Dependency");
        var solution = consumer.Workspace.CurrentSolution;

        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => LoadAsync(second));

        Assert.Equal(ProjectConflictKind.DuplicateAppId, refused.Kind);
        Assert.Equal(second, refused.ProjectPath);
        Assert.Equal([first.ProjectPath], refused.LoadedProjectPaths);
        Assert.Contains(second, refused.Message, StringComparison.Ordinal);
        Assert.Contains(first.ProjectPath, refused.Message, StringComparison.Ordinal);
        AssertTellsWhichAppJsonToEdit(refused, $"in {Path.Combine(first.ProjectPath, "app.json")}");
        Assert.Contains("restart the server to use this folder instead", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"If {second} is the same folder under another path", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith($"use {first.ProjectPath}.", refused.Message, StringComparison.Ordinal);
        Assert.Same(solution, consumer.Workspace.CurrentSolution);
        Assert.Same(first, await LoadAsync(first.ProjectPath));
        AssertReferences(consumer, projects: [first], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>There is one app, so a change of its id, in an app.json that is gone or in the moved one, is wrong advice.</summary>
    [Fact]
    public async Task AMovedProjectFolder_IsRefusedWithTheAdviceToRestart()
    {
        var loaded = await LoadAsync(CopyFixture("Dependency"));
        var moved = Path.Combine(_root, "Moved");
        Directory.Move(loaded.ProjectPath, moved);

        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => LoadAsync(moved));

        Assert.Equal(ProjectConflictKind.DuplicateAppId, refused.Kind);
        Assert.Equal([loaded.ProjectPath], refused.LoadedProjectPaths);
        Assert.Contains(
            $"{loaded.ProjectPath}, which is loaded already. No app.json can be found there any more",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("renamed or moved", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith($"restart the server to load the project from {moved}.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Change the id", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The empty app ID is what the compiler reads when app.json has no id. It identifies nothing.</summary>
    [Fact]
    public async Task ProjectsWithoutAnAppId_AreNotDuplicates()
    {
        string[] projects = [CopyFixture("MinimalProject"), CopyFixture("AppJsonOptionsProject")];
        foreach (var project in projects)
            TestAnalyzers.SetAppJson(project, "id", $"\"{Guid.Empty}\"");

        var first = await LoadAsync(projects[0]);
        var second = await LoadAsync(projects[1]);

        Assert.Equal([first.ProjectId, second.ProjectId], first.Workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>
    /// The gate of <see cref="AlProjectWorkspace.GetCompilationAsync"/> covers the loaded projects that a
    /// project depends on: the compiler loads their packages with it, and not later, when another project
    /// can have pointed the shared loader at its own cache. The dependency finds its package here although
    /// its cache is gone by the time it is compiled itself.
    /// </summary>
    [AlCompilerFact]
    public async Task ACompilation_LoadsThePackagesOfTheLoadedDependenciesToo()
    {
        var middlePath = CopyFixture("DependencyPropagator");
        TestAnalyzers.SetAppJson(middlePath, "propagateDependencies", "false");
        await BuildPackageAsync(CopyFixture("Dependency"), middlePath);
        var middle = await LoadAsync(middlePath);
        var consumer = await LoadAsync(CreatePropagatorConsumer());
        AssertReferences(consumer, projects: [middle], symbols: []);

        await consumer.GetCompilationAsync(_cts.Token);
        Directory.Delete(Path.Combine(middlePath, ".alpackages"), recursive: true);

        Assert.Empty(await DiagnosticsAsync(middle));
    }

    /// <summary>
    /// The gate covers the second reference manager too. This pins a behavior of 30.x: a project with a project
    /// reference gets the symbols of its packages there from a second manager, which knows the loaded projects, and
    /// asking for load errors does not load that one. The lookup across modules in the load loop of
    /// <see cref="AlProjectWorkspace.GetCompilationAsync"/>, one per project, does. Without it, the second manager loads on first use,
    /// outside the gate, and finds the package that came back after the gate was released: AL0133 at (8,28) instead
    /// of AL0185. On 18.x the symbols come from the manager that the load errors load, so the test passes there
    /// without the lookup too.
    /// </summary>
    [AlCompilerFact]
    public async Task TheLookupInTheLoadLoop_LoadsTheSecondReferenceManagerInsideTheGate()
    {
        var dependencyPath = CopyFixture("Dependency");
        var consumerPath = await CreateConsumerOfAPackageThatUsesAsync(dependencyPath, UseTheTable);
        var package = Path.Combine(consumerPath, ".alpackages", "middle.app");
        var elsewhere = Path.Combine(_root, "middle.app");
        File.Move(package, elsewhere);

        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        AssertReferences(consumer, projects: [dependency], symbols: ["DependencyPropagator"]);
        var compilation = await consumer.GetCompilationAsync(_cts.Token);
        File.Move(elsewhere, package);

        Assert.Equal(
            [
                new("", 0, 0, "error", "AL1022"),
                new("DependencyUserCaller.al", 6, 25, "error", "AL0185"),
            ],
            ReportedDiagnostic.From(consumerPath, compilation.GetDiagnostics(_cts.Token)));
    }

    // --- One workspace ---------------------------------------------------------------------------

    [Fact]
    public async Task TwoSessions_ShareTheWorkspaceAndKeepTheirOwnProject()
    {
        var first = await LoadAsync(CopyFixture("MinimalProject"));
        var second = await LoadAsync(CopyFixture("AppJsonOptionsProject"));

        Assert.Same(first.Workspace, second.Workspace);
        Assert.NotEqual(first.ProjectId, second.ProjectId);
        Assert.Equal([first.ProjectId, second.ProjectId], first.Workspace.CurrentSolution.ProjectIds);
        Assert.Equal("TestFixture", first.GetProject().Name);
        Assert.Equal("AppJsonOptions", second.GetProject().Name);
        Assert.Null(first.GetDocument(second.FilePathToDocumentId.Keys.First()));
    }

    [Fact]
    public async Task DisposingASession_LeavesTheOtherProjectsUsable()
    {
        var first = await LoadAsync(CopyFixture("MinimalProject"));
        var second = await LoadAsync(CopyFixture("AppJsonOptionsProject"));

        first.Dispose();

        await second.RefreshFromDiskAsync(_cts.Token);
        Assert.Equal([ImplicitWith, ObsoleteCall], await DiagnosticsAsync(second));
    }

    [Fact]
    public async Task DisposingTheManager_DisposesTheWorkspaceAndRefusesFurtherLoads()
    {
        var project = CopyFixture("MinimalProject");
        var workspace = (await LoadAsync(project)).Workspace;

        _sessions.Dispose();

        Assert.Empty(workspace.CurrentSolution.ProjectIds);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => LoadAsync(project));
    }

    [Fact]
    public async Task ConcurrentLoads_OfDifferentProjectsAllSucceed()
    {
        string[] fixtures = ["MinimalProject", "AppJsonOptionsProject", "FixAllProject", "PragmaProject", "ApplyFixProject"];
        var projects = fixtures.Select(CopyFixture).ToArray();

        var sessions = await Task.WhenAll(projects.Select(p => Task.Run(() => LoadAsync(p))));

        Assert.Equal(projects, sessions.Select(s => s.ProjectPath));
        Assert.Equal(projects.Length, sessions[0].Workspace.CurrentSolution.ProjectIds.Count);
        foreach (var session in sessions)
            Assert.Equal(ProjectLoader.EnumerateAlFiles(session.ProjectPath).Length, session.GetProject().DocumentIds.Count);
    }

    [Fact]
    public async Task ConcurrentLoads_OfTheSameProjectAddItOnce()
    {
        var project = CopyFixture("AppJsonOptionsProject");

        var sessions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => LoadAsync(project))));

        Assert.All(sessions, session => Assert.Same(sessions[0], session));
        Assert.Equal([sessions[0].ProjectId], sessions[0].Workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>The fix tools pass <c>projectPath</c> as the caller wrote it.</summary>
    [Fact]
    public async Task ATrailingSeparator_IsTheSameProject()
    {
        var project = CopyFixture("AppJsonOptionsProject");

        var session = await LoadAsync(project + Path.DirectorySeparatorChar);

        Assert.Equal(project, session.ProjectPath);
        Assert.Same(session, await LoadAsync(project));
        Assert.Same(session, await LoadAsync(project + Path.AltDirectorySeparatorChar));
        Assert.Equal([session.ProjectId], session.Workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>A refusal of the second folder, for its app ID, would show that it was taken for another project.</summary>
    [CaseSensitivityFact(caseSensitive: false)]
    public async Task AnotherCasing_IsTheSameProjectWhereTheFileSystemIgnoresCase()
    {
        var project = CopyFixture("AppJsonOptionsProject");

        var session = await LoadAsync(project);

        Assert.Same(session, await LoadAsync(project.ToUpperInvariant()));
        Assert.Equal([session.ProjectId], session.Workspace.CurrentSolution.ProjectIds);
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task AnotherCasing_IsAnotherProjectWhereTheFileSystemIsCaseSensitive()
    {
        var parent = Path.GetDirectoryName(CopyFixture("MinimalProject"))!;
        string lower = Path.Combine(parent, "app"), upper = Path.Combine(parent, "APP");
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath("MinimalProject"), lower);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath("AppJsonOptionsProject"), upper);

        var first = await LoadAsync(lower);
        var second = await LoadAsync(upper);

        Assert.Equal("TestFixture", first.GetProject().Name);
        Assert.Equal("AppJsonOptions", second.GetProject().Name);
        Assert.Equal([first.ProjectId, second.ProjectId], first.Workspace.CurrentSolution.ProjectIds);
    }

    /// <summary>
    /// The compiler has one symbol loader per workspace and points it at one project's package cache at a
    /// time. Without <see cref="AlProjectWorkspace.GetCompilationAsync"/>'s gate, about half of these
    /// rounds had a project that missed its dependency (AL1022) because another one was loading.
    /// </summary>
    [AlCompilerFact]
    public async Task ConcurrentCompilations_EachFindTheDependencyInTheirOwnPackageCache()
    {
        var consumers = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var dependency = CopyFixture("Dependency");
            var id = $"\"{Guid.NewGuid()}\"";
            TestAnalyzers.SetAppJson(dependency, "id", id);
            TestAnalyzers.SetAppJson(dependency, "name", $"\"Dependency {i}\"");

            var consumer = CopyFixture("DependencyConsumer");
            TestAnalyzers.SetAppJson(consumer, "id", $"\"{Guid.NewGuid()}\"");
            TestAnalyzers.SetAppJson(consumer, "dependencies",
                $$"""[{ "id": {{id}}, "name": "Dependency {{i}}", "publisher": "ALCops", "version": "1.0.0.0" }]""");
            await BuildPackageAsync(dependency, consumer);
            consumers.Add(consumer);
        }

        for (var round = 0; round < 20; round++)
        {
            using var manager = new ProjectSessionManager(new ProjectLoader());
            var sessions = await Task.WhenAll(consumers.Select(c => manager.GetOrLoadProjectAsync(c, _cts.Token)));

            var diagnostics = await Task.WhenAll(sessions.Select(s => Task.Run(() => DiagnosticsAsync(s))));

            Assert.All(diagnostics, Assert.Empty);
        }
    }

    // --- Packages shared between projects (F13, #123) --------------------------------------------
    //
    // The tests named Today_* assert a gap with al compile, or with almcp where the message says so, so they
    // pass while it exists. Each message states the outcome that replaces the assertion once the gap is closed.
    // Most are the sharing of #123: the compiler's one symbol loader keeps what it found for a reference,
    // whichever project asked first. The one of a propagating dependency without packages comes from the
    // project reference instead, and the options of #123 do not close it (F13).

    /// <summary>
    /// A project without downloaded packages takes the propagated dependencies away from a complete
    /// project that loads after it: the loader keeps the empty list it found for the same reference.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_AProjectWithoutPackagesHidesThePropagatedDependenciesOfALaterOne()
    {
        var dependency = CopyFixture("Dependency");
        var propagator = CopyFixture("DependencyPropagator");
        await BuildPackageAsync(dependency, propagator);
        var complete = CreatePropagatorConsumer();
        await BuildPackageAsync(dependency, complete);
        await BuildPackageAsync(propagator, complete, "propagator.app");
        var withoutPackages = CreatePropagatorConsumer();
        await AssertAloneAgreesAsync(complete, []);

        Assert.NotEmpty(await DiagnosticsAsync(await LoadAsync(withoutPackages)));

        AssertGap(
            today: s_withoutThePropagatedDependency,
            await DiagnosticsAsync(await LoadAsync(complete)),
            parity: "no diagnostic, because the package cache of the project is complete.");
    }

    /// <summary>
    /// Two projects ask for the same minimum version and hold different ones. The project that loads
    /// second gets the first one's package, although its own cache has the package too.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_AProjectGetsThePackageVersionOfAnEarlierOne()
    {
        var dependency = CopyFixture("Dependency");
        var newerDependency = CopyFixture("Dependency");
        TestAnalyzers.SetAppJson(newerDependency, "version", "\"2.0.0.0\"");
        await ReplaceInFileAsync(newerDependency, "DependencyMgt.al", "GetDescription", "GetNewDescription");
        var withNewer = await CreateConsumerOfTheNewerVersionAsync(newerDependency);
        var withOlder = await CreateConsumerOfTheNewerVersionAsync(dependency);
        await AssertAloneAgreesAsync(withNewer, []);
        await AssertAloneAgreesAsync(withOlder, [ProcedureOfTheNewerVersion]);

        Assert.Empty(await DiagnosticsAsync(await LoadAsync(withNewer)));

        AssertGap(
            today: [],
            await DiagnosticsAsync(await LoadAsync(withOlder)),
            parity: $"[{ProcedureOfTheNewerVersion}], because version 1.0 in the project's own package cache lacks the procedure.");
    }

    /// <summary>
    /// A loaded dependency propagates its dependencies and has no packages. What it cannot find is then missing in the
    /// consumer too, although the consumer has that package in its own cache: the compiler looks up a package that a
    /// referenced project propagates, with the same or a higher minimum version, in the cache of that project, and does
    /// not fall back to the consumer's own. So here the order of the loads does not matter. It is not the sharing of
    /// #123, and its options do not close it (F13). <c>al compile</c> of the consumer is clean. The list is the same on
    /// 18.x and 30.x, and almcp 30.0.47 has the same errors (with AL1045 for the missing folder).
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Today_APropagatingDependencyWithoutPackages_HidesThePackageOfTheConsumer(bool dependencyFirst)
    {
        var (dependencyPath, consumerPath) = await CreateDependencyWithoutPackagesAsync(propagateDependencies: true);

        var first = await LoadAsync(dependencyFirst ? dependencyPath : consumerPath);
        var second = await LoadAsync(dependencyFirst ? consumerPath : dependencyPath);
        var (dependency, consumer) = dependencyFirst ? (first, second) : (second, first);

        AssertReferences(consumer, projects: [dependency], symbols: ["Dependency"]);
        AssertGap(
            today:
            [
                new("", 0, 0, "error", "AL1021"),
                new("ConsumerMgt.al", 5, 26, "error", "AL0185"),
                new("ConsumerMgt.al", 6, 24, "error", "AL0185"),
                new("ConsumerTableExt.al", 1, 51, "error", "AL0247"),
                new("DependencyUserCaller.al", 5, 26, "error", "AL0185"),
            ],
            await DiagnosticsAsync(consumer),
            parity: "no diagnostic, because the package cache of the consumer is complete.",
            issue: "F13");

        // The failure of the dependency also counts as the consumer's own, without a project name.
        const string Failure = "AL1021: The package cache path has not been specified.";
        Assert.Equal(
            [Failure, $"{Failure} (in DependencyPropagator, {dependencyPath})"],
            consumer.Workspace.GetLoadFailures(consumer.ProjectId));
    }

    /// <summary>
    /// The control for the test above: without propagation the consumer keeps its package. Packages load in the order
    /// in which the projects were added (<see cref="AlProjectWorkspace.GetCompilationAsync"/>), so the package of a
    /// consumer that was added first is in the shared loader when the dependency looks for it (#142). almcp 30.0.47,
    /// which compiles in that order, is clean too.
    /// </summary>
    [AlCompilerFact]
    public async Task ADependencyWithoutPackagesThatIsAddedAfterItsConsumer_GetsThePackageOfTheConsumer()
    {
        var (dependencyPath, consumerPath) = await CreateDependencyWithoutPackagesAsync(propagateDependencies: false);

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(dependencyPath);

        AssertReferences(consumer, projects: [dependency], symbols: ["Dependency"]);
        Assert.Empty(await DiagnosticsAsync(consumer));
        Assert.Empty(consumer.Workspace.GetLoadFailures(consumer.ProjectId));
        Assert.Empty(await DiagnosticsAsync(dependency));
    }

    /// <summary>
    /// The other order: a dependency that was added first looks for its packages before the shared loader has those of
    /// the consumer, and keeps what it did not find. So the consumer passes a table that the dependency does not know.
    /// The project that is asked for first makes no difference. This is what almcp 30.0.47 reports in this order, so it
    /// is a gap with <c>al compile</c> only.
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Today_ADependencyWithoutPackagesThatIsAddedBeforeItsConsumer_MissesThePackageOfTheConsumer(bool askDependencyFirst)
    {
        var (dependencyPath, consumerPath) = await CreateDependencyWithoutPackagesAsync(propagateDependencies: false);

        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        await (askDependencyFirst ? dependency : consumer).GetCompilationAsync(_cts.Token);

        AssertReferences(consumer, projects: [dependency], symbols: ["Dependency"]);
        Assert.Equal(s_dependencyWithoutPackages, await DiagnosticsAsync(dependency));
        AssertGap(
            today: [TableOfThePackage],
            await DiagnosticsAsync(consumer),
            parity: "no diagnostic, because the package cache of the consumer is complete. But almcp 30.x reports this " +
                "AL0133 too in this load order, which is the order it compiles in, and the tool does the same (D30).",
            issue: "F13");
    }

    /// <summary>
    /// What is left of the difference with almcp 30.0.47, which compiles all loaded projects and so always starts with
    /// the consumer here. The tool compiles the project it is asked for and the ones that project depends on, and a
    /// dependency does not know its consumers.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_ADependencyWithoutPackagesThatIsAskedForBeforeItsConsumer_MissesThePackageOfTheConsumer()
    {
        var (dependencyPath, consumerPath) = await CreateDependencyWithoutPackagesAsync(propagateDependencies: false);

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(dependencyPath);

        Assert.Equal(s_dependencyWithoutPackages, await DiagnosticsAsync(dependency));
        AssertGap(
            today: [TableOfThePackage],
            await DiagnosticsAsync(consumer),
            parity: "no diagnostic, because the package cache of the consumer is complete, and as in almcp 30.x.",
            issue: "F13");
    }

    /// <summary>
    /// The order holds for all projects that load together, not only for the one that is asked for: here the two that
    /// the consumer depends on, of which the middle one has packages and the last one has none.
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChain_LoadsThePackagesInTheOrderInWhichTheProjectsWereAdded(bool middleFirst)
    {
        var (lastPath, middlePath) = await CreateDependencyWithoutPackagesAsync(propagateDependencies: false);
        var consumerPath = await CreateConsumerWithoutPackagesAsync(
            DependencyOn("00000000-0000-0000-0000-000000000007", "DependencyConsumer"));

        var first = await LoadAsync(middleFirst ? middlePath : lastPath);
        var second = await LoadAsync(middleFirst ? lastPath : middlePath);
        var middle = middleFirst ? first : second;
        var consumer = await LoadAsync(consumerPath);

        AssertReferences(consumer, projects: [middle], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
        Assert.Equal(middleFirst ? [] : [TableOfThePackage], await DiagnosticsAsync(middle));
    }

    /// <summary>
    /// A project loads completely before the next one. The middle project has a project reference and lacks a package
    /// that its later consumer has, so it does not find it, and the consumer passes an object that it does not know. On
    /// 30.x the middle project has a second reference manager, which loads packages too. When that one loaded after the
    /// packages of the consumer, it found them in the shared loader, and both projects looked clean. almcp 30.0.47
    /// reports the same as here, with AL1045 for the missing folder. On 18.x the test passes either way, because there is
    /// only one manager.
    /// </summary>
    [AlCompilerFact]
    public async Task AChain_AMiddleProjectWithoutAPackageDoesNotGetItFromALaterConsumer()
    {
        const string MiddleId = "00000000-0000-0000-0000-0000000000f3";
        const string OtherId = "00000000-0000-0000-0000-0000000000f4";
        var onOther = DependencyOn(OtherId, "Other");
        var otherPath = await CreateAppAsync(OtherId, "Other", "OtherMgt.al", "codeunit 50600 \"Other Mgt.\" { }");
        var middlePath = await CreateAppAsync(MiddleId, "Middle", "MiddleMgt.al", """
            codeunit 50610 "Middle Mgt."
            {
                procedure Use(var OtherMgt: Codeunit "Other Mgt.")
                begin
                end;
            }
            """, DependencyOn("00000000-0000-0000-0000-000000000006", "Dependency"), onOther);
        var consumerPath = await CreateAppAsync(Guid.NewGuid().ToString(), "Last Consumer", "LastConsumer.al", """
            codeunit 50620 "Last Consumer"
            {
                procedure Call()
                var
                    OtherMgt: Codeunit "Other Mgt.";
                    MiddleMgt: Codeunit "Middle Mgt.";
                begin
                    MiddleMgt.Use(OtherMgt);
                end;
            }
            """, DependencyOn(MiddleId, "Middle"), onOther);
        await BuildPackageAsync(otherPath, consumerPath, "other.app");

        var dependency = await LoadAsync(CopyFixture("Dependency"));
        var middle = await LoadAsync(middlePath);
        var consumer = await LoadAsync(consumerPath);

        AssertReferences(middle, projects: [dependency], symbols: ["Other"]);
        AssertReferences(consumer, projects: [middle], symbols: ["Other"]);
        var ofTheConsumer = await DiagnosticsAsync(consumer);
        var ofTheMiddle = await DiagnosticsAsync(middle);
        Assert.Equal([new("LastConsumer.al", 8, 23, "error", "AL0133")], ofTheConsumer);
        Assert.Equal([new("", 0, 0, "error", "AL1021"), new("MiddleMgt.al", 3, 33, "error", "AL0185")], ofTheMiddle);
    }

    /// <summary>
    /// A consumer without packages does not take the propagated dependencies away from a complete dependency that was
    /// added before it, also when the consumer is asked for first: the dependency loads first, as in almcp.
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConsumerWithoutPackages_LeavesAnEarlierDependencyItsPackages(bool askDependencyFirst)
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithoutPackagesOfACompleteProjectAsync();

        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        await (askDependencyFirst ? dependency : consumer).GetCompilationAsync(_cts.Token);

        AssertReferences(consumer, projects: [dependency], symbols: ["DependencyPropagator"]);
        Assert.Empty(await DiagnosticsAsync(dependency));
        Assert.Empty(dependency.Workspace.GetLoadFailures(dependency.ProjectId));
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// A reload keeps the place of the dependency in the order, also when it comes before the first compilation. In the
    /// solution of the compiler the reloaded project becomes the last one. almcp never reads app.json again (F15), so its
    /// order does not change either.
    /// </summary>
    [AlCompilerFact]
    public async Task AReloadedDependency_KeepsItsPlaceBeforeAConsumerWithoutPackages()
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithoutPackagesOfACompleteProjectAsync();
        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);

        TestAnalyzers.SetAppJson(dependencyPath, "description", "\"Edited before the first compilation\"");
        await LoadAsync(consumerPath);
        await consumer.GetCompilationAsync(_cts.Token);

        Assert.Equal([consumer.ProjectId, dependency.ProjectId], consumer.Workspace.CurrentSolution.ProjectIds);
        Assert.Empty(await DiagnosticsAsync(dependency));
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The other order is the sharing of <see cref="Today_AProjectWithoutPackagesHidesThePropagatedDependenciesOfALaterOne"/>,
    /// between two projects of which one depends on the other. almcp 30.0.47 reports the same, with AL1045 for the
    /// missing folder of the consumer.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_AConsumerWithoutPackages_HidesThePropagatedDependenciesOfALaterDependency()
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithoutPackagesOfACompleteProjectAsync();

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(dependencyPath);
        await consumer.GetCompilationAsync(_cts.Token);

        AssertGap(
            today: s_withoutThePropagatedDependency,
            await DiagnosticsAsync(dependency),
            parity: "no diagnostic, because the package cache of the project is complete. But almcp 30.x reports these " +
                "errors too in this load order, which is the order it compiles in, and the tool does the same (D30).");
        Assert.Equal([new("", 0, 0, "error", "AL1021")], await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The same load order, but the dependency is asked for first, so it loads before the consumer and agrees with
    /// <c>al compile</c>. almcp 30.0.47 starts with the consumer here too, because it compiles all loaded projects.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_AConsumerWithoutPackages_LeavesALaterDependencyThatIsAskedForFirstItsPackages()
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithoutPackagesOfACompleteProjectAsync();

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(dependencyPath);

        AssertGap(
            today: [],
            await DiagnosticsAsync(dependency),
            parity: $"[{string.Join("; ", s_withoutThePropagatedDependency.AsEnumerable())}] for almcp 30.x, which compiles " +
                "the consumer first in this load order. The tool agrees with al compile, which reports nothing.",
            issue: "F13");
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The dependency calls a procedure that only the version in its own cache has, and the cache of the consumer has
    /// an older one. The dependency was added first, so it gets its own version, whichever project is asked for first.
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConsumerWithAnOlderPackage_LeavesAnEarlierDependencyItsVersion(bool askDependencyFirst)
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithAnOlderPackageAsync();

        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        await (askDependencyFirst ? dependency : consumer).GetCompilationAsync(_cts.Token);

        AssertReferences(consumer, projects: [dependency], symbols: ["Dependency"]);
        Assert.Empty(await DiagnosticsAsync(dependency));
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The other order is the sharing of <see cref="Today_AProjectGetsThePackageVersionOfAnEarlierOne"/>, between two
    /// projects of which one depends on the other: the dependency gets the older version of the consumer.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_AConsumerWithAnOlderPackage_GivesALaterDependencyItsVersion()
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithAnOlderPackageAsync();

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(dependencyPath);
        await consumer.GetCompilationAsync(_cts.Token);

        AssertGap(
            today: [ProcedureOfTheNewerVersion],
            await DiagnosticsAsync(dependency),
            parity: "no diagnostic, because the project's own package cache has the version with the procedure. But almcp " +
                "30.x reports this AL0132 too in this load order, which is the order it compiles in, and the tool does the same (D30).");
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The same load order, but the dependency is asked for first, so it gets its own version and agrees with
    /// <c>al compile</c>. almcp 30.0.47 starts with the consumer here too, because it compiles all loaded projects.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_AConsumerWithAnOlderPackage_LeavesALaterDependencyThatIsAskedForFirstItsVersion()
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithAnOlderPackageAsync();

        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(dependencyPath);

        AssertGap(
            today: [],
            await DiagnosticsAsync(dependency),
            parity: $"[{ProcedureOfTheNewerVersion}] for almcp 30.x, which compiles the consumer first in this load order. " +
                "The tool agrees with al compile, which reports nothing.",
            issue: "F13");
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// A consumer that was compiled before the dependency was loaded keeps its package, and the dependency gets it too,
    /// with and without propagation, as almcp 30.0.47 does. So the outcome depends on which call came first.
    /// </summary>
    [AlCompilerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConsumerCompiledBeforeADependencyWithoutPackagesLoads_KeepsItsPackage(bool propagateDependencies)
    {
        var (dependencyPath, consumerPath) = await CreateDependencyWithoutPackagesAsync(propagateDependencies);

        var consumer = await LoadAsync(consumerPath);
        Assert.Empty(await DiagnosticsAsync(consumer));
        var dependency = await LoadAsync(dependencyPath);

        AssertReferences(consumer, projects: [dependency], symbols: ["Dependency"]);
        Assert.Empty(await DiagnosticsAsync(consumer));
        Assert.Empty(await DiagnosticsAsync(dependency));
    }

    /// <summary>
    /// A reload after the first compilation keeps the place of the dependency too: new packages in its cache make the
    /// shared loader forget the old ones, and the dependency is the first to load them again.
    /// </summary>
    [AlCompilerFact]
    public async Task ADependencyReloadedForItsPackages_KeepsItsPlaceBeforeAConsumerWithAnOlderPackage()
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithAnOlderPackageAsync();
        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        Assert.Empty(await DiagnosticsAsync(consumer));

        ChangeTheStampOfThePackage(dependencyPath);
        await LoadAsync(consumerPath);
        await consumer.GetCompilationAsync(_cts.Token);

        Assert.Empty(await DiagnosticsAsync(dependency));
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>
    /// The order of the adds decides between projects that load together. A reload only loads the reloaded project and its
    /// consumers again, with what the shared loader holds by then. Here new packages in the cache of the consumer made it
    /// forget the version of the dependency, which did not load again, so it holds that of the consumer.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_ADependencyReloadedAfterThePackagesOfItsConsumer_GetsTheVersionOfTheConsumer()
    {
        var (dependencyPath, consumerPath) = await CreateConsumerWithAnOlderPackageAsync();
        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        Assert.Empty(await DiagnosticsAsync(consumer));
        ChangeTheStampOfThePackage(consumerPath);
        Assert.Empty(await DiagnosticsAsync(await LoadAsync(consumerPath)));
        Assert.Empty(await DiagnosticsAsync(dependency));

        TestAnalyzers.SetAppJson(dependencyPath, "description", "\"Edited after the packages of the consumer\"");

        AssertGap(
            today: [ProcedureOfTheNewerVersion],
            await DiagnosticsAsync(await LoadAsync(dependencyPath)),
            parity: "no diagnostic, because the project's own package cache has the version with the procedure. almcp 30.0.47 " +
                "reports nothing either when it loads the two in this order (measured), and by its source it never reads " +
                "app.json or a package again, so it should stay clean after these edits (F15, not measured).");
    }

    /// <summary>
    /// The reverse of <see cref="Today_ADependencyWithoutPackagesThatIsAddedBeforeItsConsumer_MissesThePackageOfTheConsumer"/>:
    /// a dependency that loads again after the consumer finds the package of the consumer in the shared loader.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_ADependencyWithoutPackagesThatIsReloaded_GetsThePackageOfTheConsumer()
    {
        var (dependencyPath, consumerPath) = await CreateDependencyWithoutPackagesAsync(propagateDependencies: false);
        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        Assert.Equal([TableOfThePackage], await DiagnosticsAsync(consumer));
        Assert.Equal(s_dependencyWithoutPackages, await DiagnosticsAsync(dependency));

        TestAnalyzers.SetAppJson(dependencyPath, "description", "\"Edited after the first compilation\"");

        Assert.Empty(await DiagnosticsAsync(await LoadAsync(consumerPath)));
        AssertGap(
            today: [],
            await DiagnosticsAsync(dependency),
            parity: $"[{string.Join("; ", s_dependencyWithoutPackages.AsEnumerable())}], because the project has no packages. " +
                $"almcp 30.0.47 reports these errors, and the [{TableOfThePackage}] of the consumer, when it loads the two in " +
                "this order (measured); that it keeps them after this edit follows from its source, which never reads " +
                "app.json again (F15, not measured).");
    }

    // --- Plumbing --------------------------------------------------------------------------------

    private static readonly ReportedDiagnostic ObsoleteCall = new("SuppressWarnings.al", 7, 26, "warning", "AL0432");
    private const string LoadedPropagatorId = "00000000-0000-0000-0000-0000000000f1";
    private const string LoadedDependencyId = "00000000-0000-0000-0000-0000000000f2";
    private const string LoadedDependencyName = "Loaded Dependency";

    // The statements for CreateConsumerOfAPackageThatUsesAsync, and what each reports when it does not compile.
    private const string UseTheTable = "DependencyUser.Use(DependencyTable);";
    private const string CallTheNewProcedure = "DependencyTable.Description := DependencyUser.GetMgt().GetNewDescription();";
    private static readonly ReportedDiagnostic TableOfThePackage = new("DependencyUserCaller.al", 8, 28, "error", "AL0133");
    private static readonly ReportedDiagnostic ProcedureOfTheNewerVersion = new("ConsumerMgt.al", 8, 54, "error", "AL0132");
    private static readonly ReportedDiagnostic ProcedureThroughThePackage = new("DependencyUserCaller.al", 8, 64, "error", "AL0132");

    /// <summary>What <see cref="CreateDependencyUserAsync"/> reports when it does not find its package.</summary>
    private static readonly ReportedDiagnostic[] s_dependencyWithoutPackages =
    [
        new("", 0, 0, "error", "AL1021"),
        new("DependencyUser.al", 3, 40, "error", "AL0185"),
        new("DependencyUser.al", 7, 25, "error", "AL0185"),
        new("PropagatorMgt.al", 5, 24, "error", "AL0185"),
    ];

    /// <summary>What <see cref="CreatePropagatorConsumer"/> reports when it finds its package, but not what that propagates.</summary>
    private static readonly ReportedDiagnostic[] s_withoutThePropagatedDependency =
    [
        new("ConsumerMgt.al", 5, 26, "error", "AL0185"),
        new("ConsumerMgt.al", 6, 24, "error", "AL0185"),
        new("ConsumerTableExt.al", 1, 51, "error", "AL0247"),
    ];

    private static readonly ReportedDiagnostic ImplicitWith = new("Features.al", 7, 9, "warning", "AL0604");

    private string OutputPackage => Path.Combine(_root, "out.app");

    private string CopyFixture(string name)
    {
        var destination = Path.Combine(_root, Guid.NewGuid().ToString("N"), name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), destination);
        return destination;
    }

    private Task<ProjectSession> LoadAsync(string project) => _sessions.GetOrLoadProjectAsync(project, _cts.Token);

    private Task<ProjectSession> LoadOptionsProjectAsync(string property, string json)
    {
        var project = CopyFixture("AppJsonOptionsProject");
        TestAnalyzers.SetAppJson(project, property, json);
        return LoadAsync(project);
    }

    private async Task<IReadOnlyList<ReportedDiagnostic>> DiagnosticsAsync(ProjectSession session)
    {
        var compilation = await session.GetCompilationAsync(_cts.Token);
        return ReportedDiagnostic.From(session.ProjectPath, compilation.GetDiagnostics(_cts.Token));
    }

    private static void AssertReferences(ProjectSession session, ProjectSession[] projects, string[] symbols)
    {
        Assert.Equal(
            projects.Select(p => p.ProjectId),
            session.GetProject().ProjectReferences.Select(reference => reference.ProjectId));
        Assert.Equal(symbols, session.GetProject().SymbolReferences.Select(reference => reference.Name));
    }

    /// <summary>Of either side: the app.json of a loaded project is read again as well (F15).</summary>
    private static void AssertTellsWhichAppJsonToEdit(ProjectConflictException refused, string loaded)
    {
        Assert.Contains(Path.Combine(refused.ProjectPath, "app.json"), refused.Message, StringComparison.Ordinal);
        Assert.Contains($"or {loaded}", refused.Message, StringComparison.Ordinal);
    }

    private const int ManyDependencies = 30;

    /// <summary>
    /// A loaded consumer of <see cref="ManyDependencies"/> projects. All but the last are in the workspace without a
    /// synchronization, so that the load of the last one, which the caller does, replaces all references at once.
    /// </summary>
    private async Task<(ProjectSession Consumer, string LastDependency)> LoadConsumerAndAddDependenciesAsync()
    {
        var dependencies = Enumerable.Range(1, ManyDependencies)
            .Select(i => (Path: CopyFixture("Dependency"), Id: Guid.NewGuid().ToString(), Name: $"Dependency {i}"))
            .ToList();
        foreach (var (path, id, name) in dependencies)
        {
            TestAnalyzers.SetAppJson(path, "id", $"\"{id}\"");
            TestAnalyzers.SetAppJson(path, "name", $"\"{name}\"");
        }

        var consumerPath = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(
            consumerPath, "dependencies", $"[{string.Join(", ", dependencies.Select(d => DependencyOn(d.Id, d.Name)))}]");
        var consumer = await LoadAsync(consumerPath);
        foreach (var (path, _, _) in dependencies[..^1])
            await new ProjectLoader().LoadProjectAsync(consumer.Workspace, path, _cts.Token);

        return (consumer, dependencies[^1].Path);
    }

    private static string DependencyOn(string id, string name, string version = "1.0.0.0") =>
        $$"""{ "id": "{{id}}", "name": "{{name}}", "publisher": "ALCops", "version": "{{version}}" }""";

    /// <summary>
    /// The control of the gap tests: loaded on its own, the project reports what <c>al compile</c> reports,
    /// which is <paramref name="expected"/>. So a difference after that comes from the other project.
    /// </summary>
    private async Task AssertAloneAgreesAsync(string project, ReportedDiagnostic[] expected)
    {
        using var alone = new ProjectSessionManager(new ProjectLoader());

        Assert.Equal(expected, await AlCompiler.CompileAsync(project, OutputPackage, ct: _cts.Token));
        Assert.Equal(expected, await DiagnosticsAsync(await alone.GetOrLoadProjectAsync(project, _cts.Token)));
    }

    private static void AssertGap(
        ReportedDiagnostic[] today, IReadOnlyList<ReportedDiagnostic> tool, string parity, string issue = "#123") =>
        Assert.True(tool.SequenceEqual(today),
            $"Parity ({issue}): {parity} If the tool reports that now, the gap is closed: assert it, and drop " +
            "Today_ from the name.\n" +
            $"DevTools:         {LateAddedProjectSpikeTests.DevTools.FileVersion}\n" +
            $"The gap:          [{string.Join("; ", today.AsEnumerable())}]\n" +
            $"The tool reports: [{string.Join("; ", tool)}]");

    /// <summary>What a consumer reports for a package that uses a loaded project: nothing from 30.x on, the gap before.</summary>
    private static void AssertPackageGap(ReportedDiagnostic[] on18, IReadOnlyList<ReportedDiagnostic> tool)
    {
        if (LateAddedProjectSpikeTests.DevTools.FileMajorPart >= 30)
            Assert.Empty(tool);
        else
            AssertGap(today: on18, tool, parity: "no diagnostic, as on DevTools 30.x and for al compile.", issue: "F31");
    }

    /// <summary><c>DependencyPropagator</c> with an ID of its own, to load next to the package of the fixture.</summary>
    private string CreateLoadedPropagator()
    {
        var propagator = CopyFixture("DependencyPropagator");
        TestAnalyzers.SetAppJson(propagator, "id", $"\"{LoadedPropagatorId}\"");
        TestAnalyzers.SetAppJson(propagator, "name", "\"Loaded Propagator\"");
        return propagator;
    }

    private static void DependOnTheLoadedPropagator(string consumer) =>
        TestAnalyzers.SetAppJson(consumer, "dependencies",
            $"[{DependencyOn(LoadedPropagatorId, "Loaded Propagator")}, " +
            $"{DependencyOn("00000000-0000-0000-0000-000000000012", "DependencyPropagator")}]");

    /// <summary>
    /// A consumer that depends on <c>Dependency</c> and on a project that propagates a package, whose signature
    /// has the table of <c>Dependency</c>. The packages are in the cache of both.
    /// </summary>
    private async Task<(string Dependency, string Propagator, string Consumer)> CreatePropagatedPackageAsync(
        bool propagatorDeclaresTheDependency)
    {
        var onDependency = DependencyOn("00000000-0000-0000-0000-000000000006", "Dependency");
        var onPackage = DependencyOn("00000000-0000-0000-0000-000000000012", "DependencyPropagator");
        var dependency = CopyFixture("Dependency");
        var consumer = await CreateConsumerOfAPackageThatUsesAsync(dependency, UseTheTable);
        TestAnalyzers.SetAppJson(consumer, "dependencies", $"[{onDependency}, {DependencyOn(LoadedPropagatorId, "Loaded Propagator")}]");

        var propagator = CreateLoadedPropagator();
        TestAnalyzers.SetAppJson(propagator, "dependencies",
            propagatorDeclaresTheDependency ? $"[{onDependency}, {onPackage}]" : $"[{onPackage}]");
        await File.WriteAllTextAsync(
            Path.Combine(propagator, "PropagatorMgt.al"), "codeunit 50310 \"Loaded Propagator Mgt.\" { }", _cts.Token);
        TestAnalyzers.CopyDirectory(Path.Combine(consumer, ".alpackages"), Path.Combine(propagator, ".alpackages"));
        return (dependency, propagator, consumer);
    }

    private Task AddTheNewProcedureAsync(string dependency) =>
        ReplaceInFileAsync(dependency, "DependencyMgt.al", "}\n", """
                procedure GetNewDescription(): Text[100]
                begin
                end;
            }

            """);

    /// <summary>
    /// <c>DependencyConsumer</c> with only a dependency on <c>DependencyPropagator</c>, which propagates
    /// the one on <c>Dependency</c>.
    /// </summary>
    private string CreatePropagatorConsumer()
    {
        var consumer = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumer, "id", $"\"{Guid.NewGuid()}\"");
        TestAnalyzers.SetAppJson(consumer, "dependencies",
            """[{ "id": "00000000-0000-0000-0000-000000000012", "name": "DependencyPropagator", "publisher": "ALCops", "version": "1.0.0.0" }]""");
        return consumer;
    }

    /// <summary>
    /// <c>DependencyConsumer</c> with <paramref name="statement"/>, which calls a package that uses
    /// <paramref name="dependency"/> in its signatures. The packages of both are in the package cache.
    /// </summary>
    private async Task<string> CreateConsumerOfAPackageThatUsesAsync(
        string dependency, string statement, bool propagateDependencies = false)
    {
        var middle = await CreateDependencyUserAsync(propagateDependencies);
        var consumer = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumer, "dependencies",
            $"[{DependencyOn("00000000-0000-0000-0000-000000000006", "Dependency")}, " +
            $"{DependencyOn("00000000-0000-0000-0000-000000000012", "DependencyPropagator")}]");
        await File.WriteAllTextAsync(Path.Combine(consumer, "DependencyUserCaller.al"), $$"""
            codeunit 50102 "Dependency User Caller"
            {
                procedure Call()
                var
                    DependencyTable: Record "Dependency Table";
                    DependencyUser: Codeunit "Dependency User";
                begin
                    {{statement}}
                end;
            }
            """, _cts.Token);

        await BuildPackageAsync(dependency, middle);
        await BuildPackageAsync(dependency, consumer);
        await BuildPackageAsync(middle, consumer, "middle.app");
        return consumer;
    }

    /// <summary>
    /// A project without packages, and a consumer that depends on it and on <c>Dependency</c>, as the project does. The
    /// consumer's cache has the packages of both, so it compiles without errors on its own, as for <c>al compile</c>.
    /// </summary>
    private async Task<(string Dependency, string Consumer)> CreateDependencyWithoutPackagesAsync(bool propagateDependencies)
    {
        var consumer = await CreateConsumerOfAPackageThatUsesAsync(CopyFixture("Dependency"), UseTheTable, propagateDependencies);
        await AssertAloneAgreesAsync(consumer, []);
        return (await CreateDependencyUserAsync(propagateDependencies), consumer);
    }

    /// <summary>
    /// A project with a complete package cache that uses what <c>DependencyPropagator</c> propagates, and a consumer
    /// without packages that depends on both.
    /// </summary>
    private async Task<(string Dependency, string Consumer)> CreateConsumerWithoutPackagesOfACompleteProjectAsync()
    {
        var package = CopyFixture("Dependency");
        var propagator = CopyFixture("DependencyPropagator");
        await BuildPackageAsync(package, propagator);
        var complete = CreatePropagatorConsumer();
        NameTheLoadedDependency(complete);
        await BuildPackageAsync(package, complete);
        await BuildPackageAsync(propagator, complete, "propagator.app");
        await AssertAloneAgreesAsync(complete, []);

        return (complete, await CreateConsumerWithoutPackagesAsync(
            DependencyOn(LoadedDependencyId, LoadedDependencyName),
            DependencyOn("00000000-0000-0000-0000-000000000012", "DependencyPropagator")));
    }

    /// <summary>
    /// A project that needs version 2.0 of <c>Dependency</c> and has it, and a consumer that depends on both and has
    /// version 1.0. Both ask for version 1.0 or later.
    /// </summary>
    private async Task<(string Dependency, string Consumer)> CreateConsumerWithAnOlderPackageAsync()
    {
        var newer = CopyFixture("Dependency");
        TestAnalyzers.SetAppJson(newer, "version", "\"2.0.0.0\"");
        await ReplaceInFileAsync(newer, "DependencyMgt.al", "GetDescription", "GetNewDescription");
        var withNewer = await CreateConsumerOfTheNewerVersionAsync(newer);
        NameTheLoadedDependency(withNewer);
        await AssertAloneAgreesAsync(withNewer, []);

        var consumer = await CreateConsumerWithoutPackagesAsync(
            DependencyOn(LoadedDependencyId, LoadedDependencyName),
            DependencyOn("00000000-0000-0000-0000-000000000006", "Dependency"));
        await BuildPackageAsync(CopyFixture("Dependency"), consumer);
        return (withNewer, consumer);
    }

    private static void NameTheLoadedDependency(string project)
    {
        TestAnalyzers.SetAppJson(project, "id", $"\"{LoadedDependencyId}\"");
        TestAnalyzers.SetAppJson(project, "name", $"\"{LoadedDependencyName}\"");
    }

    /// <summary>A project with <paramref name="dependencies"/> that uses none of them, so it only reports what it cannot load.</summary>
    private Task<string> CreateConsumerWithoutPackagesAsync(params string[] dependencies) =>
        CreateAppAsync(
            Guid.NewGuid().ToString(), "Last Consumer", "LastConsumer.al", "codeunit 50400 \"Last Consumer\" { }", dependencies);

    /// <summary>A project with one file and without packages.</summary>
    private async Task<string> CreateAppAsync(string id, string name, string file, string text, params string[] dependencies)
    {
        var app = CopyFixture("DependencyConsumer");
        foreach (var existing in ProjectLoader.EnumerateAlFiles(app))
            File.Delete(existing);

        TestAnalyzers.SetAppJson(app, "id", $"\"{id}\"");
        TestAnalyzers.SetAppJson(app, "name", $"\"{name}\"");
        TestAnalyzers.SetAppJson(app, "dependencies", $"[{string.Join(", ", dependencies)}]");
        await File.WriteAllTextAsync(Path.Combine(app, file), text, _cts.Token);
        return app;
    }

    /// <summary><c>DependencyPropagator</c> with the types of <c>Dependency</c> in its signatures, and without packages.</summary>
    private async Task<string> CreateDependencyUserAsync(bool propagateDependencies)
    {
        var user = CopyFixture("DependencyPropagator");
        TestAnalyzers.SetAppJson(user, "propagateDependencies", propagateDependencies ? "true" : "false");
        await File.WriteAllTextAsync(Path.Combine(user, "DependencyUser.al"), """
            codeunit 50301 "Dependency User"
            {
                procedure Use(var DependencyTable: Record "Dependency Table")
                begin
                end;

                procedure GetMgt(): Codeunit "Dependency Mgt."
                begin
                end;
            }
            """, _cts.Token);

        return user;
    }

    /// <summary>
    /// <c>DependencyConsumer</c>, which asks for version 1.0 or later, with a call to a procedure that only
    /// version 2.0 has, and <paramref name="dependency"/> in its package cache.
    /// </summary>
    private async Task<string> CreateConsumerOfTheNewerVersionAsync(string dependency)
    {
        var consumer = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumer, "id", $"\"{Guid.NewGuid()}\"");
        await ReplaceInFileAsync(consumer, "ConsumerMgt.al", "GetDescription", "GetNewDescription");
        await BuildPackageAsync(dependency, consumer);
        return consumer;
    }

    private async Task ReplaceInFileAsync(string project, string file, string oldText, string newText)
    {
        var path = Path.Combine(project, file);
        var text = await File.ReadAllTextAsync(path, _cts.Token);
        Assert.Contains(oldText, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, text.Replace(oldText, newText, StringComparison.Ordinal), _cts.Token);
    }

    /// <summary>Enough for a reload that makes the shared loader forget the package: packages are compared by stamp.</summary>
    private static void ChangeTheStampOfThePackage(string project) =>
        File.SetLastWriteTimeUtc(Path.Combine(project, ".alpackages", "dependency.app"), DateTime.UtcNow.AddMinutes(1));

    /// <summary>Compiles <paramref name="dependency"/> into the package cache of <paramref name="consumer"/>.</summary>
    private async Task BuildPackageAsync(string dependency, string consumer, string packageName = "dependency.app")
    {
        var package = Path.Combine(consumer, ".alpackages", packageName);
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        Assert.Empty(await AlCompiler.CompileAsync(dependency, package, ct: _cts.Token));
        Assert.True(File.Exists(package), $"alc did not write {package}.");
    }

    internal static string CreateProbingFolder(string project)
    {
        var folder = Path.Combine(project, "probing");
        Directory.CreateDirectory(folder);
        var assembly = typeof(ProbedType).Assembly.Location;
        File.Copy(assembly, Path.Combine(folder, Path.GetFileName(assembly)));
        return folder;
    }

    internal static void WriteSettings(string project, string json)
    {
        Directory.CreateDirectory(Path.Combine(project, ".vscode"));
        File.WriteAllText(Path.Combine(project, ".vscode", "settings.json"), json);
    }
}

/// <summary>
/// Runs only where both the volume of the test projects and <see cref="ProjectScope.PathComparer"/> do, or do
/// not, tell two casings of a path apart. The comparer follows the operating system, so they can differ: on a
/// case-sensitive macOS volume, for example.
/// </summary>
internal class CaseSensitivityFactAttribute : FactAttribute
{
    private static readonly bool IsCaseSensitive = Probe();

    public CaseSensitivityFactAttribute(bool caseSensitive)
    {
        if (caseSensitive != IsCaseSensitive)
            Skip = $"The file system {(IsCaseSensitive ? "is case-sensitive" : "ignores case")} here.";
        else if (caseSensitive == ProjectScope.PathComparer.Equals("a", "A"))
            Skip = $"ProjectScope.PathComparer {(caseSensitive ? "ignores case" : "is case-sensitive")} here, unlike the file system.";
    }

    private static bool Probe()
    {
        var folder = Directory.CreateTempSubdirectory("alcops-casing-");
        try
        {
            return !Directory.Exists(folder.FullName.ToUpperInvariant());
        }
        finally
        {
            folder.Delete();
        }
    }
}
