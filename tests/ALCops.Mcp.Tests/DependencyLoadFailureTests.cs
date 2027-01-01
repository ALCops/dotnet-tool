using ALCops.Mcp.Models;
using ALCops.Mcp.Services;
using ALCops.Mcp.Tests.Spikes;
using ALCops.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;
using ProjectLoader = ALCops.Mcp.Services.ProjectLoader;

namespace ALCops.Mcp.Tests;

/// <summary>
/// A dependency whose package the compiler cannot load (issue #131): the fix tools' <c>NotFound</c> names it in
/// <c>detail</c>, because "nothing found" is then not the same as "nothing to fix", and the log names it once per load.
/// </summary>
public sealed class DependencyLoadFailureTests : IDisposable
{
    private const string PackageName = "ALCops_Dependency_1.0.0.0.app";

    /// <summary>PC0037 is reported here, on a field of the dependency, when the dependency loads.</summary>
    private const string UseValidate = "PC0037";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-load-failure-test-{Guid.NewGuid():N}");
    private readonly ProjectSessionManager _sessions = new(new ProjectLoader());
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(120));

    public void Dispose()
    {
        _cts.Dispose();
        _sessions.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    // --- The detail of NotFound ------------------------------------------------------------------

    /// <summary>The package is found by its manifest, and its symbols cannot be opened.</summary>
    [AlCompilerFact]
    public async Task GetFixes_DamagedPackage_NamesItInDetail()
    {
        var project = CopyFixture("DependencyConsumer");
        var package = await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));
        await StandardOutputGuardTests.DamageSymbolsAsync(package);

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        var line = Assert.Single(DetailLines(result, "NoDiagnosticAtPosition"));
        Assert.StartsWith("AL1023: ", line, StringComparison.Ordinal);
        Assert.Contains(PackageName, line, StringComparison.Ordinal);
    }

    /// <summary>The control for the test above: the same package intact, and a position without the diagnostic.</summary>
    [AlCompilerFact]
    public async Task GetFixes_IntactPackage_HasNoDetail()
    {
        var project = CopyFixture("DependencyConsumer");
        await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));

        AssertNoDetail(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition");
    }

    /// <summary>
    /// The compiler remembers the manifests of 100 packages. In a larger package cache it reads an invalid file again
    /// for every dependency, and reports it with a dependency that loads.
    /// </summary>
    [AlCompilerFact]
    public async Task GetFixes_InvalidFileOfAnotherAppInALargePackageCache_HasNoDetail()
    {
        var project = CopyFixture("DependencyConsumer");
        var packageCache = await CreateLargePackageCacheWithAnInvalidFileAsync(project);
        await BuildPackageAsync("Dependency", Path.Combine(packageCache, PackageName));

        // The control: the dependency loads, because the rule is found on a field of it.
        ToolResultAssert.Ok(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25));
        AssertNoDetail(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition");
    }

    /// <summary>The counterpart of the test above: the package of the dependency is listed, and only that one.</summary>
    [AlCompilerFact]
    public async Task GetFixes_DamagedPackageInALargePackageCache_NamesOnlyThatPackage()
    {
        var project = CopyFixture("DependencyConsumer");
        var packageCache = await CreateLargePackageCacheWithAnInvalidFileAsync(project);
        await StandardOutputGuardTests.DamageSymbolsAsync(
            await BuildPackageAsync("Dependency", Path.Combine(packageCache, PackageName)));

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        Assert.Contains(PackageName, Assert.Single(DetailLines(result, "NoDiagnosticAtPosition")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetFixes_EmptyPackageFile_NamesTheDependencyInDetail()
    {
        var project = CreateProjectWithEmptyPackageFile();

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        AssertNamesTheDependency(DetailLines(result, "NoDiagnosticAtPosition"));
    }

    [Fact]
    public async Task ApplyFix_EmptyPackageFile_NamesTheDependencyInDetail()
    {
        var project = CreateProjectWithEmptyPackageFile();
        var file = Path.Combine(project, "ConsumerMgt.al");
        var before = await File.ReadAllTextAsync(file, _cts.Token);

        var result = await ApplyFixTool.ApplyFix(
            _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
            project, file, UseValidate, 8, 25, cancellationToken: _cts.Token);

        AssertNamesTheDependency(DetailLines(result, "NoDiagnosticAtPosition"));
        Assert.Equal(before, await File.ReadAllTextAsync(file, _cts.Token));
    }

    /// <summary>Zero occurrences is a success for <c>apply_fix_all</c>; the one here is on the project's own table.</summary>
    [Fact]
    public async Task ApplyFixAll_EmptyPackageFile_NamesTheDependencyInDetail()
    {
        var project = CreateProjectWithEmptyPackageFile();

        var result = await ApplyFixAllTool.ApplyFixAll(
            _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
            project, UseValidate, equivalenceKey: "no-such-key", cancellationToken: _cts.Token);

        AssertNamesTheDependency(DetailLines(result, "NoFixForEquivalenceKey"));
    }

    /// <summary>The compiler reports a missing package cache once per dependency, without naming one.</summary>
    [Fact]
    public async Task Detail_ListsTheSameFailureOnce()
    {
        var project = CopyFixture("DependencyConsumer");
        SetDependencies(project, 3);

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        Assert.StartsWith("AL1021: ", Assert.Single(DetailLines(result, "NoDiagnosticAtPosition")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, 5, "AL1022: ")]
    [InlineData(7, 6, "(2 more)")]
    public async Task Detail_ListsAtMostFiveFailuresAndCountsTheRest(int dependencies, int lines, string lastLine)
    {
        var project = CopyFixture("DependencyConsumer");
        SetDependencies(project, dependencies);
        CreatePackageCache(project);

        var detail = DetailLines(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25), "NoDiagnosticAtPosition");

        Assert.Equal(lines, detail.Length);
        Assert.All(detail[..5], line => Assert.StartsWith("AL1022: ", line, StringComparison.Ordinal));
        Assert.StartsWith(lastLine, detail[^1], StringComparison.Ordinal);
    }

    /// <summary>A suppressed rule has nothing to fix, whatever the compilation lacks.</summary>
    [Theory]
    [InlineData("FixAllRulesetProject", "PageA.al", 11, "SuppressedByRuleset")]
    [InlineData("PragmaProject", "PageWithPragma.al", 12, "SuppressedByPragma")]
    public async Task SuppressedRule_HasNoDetail(string fixture, string file, int line, string reason)
    {
        var project = CopyFixture(fixture);
        SetDependencies(project, 1);

        AssertNoDetail(await GetFixesAsync(project, file, "LC0020", line, 17), reason);
    }

    /// <summary>The package cache has nothing to do with these answers, and they come before any compilation.</summary>
    [Theory]
    [InlineData("ConsumerMgt.al", "ZZ9999", "NoFixProvider")]
    [InlineData("Nope.al", UseValidate, "FileNotInProject")]
    public async Task ReasonFoundWithoutTheCompilation_HasNoDetail(string file, string diagnosticId, string reason)
    {
        var project = CreateProjectWithEmptyPackageFile();

        AssertNoDetail(await GetFixesAsync(project, file, diagnosticId, 8, 25), reason);
        AssertNoDetail(
            await ApplyFixAllTool.ApplyFixAll(
                _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
                project, diagnosticId, "document", Path.Combine(project, file), cancellationToken: _cts.Token),
            reason);
    }

    /// <summary>Every reason, including the ones that the real analyzers cannot produce.</summary>
    [Fact]
    public async Task Detail_IsOnlyForAReasonThatDependsOnTheSymbols()
    {
        var session = await _sessions.GetOrLoadProjectAsync(CreateProjectWithEmptyPackageFile(), _cts.Token);

        var described = new List<FixNotFoundReason>();
        foreach (var reason in Enum.GetValues<FixNotFoundReason>())
        {
            if (await DependencyLoadFailures.DescribeAsync(session, reason, _cts.Token) is not null)
                described.Add(reason);
        }

        Assert.Equal(
            [
                FixNotFoundReason.NoDiagnosticAtPosition, FixNotFoundReason.NoFixForDiagnostic,
                FixNotFoundReason.NoFixForEquivalenceKey, FixNotFoundReason.UnsupportedFix,
            ],
            described);
    }

    [Fact]
    public async Task ProjectWithoutLoadFailures_HasNoDetail()
    {
        var project = CopyFixture("AppJsonOptionsProject");

        AssertNoDetail(await GetFixesAsync(project, "Features.al", "LC0020", 1, 1), "NoDiagnosticAtPosition");
    }

    // --- The log ---------------------------------------------------------------------------------

    /// <summary>Two calls on the project with the failure and one on a project without, in one run of the tool.</summary>
    [AlMcpFact]
    public async Task BuiltTool_LogsTheFailuresOnceForTheLoad()
    {
        var project = CreateProjectWithEmptyPackageFile();
        var complete = CopyFixture("AppJsonOptionsProject");

        var run = await BuiltTool.RunAsync(AlMcpFixture.BcToolsPath!,
            [Request(project, "ConsumerMgt.al"), Request(project, "ConsumerMgt.al"), Request(complete, "Features.al")]);

        var warning = Assert.Single(
            run.StandardError.Split('\n', StringSplitOptions.TrimEntries),
            line => line.Contains("could not be loaded", StringComparison.Ordinal));
        Assert.StartsWith($"Warning: {Path.Combine(project, "app.json")}: ", warning, StringComparison.Ordinal);
        AssertNamesTheDependency([warning[warning.IndexOf("AL1022", StringComparison.Ordinal)..]]);

        static (string Method, object Params) Request(string project, string file) => ("tools/call", new
        {
            name = "get_fixes",
            arguments = new
            {
                projectPath = project,
                filePath = Path.Combine(project, file),
                diagnosticId = "LC0020",
                line = 1,
                column = 1,
            },
        });
    }

    // --- Plumbing --------------------------------------------------------------------------------

    private static string[] DetailLines(CallToolResult result, string reason)
    {
        var root = ToolResultAssert.Error(result, "NotFound", reason);
        Assert.True(root.TryGetProperty("detail", out var detail), $"No detail: {root}");
        return detail.GetString()!.Split('\n');
    }

    private static void AssertNoDetail(CallToolResult result, string reason) =>
        Assert.False(ToolResultAssert.Error(result, "NotFound", reason).TryGetProperty("detail", out _));

    private static void AssertNamesTheDependency(string[] lines)
    {
        var line = Assert.Single(lines);
        Assert.StartsWith("AL1022: ", line, StringComparison.Ordinal);
        Assert.Contains("'Dependency'", line, StringComparison.Ordinal);
    }

    private async Task<CallToolResult> GetFixesAsync(string project, string file, string diagnosticId, int line, int column) =>
        await GetFixesTool.GetFixes(
            _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver,
            project, Path.Combine(project, file), diagnosticId, line, column, cancellationToken: _cts.Token);

    private async Task<string> BuildPackageAsync(string fixture, string package)
    {
        Assert.Empty(await AlCompiler.CompileAsync(TestAnalyzers.GetFixturePath(fixture), package, ct: _cts.Token));
        return package;
    }

    /// <summary>More packages than the compiler remembers, none of them a dependency, and one file that is no package.</summary>
    private async Task<string> CreateLargePackageCacheWithAnInvalidFileAsync(string project)
    {
        var packageCache = CreatePackageCache(project);
        var other = await BuildPackageAsync("InternalsProvider", Path.Combine(packageCache, "Other_0.app"));
        for (var i = 1; i < 110; i++)
            File.Copy(other, Path.Combine(packageCache, $"Other_{i}.app"));
        await File.WriteAllBytesAsync(Path.Combine(packageCache, "Zz_Unrelated_1.0.0.0.app"), [], _cts.Token);
        return packageCache;
    }

    private string CreateProjectWithEmptyPackageFile()
    {
        var project = CopyFixture("DependencyConsumer");
        File.WriteAllBytes(Path.Combine(CreatePackageCache(project), PackageName), []);
        return project;
    }

    private string CopyFixture(string name)
    {
        var destination = Path.Combine(_root, Guid.NewGuid().ToString("N"), name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), destination);
        TestAnalyzers.WriteAnalyzerSettings(destination);
        return destination;
    }

    private static string CreatePackageCache(string project) =>
        Directory.CreateDirectory(Path.Combine(project, ".alpackages")).FullName;

    private static void SetDependencies(string project, int count) =>
        TestAnalyzers.SetAppJson(project, "dependencies", "[" + string.Join(",", Enumerable.Range(1, count).Select(i =>
            $$"""{ "id": "{{Guid.NewGuid()}}", "name": "Missing {{i}}", "publisher": "ALCops", "version": "1.0.0.0" }""")) + "]");
}
