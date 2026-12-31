using System.Text.Json;
using ALCops.Mcp.Services;
using ALCops.Mcp.Tests.Spikes;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;
using Xunit;
using ProjectLoader = ALCops.Mcp.Services.ProjectLoader;

namespace ALCops.Mcp.Tests;

/// <summary>The .NET type that the fixture <c>DotNetProject</c> declares; the test puts this assembly on its probing path.</summary>
public static class ProbedType
{
    public static int GetValue() => 1;
}

/// <summary>
/// The one workspace for all projects (D12): what app.json declares reaches the project, and the projects
/// in it do not get in each other's way. The comparison with <c>al compile</c> is in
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
    /// The provider's grant, seen from the consumer. The consumer references the provider's project here,
    /// so what lets it through is the grant on the loaded project and not one in a package. The tool
    /// itself does not make project references yet (WP04.3), so the test does.
    /// </summary>
    [Fact]
    public async Task InternalsVisibleTo_GivesAnotherLoadedProjectAccess()
    {
        var provider = await LoadAsync(CopyFixture("InternalsProvider"));
        var consumer = await LoadAsync(CopyFixture("InternalsConsumer"));
        Assert.Equal("InternalsConsumer", Assert.Single(provider.GetProject().InternalsVisibleToModules).Name);
        ReferenceProject(consumer, provider);

        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>The control for the test above: without the grant the same call is an access error.</summary>
    [Fact]
    public async Task WithoutInternalsVisibleTo_TheCallIsAnAccessError()
    {
        var providerPath = CopyFixture("InternalsProvider");
        TestAnalyzers.SetAppJson(providerPath, "internalsVisibleTo", "[]");
        var provider = await LoadAsync(providerPath);
        var consumer = await LoadAsync(CopyFixture("InternalsConsumer"));
        ReferenceProject(consumer, provider);

        Assert.Equal([new("InternalCaller.al", 7, 26, "error", "AL0161")], await DiagnosticsAsync(consumer));
    }

    /// <summary>The way the tool resolves it today: the provider is a package in the consumer's cache.</summary>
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
        WriteSettings(configured, $$"""{ "al.assemblyProbingPaths": "{{probing.Replace('\\', '/')}}" }""");
        DependencySymbolsSpikeTests.AssertAgrees(
            await AlCompiler.CompileAsync(configured, OutputPackage, assemblyProbingPath: probing, ct: _cts.Token),
            await DiagnosticsAsync(await LoadAsync(configured)),
            "with a probing path");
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

    // --- Plumbing --------------------------------------------------------------------------------

    private static readonly ReportedDiagnostic ObsoleteCall = new("SuppressWarnings.al", 7, 26, "warning", "AL0432");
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

    /// <summary>Replaces the symbol references of <paramref name="consumer"/> by a reference to the loaded project.</summary>
    private static void ReferenceProject(ProjectSession consumer, ProjectSession provider)
    {
        var solution = consumer.Workspace.CurrentSolution
            .WithProjectSymbolReferences(consumer.ProjectId, [])
            .AddProjectReference(consumer.ProjectId, new ProjectReference(provider.ProjectId, provider.GetProject().FilePath));
        Assert.True(consumer.Workspace.TryApplyChanges(solution));
    }

    /// <summary>Compiles <paramref name="dependency"/> into the package cache of <paramref name="consumer"/>.</summary>
    private async Task BuildPackageAsync(string dependency, string consumer)
    {
        var package = Path.Combine(consumer, ".alpackages", "dependency.app");
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        Assert.Empty(await AlCompiler.CompileAsync(dependency, package, ct: _cts.Token));
        Assert.True(File.Exists(package), $"alc did not write {package}.");
    }

    private static string CreateProbingFolder(string project)
    {
        var folder = Path.Combine(project, "probing");
        Directory.CreateDirectory(folder);
        var assembly = typeof(ProbedType).Assembly.Location;
        File.Copy(assembly, Path.Combine(folder, Path.GetFileName(assembly)));
        return folder;
    }

    private static void WriteSettings(string project, string json)
    {
        Directory.CreateDirectory(Path.Combine(project, ".vscode"));
        File.WriteAllText(Path.Combine(project, ".vscode", "settings.json"), json);
    }
}
