using System.Text.Json;
using ALCops.Engine.Services;
using ALCops.Mcp.Tests.Spikes;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Xunit;
using ProjectLoader = ALCops.Engine.Services.ProjectLoader;

namespace ALCops.Mcp.Tests.Parity;

/// <summary>
/// Build parity (D12): on every parity fixture (D28), the tool's own compilation with the analyzers and the ruleset
/// reports what <c>al compile</c> reports with the same ones: the same diagnostics at the same positions with the same
/// severity, informational ones included. CI runs these tests against every supported DevTools version.
///
/// <para>The option tests of <see cref="DependencySymbolsSpikeTests"/> compare the options of app.json that make a
/// compilation fail. They cannot be compared with analyzers: <c>alc</c> does not run the analyzers after an error in the
/// code.</para>
/// </summary>
public sealed class ParityTests : IDisposable
{
    private const string Ruleset = "custom.ruleset.json";

    /// <summary>
    /// Microsoft's cops of the DevTools under test and the ALCops cops, as full paths, which both sides accept.
    /// AppSourceCop is not one of them: it needs an AppSourceCop.json.
    /// </summary>
    private static readonly string[] Analyzers =
    [
        .. new[] { "CodeCop", "UICop", "PerTenantExtensionCop" }
            .Select(cop => Path.Combine(AlMcpFixture.BcToolsPath ?? "", $"Microsoft.Dynamics.Nav.{cop}.dll")),
        .. TestAnalyzers.CopDllPaths,
    ];

    /// <summary>
    /// What the cops reference. They go first: <c>alc</c> looks among the analyzers it has loaded so far, and when CodeCop
    /// comes before them it reports AL1003 and no result of any analyzer.
    /// </summary>
    private static readonly string[] AnalyzerDependencies =
    [
        .. new[] { "Microsoft.Dynamics.Nav.Analyzers.Common.dll", "ALCops.Common.dll" }
            .Select(name => Path.Combine(AppContext.BaseDirectory, name)),
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-parity-{Guid.NewGuid():N}");
    private readonly ProjectSessionManager _sessions = new(new ProjectLoader());
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromMinutes(5));

    public void Dispose()
    {
        _cts.Dispose();
        _sessions.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    public enum LoadDependency { Never, First, Last }

    [ParityTheory]
    [InlineData("Dependency", "DependencyMgt.al(1,16): info AA0247")]
    [InlineData("AppJsonOptionsProject", "SuppressWarnings.al(7,26): warning AL0432", "OptionsTable.al(1,13): error PTE0004")]
    public async Task AnAppWithoutDependenciesAgrees(string fixture, params string[] expected)
    {
        var project = CopyFixture(fixture);

        await AssertParityAsync(project, packageCache: null, expected);
    }

    /// <summary>
    /// <c>alc</c> always compiles against the package. The tool does too, until the dependency is a loaded project:
    /// then it compiles against its source, and that must not make a difference.
    /// </summary>
    [ParityTheory]
    [InlineData(LoadDependency.Never)]
    [InlineData(LoadDependency.First)]
    [InlineData(LoadDependency.Last)]
    public async Task AnAppWithADependencyAgrees(LoadDependency load)
    {
        var dependency = CopyFixture("Dependency");
        var consumer = CopyFixture("DependencyConsumer");
        var packageCache = Directory.CreateDirectory(Path.Combine(consumer, ".alpackages")).FullName;
        var package = Path.Combine(packageCache, "ALCops_Dependency_1.0.0.0.app");
        Assert.Empty(await AlCompiler.CompileAsync(dependency, package, ct: _cts.Token));

        if (load is LoadDependency.Last)
            await _sessions.GetOrLoadProjectAsync(consumer, _cts.Token);
        var loaded = load is LoadDependency.Never ? null : await _sessions.GetOrLoadProjectAsync(dependency, _cts.Token);

        await AssertParityAsync(consumer, packageCache, "ConsumerMgt.al(8,25): warning PC0037");
        await AssertCompiledAgainstAsync(consumer, loaded);
    }

    /// <summary>
    /// An app as it is in practice: on the Base Application, the System Application and another app of Microsoft's. The
    /// expected diagnostics need the symbols of the Base Application, and the ruleset makes the second one an error.
    /// </summary>
    [MicrosoftSymbolsFact]
    public async Task AnAppOnMicrosoftsAppsAgrees()
    {
        // The five minutes are for the comparison; the download has a limit of its own, or none when CI requires it.
        _cts.CancelAfter(Timeout.InfiniteTimeSpan);
        var symbols = await ParityPrerequisites.GetMicrosoftSymbolsAsync();
        _cts.CancelAfter(TimeSpan.FromMinutes(5));
        var project = CopyFixture(ParityPrerequisites.MicrosoftSymbolsFixture);

        await AssertParityAsync(project, symbols,
            "CustomerNameMgt.Codeunit.al(24,23): warning AL0432",
            "CustomerNameMgt.Codeunit.al(18,18): error PC0037");
    }

    /// <summary>
    /// That the consumer has its dependency as a project, or as a package when <paramref name="dependency"/> is null, and
    /// not as both. The diagnostics are the same either way, so the comparison does not show it.
    /// </summary>
    private async Task AssertCompiledAgainstAsync(string consumer, ProjectSession? dependency)
    {
        var project = (await _sessions.GetOrLoadProjectAsync(consumer, _cts.Token)).GetProject();

        Assert.Equal(
            dependency is null ? [] : [dependency.ProjectId],
            project.ProjectReferences.Select(reference => reference.ProjectId));
        Assert.Equal(
            dependency is null ? ["Dependency"] : [],
            project.SymbolReferences.Select(reference => reference.Name));
    }

    /// <summary>
    /// <paramref name="expected"/> are diagnostics that <c>al compile</c> must report, at least one of them of an
    /// analyzer, so that a comparison in which neither side finds the symbols or runs the analyzers does not pass.
    /// </summary>
    private async Task AssertParityAsync(string project, string? packageCache, params string[] expected)
    {
        WriteSettings(project, packageCache);

        var ruleset = Path.Combine(project, Ruleset);
        var compiler = await AlCompiler.CompileAsync(
            project, Path.Combine(_root, "out.app"), [.. AnalyzerDependencies, .. Analyzers],
            packageCachePath: packageCache, rulesetPath: File.Exists(ruleset) ? ruleset : null, ct: _cts.Token);

        var all = string.Join('\n', compiler);
        Assert.All(expected, diagnostic => Assert.Contains(diagnostic, all, StringComparison.Ordinal));
        DependencySymbolsSpikeTests.AssertAgrees(
            compiler, await ToolDiagnosticsAsync(project), $"on {Path.GetFileName(project)}");
    }

    /// <summary>The analyzers and the package cache the way a project gives them to the tool.</summary>
    private static void WriteSettings(string project, string? packageCache)
    {
        var settings = new Dictionary<string, object> { ["al.codeAnalyzers"] = Analyzers };
        if (packageCache is not null)
            settings["al.packageCachePath"] = packageCache;

        var folder = Directory.CreateDirectory(Path.Combine(project, ".vscode")).FullName;
        File.WriteAllText(Path.Combine(folder, "settings.json"), JsonSerializer.Serialize(settings));
    }

    /// <summary>What the fix tools work on: the session's compilation and the analyzers and ruleset of the project.</summary>
    private async Task<IReadOnlyList<ReportedDiagnostic>> ToolDiagnosticsAsync(string project)
    {
        var (resolver, _) = TestAnalyzers.CreateAnalyzerResolver();
        var analyzers = await resolver.ResolveAsync(project, ct: _cts.Token);
        Assert.Empty(analyzers.Warnings);

        var session = await _sessions.GetOrLoadProjectAsync(project, _cts.Token);
        var compilation = await session.GetCompilationAsync(_cts.Token);
        var ofAnalyzers = await new CompilationWithAnalyzers(compilation, analyzers.GetAllAnalyzers(), null!, _cts.Token)
            .GetAnalyzerDiagnosticsAsync(_cts.Token);

        // The tool keeps the ruleset apart from the compilation.
        return ReportedDiagnostic.From(
            project,
            compilation.GetDiagnostics(_cts.Token)
                .Concat(CompilationWithAnalyzers.GetEffectiveDiagnostics(ofAnalyzers, compilation)),
            analyzers.RuleActions);
    }

    private string CopyFixture(string name)
    {
        var project = Path.Combine(_root, Guid.NewGuid().ToString("N"), name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), project);
        return project;
    }
}
