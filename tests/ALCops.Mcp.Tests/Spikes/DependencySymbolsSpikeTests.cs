using ALCops.Engine.Models;
using ALCops.Engine.Services;
using ALCops.Mcp.Tools;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using ModelContextProtocol.Protocol;
using Xunit;
using ProjectLoader = ALCops.Engine.Services.ProjectLoader;
using ProjectManifest = Microsoft.Dynamics.Nav.CodeAnalysis.CommandLine.ProjectManifest;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// Spike a (F12, D12): the tool's own compilation against <c>al compile</c> on the same project.
/// See docs/reference/spikes/a-missing-dependency-symbols.md.
///
/// <para>The spike found that the 0.x compilation had no dependency symbols and ignored app.json's
/// compiler options. WP04 closed that, so these are now the regression tests of the workspace: the tool
/// reports what <c>al compile</c> reports.</para>
/// </summary>
[Trait("Spike", "a")]
public sealed class DependencySymbolsSpikeTests : IDisposable
{
    private const string UseValidate = "PC0037";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-spike-a-{Guid.NewGuid():N}");
    private readonly ProjectSessionManager _sessions = new(new ProjectLoader());
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(120));

    public void Dispose()
    {
        _cts.Dispose();
        _sessions.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    // --- Dependency symbols ----------------------------------------------------------------------

    [AlCompilerFact]
    public async Task ObjectsOfADependencyAreFound()
    {
        var project = await CreateDependencyConsumerAsync();

        var compiler = await CompileAsync(project);

        Assert.Empty(compiler);
        AssertAgrees(compiler, await ToolDiagnosticsAsync(project), "on the objects of a dependency");
    }

    [AlCompilerFact]
    public async Task GetFixesFindsARuleThatNeedsASymbolOfADependency()
    {
        var project = await CreateDependencyConsumerAsync();
        var (onDependency, onOwnTable) = await CompileUseValidateAsync(project);

        // Control: the same rule on a table of the project itself, so a failure below is the symbol of
        // the dependency and not the analyzer set-up.
        var own = await GetFixesAsync(project, onOwnTable);
        Assert.NotEmpty(ToolResultAssert.OkAs<GetFixesResult>(own).Fixes);

        var result = await GetFixesAsync(project, onDependency);
        Assert.NotEmpty(ToolResultAssert.OkAs<GetFixesResult>(result).Fixes);
    }

    /// <summary>
    /// The cause, isolated: the package, the package cache path and the analyzers are all right, only
    /// the declaration was missing in 0.x. Holds before and after WP04.
    /// </summary>
    [AlCompilerFact]
    public async Task DeclaringTheReferencesOfAppJsonIsEnoughForTheDependencySymbols()
    {
        var project = await CreateDependencyConsumerAsync();
        var (onDependency, _) = await CompileUseValidateAsync(project);
        var session = await _sessions.GetOrLoadProjectAsync(project, _cts.Token);

        var withReferences = session.Workspace.CurrentSolution
            .WithProjectSymbolReferences(session.ProjectId, ReadManifest(project).GetAllReferences());
        Assert.True(session.Workspace.TryApplyChanges(withReferences));

        Assert.Empty(await ToolDiagnosticsAsync(project));
        var fixes = await GetFixesAsync(project, onDependency);
        Assert.NotEmpty(ToolResultAssert.OkAs<GetFixesResult>(fixes).Fixes);
    }

    // --- Compiler options of app.json ------------------------------------------------------------

    /// <summary>
    /// Control for the tests below: without the option under test, the tool and the compiler agree,
    /// so each difference comes from the one app.json property the test sets.
    /// </summary>
    [AlCompilerFact]
    public async Task WithoutOptions_TheToolAgreesWithTheCompiler()
    {
        var project = CreateOptionsProject();

        var compiler = await CompileAsync(project);

        Assert.Equal(
            [ImplicitWith, ObsoleteCall],
            compiler);
        AssertAgrees(compiler, await ToolDiagnosticsAsync(project), "without options in app.json");
    }

    /// <summary>The code inside <c>#if SPIKE_SYMBOL</c> is compiled, so its warning is reported as well.</summary>
    [AlCompilerFact]
    public Task PreprocessorSymbolsAreApplied() =>
        AssertOptionIsAppliedAsync("preprocessorSymbols",
            [ImplicitWith, new("PreprocessorSymbols.al", 8, 26, "warning", "AL0432"), ObsoleteCall]);

    [AlCompilerFact]
    public Task SuppressWarningsIsApplied() =>
        AssertOptionIsAppliedAsync("suppressWarnings", [ImplicitWith]);

    [AlCompilerFact]
    public async Task GetFixesFindsNothingForARuleInSuppressWarnings()
    {
        var project = await CreateDependencyConsumerAsync();
        var (_, onOwnTable) = await CompileUseValidateAsync(project);
        TestAnalyzers.SetAppJson(project, "suppressWarnings", $"[\"{UseValidate}\"]");
        Assert.Empty(await CompileAsync(project, UseValidateAnalyzer));

        var result = await GetFixesAsync(project, onOwnTable);

        ToolResultAssert.Error(result, "NotFound", "NoDiagnosticAtPosition");
    }

    /// <summary>Syntax newer than the app's runtime is an error.</summary>
    [AlCompilerFact]
    public Task RuntimeIsApplied() =>
        AssertOptionIsAppliedAsync("runtime",
            [ImplicitWith, new("Runtime.al", 5, 14, "error", "AL0666"), ObsoleteCall]);

    /// <summary>With <c>NoImplicitWith</c> the bare field name is an error, not the implicit-with warning.</summary>
    [AlCompilerFact]
    public Task FeaturesAreApplied() =>
        AssertOptionIsAppliedAsync("features",
            [ImplicitWith with { Severity = "error", Id = "AL0118" }, ObsoleteCall]);

    /// <summary>The app compiles for OnPrem, where the implicit <c>with</c> is no warning.</summary>
    [AlCompilerFact]
    public Task TargetIsApplied() =>
        AssertOptionIsAppliedAsync("target", [ObsoleteCall]);

    /// <summary>
    /// The compiler's own manifest-to-options mapping, applied to the tool's project, is all that each
    /// option above needs. Holds before and after WP04.
    /// </summary>
    [AlCompilerFact]
    public async Task ApplyingTheManifestOptionsIsEnoughForTheCompilerOptions()
    {
        foreach (var (property, value) in OptionsUnderTest)
        {
            var project = CreateOptionsProject(property, value);
            // The server refuses a second loaded project with the same app ID.
            TestAnalyzers.SetAppJson(project, "id", $"\"{Guid.NewGuid()}\"");
            await ApplyManifestOptionsAsync(project);

            AssertAgrees(await CompileAsync(project), await ToolDiagnosticsAsync(project),
                $"with the manifest options applied for '{property}'");
        }
    }

    /// <summary>
    /// The same mapping seen through <c>get_fixes</c>: the counterpart of
    /// <see cref="GetFixesFindsNothingForARuleInSuppressWarnings"/>. Holds before and after WP04.
    /// </summary>
    [AlCompilerFact]
    public async Task ApplyingTheManifestOptionsIsEnoughForGetFixesToHonourSuppressWarnings()
    {
        var project = await CreateDependencyConsumerAsync();
        var (_, onOwnTable) = await CompileUseValidateAsync(project);

        // Control: the fix is there until the rule is suppressed, so the error below is the suppression
        // and not the analyzer set-up.
        var before = await GetFixesAsync(project, onOwnTable);
        Assert.NotEmpty(ToolResultAssert.OkAs<GetFixesResult>(before).Fixes);

        TestAnalyzers.SetAppJson(project, "suppressWarnings", $"[\"{UseValidate}\"]");
        Assert.Empty(await CompileAsync(project, UseValidateAnalyzer));
        await ApplyManifestOptionsAsync(project);

        var result = await GetFixesAsync(project, onOwnTable);

        ToolResultAssert.Error(result, "NotFound", "NoDiagnosticAtPosition");
    }

    private static readonly Dictionary<string, string> OptionsUnderTest = new()
    {
        ["preprocessorSymbols"] = """["SPIKE_SYMBOL"]""",
        ["suppressWarnings"] = """["AL0432"]""",
        ["runtime"] = "\"13.0\"",
        ["features"] = """["NoImplicitWith"]""",
        ["target"] = "\"OnPrem\"",
    };

    private static readonly ReportedDiagnostic ObsoleteCall = new("SuppressWarnings.al", 7, 26, "warning", "AL0432");
    private static readonly ReportedDiagnostic ImplicitWith = new("Features.al", 7, 9, "warning", "AL0604");

    // --- Plumbing --------------------------------------------------------------------------------

    /// <summary>The cop with the rule, and the assemblies it needs: alc resolves them only among the paths it gets.</summary>
    private static readonly string[] UseValidateAnalyzer =
    [
        .. new[] { "ALCops.PlatformCop.dll", "ALCops.Common.dll", "Microsoft.Dynamics.Nav.Analyzers.Common.dll" }
            .Select(name => Path.Combine(AppContext.BaseDirectory, name)),
    ];

    /// <summary>Fails when the tool and the compiler differ at all.</summary>
    internal static void AssertAgrees(
        IReadOnlyList<ReportedDiagnostic> compiler, IReadOnlyList<ReportedDiagnostic> tool, string condition)
    {
        var missed = Without(compiler, tool);
        var extra = Without(tool, compiler);

        Assert.True(missed.Count == 0 && extra.Count == 0,
            $"The tool and al compile differ {condition}.\n{Describe(missed, extra)}");
    }

    /// <summary>
    /// <paramref name="left"/> less one occurrence for each in <paramref name="right"/>. Not
    /// <see cref="Enumerable.Except{T}(IEnumerable{T}, IEnumerable{T})"/>, which ignores counts.
    /// </summary>
    private static List<ReportedDiagnostic> Without(
        IReadOnlyList<ReportedDiagnostic> left, IReadOnlyList<ReportedDiagnostic> right)
    {
        var rest = left.ToList();
        foreach (var diagnostic in right)
            rest.Remove(diagnostic);
        return rest;
    }

    private static string Describe(List<ReportedDiagnostic> onlyInCompiler, List<ReportedDiagnostic> onlyInTool) =>
        $"Only al compile reports: [{string.Join("; ", onlyInCompiler)}]\n" +
        $"Only the tool reports:   [{string.Join("; ", onlyInTool)}]";

    /// <summary>Sets the options of app.json on the loaded project, with the compiler's own manifest helpers.</summary>
    private async Task ApplyManifestOptionsAsync(string project)
    {
        var session = await _sessions.GetOrLoadProjectAsync(project, _cts.Token);

        var manifest = ReadManifest(project).AppManifest;
        var withOptions = session.Workspace.CurrentSolution
            .WithProjectCompilationOptions(session.ProjectId, new CompilationOptions()
                .WithManifestOptions(manifest)
                .WithMergedWarningSuppressions(manifest.SuppressWarnings))
            .WithProjectParseOptions(session.ProjectId, ParseOptions.Default
                .WithManifestOptions(manifest, includeRuntimeVersion: true));
        Assert.True(session.Workspace.TryApplyChanges(withOptions));
    }

    /// <summary>
    /// With <paramref name="property"/> in app.json, <c>al compile</c> reports exactly
    /// <paramref name="expected"/> (so the option has its effect) and the tool reports the same.
    /// </summary>
    private async Task AssertOptionIsAppliedAsync(string property, ReportedDiagnostic[] expected)
    {
        var project = CreateOptionsProject(property, OptionsUnderTest[property]);

        var compiler = await CompileAsync(project);

        Assert.Equal(ReportedDiagnostic.Sorted(expected), compiler);
        AssertAgrees(compiler, await ToolDiagnosticsAsync(project), $"with '{property}' in app.json");
    }

    /// <summary>Where <c>al compile</c> reports the rule: on the dependency's table and on the project's own.</summary>
    private async Task<(ReportedDiagnostic OnDependency, ReportedDiagnostic OnOwnTable)> CompileUseValidateAsync(string project)
    {
        var reported = await CompileAsync(project, UseValidateAnalyzer);
        var onDependency = new ReportedDiagnostic("ConsumerMgt.al", 8, 25, "warning", UseValidate);
        var onOwnTable = new ReportedDiagnostic("ConsumerMgt.al", 15, 23, "warning", UseValidate);
        Assert.Equal([onDependency, onOwnTable], reported);
        return (onDependency, onOwnTable);
    }

    private async Task<CallToolResult> GetFixesAsync(string project, ReportedDiagnostic at)
    {
        var (analyzerResolver, _) = TestAnalyzers.CreateAnalyzerResolver();
        return await GetFixesTool.GetFixes(
            _sessions, new CodeFixRunner(), analyzerResolver,
            project, Path.Combine(project, at.File), at.Id, at.Line, at.Column,
            cancellationToken: _cts.Token);
    }

    private async Task<string> CreateDependencyConsumerAsync()
    {
        var dependency = CopyFixture("Dependency");
        var consumer = CopyFixture("DependencyConsumer");
        TestAnalyzers.WriteAnalyzerSettings(consumer);

        var packageCache = Path.Combine(consumer, ".alpackages");
        Directory.CreateDirectory(packageCache);
        var package = Path.Combine(packageCache, "ALCops_Dependency_1.0.0.0.app");
        var diagnostics = await AlCompiler.CompileAsync(dependency, package, ct: _cts.Token);
        Assert.True(diagnostics.Count == 0 && File.Exists(package),
            $"alc did not build a clean dependency package: [{string.Join("; ", diagnostics)}]");
        return consumer;
    }

    private string CreateOptionsProject(string? property = null, string? json = null)
    {
        var project = CopyFixture("AppJsonOptionsProject");
        if (property is not null && json is not null)
            TestAnalyzers.SetAppJson(project, property, json);
        return project;
    }

    private static ProjectManifest ReadManifest(string project)
    {
        var path = Path.Combine(project, "app.json");
        return ProjectManifest.ReadFromString(path, File.ReadAllText(path), new List<Diagnostic>())
            ?? throw new InvalidOperationException($"The compiler could not read {path}.");
    }

    private string CopyFixture(string name)
    {
        var destination = Path.Combine(_root, Guid.NewGuid().ToString("N"), name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), destination);
        return destination;
    }

    private Task<IReadOnlyList<ReportedDiagnostic>> CompileAsync(string project, IEnumerable<string>? analyzers = null) =>
        AlCompiler.CompileAsync(project, Path.Combine(_root, "out.app"), analyzers, ct: _cts.Token);

    private async Task<IReadOnlyList<ReportedDiagnostic>> ToolDiagnosticsAsync(string project)
    {
        var session = await _sessions.GetOrLoadProjectAsync(project, _cts.Token);
        var compilation = await session.GetCompilationAsync(_cts.Token);
        return ReportedDiagnostic.From(project, compilation.GetDiagnostics(_cts.Token));
    }
}
