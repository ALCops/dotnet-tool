using System.Text.Json.Nodes;
using ALCops.Mcp.Models;
using ALCops.Mcp.Services;
using ALCops.Mcp.Tools;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using ModelContextProtocol.Protocol;
using Xunit;
using ProjectLoader = ALCops.Mcp.Services.ProjectLoader;
using ProjectManifest = Microsoft.Dynamics.Nav.CodeAnalysis.CommandLine.ProjectManifest;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// Spike a (F12, D12): the tool's own compilation against <c>al compile</c> on the same project.
/// See docs/reference/spikes/a-missing-dependency-symbols.md.
///
/// <para>The tests named <c>Today_*</c> assert the 0.x gap, so they pass while it exists. WP04 (build
/// parity) closes it: they then fail, and their message says what the assertion becomes. The other
/// tests are controls and hold before and after WP04.</para>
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
    public async Task Today_ObjectsOfADependencyAreMissing()
    {
        var project = await CreateDependencyConsumerAsync();

        var compiler = await CompileAsync(project);
        var tool = await ToolDiagnosticsAsync(project);

        Assert.Empty(compiler);
        AssertGap(compiler, tool,
            onlyInTool:
            [
                new("ConsumerMgt.al", 5, 26, "error", "AL0185"),
                new("ConsumerMgt.al", 6, 24, "error", "AL0185"),
                new("ConsumerTableExt.al", 1, 51, "error", "AL0247"),
            ],
            parity: "the references of app.json are declared, so the tool reports no missing symbol.");
    }

    [AlCompilerFact]
    public async Task Today_GetFixesMissesARuleThatNeedsASymbolOfADependency()
    {
        var project = await CreateDependencyConsumerAsync();
        var (onDependency, onOwnTable) = await CompileUseValidateAsync(project);

        // Control: the same rule on a table of the project itself is found, so what follows is the
        // missing symbol and not the analyzer set-up.
        var own = await GetFixesAsync(project, onOwnTable);
        Assert.NotEmpty(ToolResultAssert.OkAs<GetFixesResult>(own).Fixes);

        var result = await GetFixesAsync(project, onDependency);
        Assert.True(result.IsError == true,
            $"WP04 parity: get_fixes returns the fix for {onDependency}, which al compile reports. " +
            "If it does now, replace the lines below by the control's assertion.");
        ToolResultAssert.Error(result, "NotFound", "NoDiagnosticAtPosition");
    }

    /// <summary>
    /// The cause, isolated: the package, the package cache path and the analyzers are all right, only
    /// the declaration is missing. Holds before and after WP04.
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

    [AlCompilerFact]
    public Task Today_PreprocessorSymbolsAreIgnored() =>
        AssertOptionGapAsync("preprocessorSymbols",
            onlyInCompiler: [new("PreprocessorSymbols.al", 8, 26, "warning", "AL0432")],
            parity: "the code inside '#if SPIKE_SYMBOL' is compiled, so its warning is reported.");

    [AlCompilerFact]
    public Task Today_SuppressWarningsIsIgnored() =>
        AssertOptionGapAsync("suppressWarnings",
            onlyInTool: [ObsoleteCall],
            parity: "the suppressed warning is not reported.");

    [AlCompilerFact]
    public async Task Today_GetFixesOffersAFixForARuleInSuppressWarnings()
    {
        var project = await CreateDependencyConsumerAsync();
        var (_, onOwnTable) = await CompileUseValidateAsync(project);
        SetAppJson(project, "suppressWarnings", $"[\"{UseValidate}\"]");
        Assert.Empty(await CompileAsync(project, UseValidateAnalyzer));

        var result = await GetFixesAsync(project, onOwnTable);

        Assert.True(result.IsError != true,
            $"WP04 parity: get_fixes answers NotFound / NoDiagnosticAtPosition for {onOwnTable}, because app.json " +
            "suppresses the rule. If it does now, assert that error here.");
        Assert.NotEmpty(ToolResultAssert.OkAs<GetFixesResult>(result).Fixes);
    }

    [AlCompilerFact]
    public Task Today_RuntimeIsIgnored() =>
        AssertOptionGapAsync("runtime",
            onlyInCompiler: [new("Runtime.al", 5, 14, "error", "AL0666")],
            parity: "syntax newer than the app's runtime is an error.");

    [AlCompilerFact]
    public Task Today_FeaturesAreIgnored() =>
        AssertOptionGapAsync("features",
            onlyInCompiler: [ImplicitWith with { Severity = "error", Id = "AL0118" }],
            onlyInTool: [ImplicitWith],
            parity: "with NoImplicitWith the bare field name is an error, not the implicit-with warning.");

    [AlCompilerFact]
    public Task Today_TargetIsIgnored() =>
        AssertOptionGapAsync("target",
            onlyInTool: [ImplicitWith],
            parity: "the app compiles for OnPrem, where the implicit with is no warning.");

    /// <summary>
    /// The compiler's own manifest-to-options mapping, applied to the tool's project, closes each gap
    /// above. Holds before and after WP04.
    /// </summary>
    [AlCompilerFact]
    public async Task ApplyingTheManifestOptionsIsEnoughForTheCompilerOptions()
    {
        foreach (var (property, value) in OptionsUnderTest)
        {
            var project = CreateOptionsProject(property, value);
            await ApplyManifestOptionsAsync(project);

            AssertAgrees(await CompileAsync(project), await ToolDiagnosticsAsync(project),
                $"with the manifest options applied for '{property}'");
        }
    }

    /// <summary>
    /// The same mapping seen through <c>get_fixes</c>: the counterpart of
    /// <see cref="Today_GetFixesOffersAFixForARuleInSuppressWarnings"/>. Holds before and after WP04.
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

        SetAppJson(project, "suppressWarnings", $"[\"{UseValidate}\"]");
        Assert.Empty(await CompileAsync(project, UseValidateAnalyzer));
        await ApplyManifestOptionsAsync(project);

        var result = await GetFixesAsync(project, onOwnTable);

        ToolResultAssert.Error(result, "NotFound", "NoDiagnosticAtPosition");
    }

    private static readonly IReadOnlyDictionary<string, string> OptionsUnderTest = new Dictionary<string, string>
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

    /// <summary>
    /// Fails unless the tool and the compiler differ in exactly the given diagnostics. The message
    /// states the outcome WP04 has to produce; the assertion then becomes <see cref="AssertAgrees"/>.
    /// </summary>
    internal static void AssertGap(
        IReadOnlyList<ReportedDiagnostic> compiler,
        IReadOnlyList<ReportedDiagnostic> tool,
        ReportedDiagnostic[]? onlyInCompiler = null,
        ReportedDiagnostic[]? onlyInTool = null,
        string parity = "")
    {
        var missed = Without(compiler, tool);
        var extra = Without(tool, compiler);

        Assert.True(
            missed.SequenceEqual(ReportedDiagnostic.Sorted(onlyInCompiler ?? []))
                && extra.SequenceEqual(ReportedDiagnostic.Sorted(onlyInTool ?? [])),
            $"WP04 parity: {parity} When both lists below are empty, that is reached and this test's expected " +
            $"gap goes away.\n{Describe(missed, extra)}");
    }

    /// <summary>Fails when the tool and the compiler differ at all: the baseline of the tests that expect a gap.</summary>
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

    private async Task AssertOptionGapAsync(
        string property,
        string parity,
        ReportedDiagnostic[]? onlyInCompiler = null,
        ReportedDiagnostic[]? onlyInTool = null)
    {
        var project = CreateOptionsProject(property, OptionsUnderTest[property]);

        AssertGap(await CompileAsync(project), await ToolDiagnosticsAsync(project), onlyInCompiler, onlyInTool, parity);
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
            SetAppJson(project, property, json);
        return project;
    }

    private static void SetAppJson(string project, string property, string json)
    {
        var path = Path.Combine(project, "app.json");
        var appJson = JsonNode.Parse(File.ReadAllText(path))!;
        appJson[property] = JsonNode.Parse(json);
        File.WriteAllText(path, appJson.ToJsonString());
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
        AlCompiler.CompileAsync(project, Path.Combine(_root, "out.app"), analyzers, _cts.Token);

    private async Task<IReadOnlyList<ReportedDiagnostic>> ToolDiagnosticsAsync(string project)
    {
        var session = await _sessions.GetOrLoadProjectAsync(project, _cts.Token);
        var compilation = await session.GetCompilationAsync(_cts.Token);
        return ReportedDiagnostic.From(project, compilation.GetDiagnostics(_cts.Token));
    }
}
