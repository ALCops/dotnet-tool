using System.Text.Json;
using ALCops.Mcp.Proxy;
using ALCops.Mcp.Services;
using ALCops.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests;

/// <summary>
/// End-to-end: apply a native code fix, then ask almcp to recompile and verify the fixed
/// diagnostic is gone. Regression guard for the "stale diagnostics after apply_fix" report
/// (PR #20 known issue). <c>al_getdiagnostics</c> was observed to return zero diagnostics on
/// this fixture because it reads the existing compilation without draining almcp's file watcher.
/// Therefore <c>al_compile</c> with <c>options.onlyErrors: false</c> is the only verification path
/// this suite covers. The flag lives inside almcp's <c>options</c> object; a top-level
/// <c>onlyErrors</c> is ignored (it only worked before because an absent <c>options</c> also
/// defaults to <c>onlyErrors: false</c>).
///
/// <para>The compile after the fix is polled (issue #27). <c>al_compile</c> waits for file changes
/// almcp has been notified of, not for changes the operating system has yet to report, so a compile
/// right after the write can still see the old text (measured on macOS and on Windows). An attempt
/// only counts when <see cref="FixedCompile.Problem"/> finds nothing wrong with it.</para>
///
/// <para>Skipped on macOS because of issue #73: there the write also leaves <c>MyPage.al</c> in
/// almcp's workspace twice, so the compile that no longer reports LC0020 reports false errors
/// instead. Polling does not cover that.</para>
/// </summary>
[Collection(ApplyFixAlMcpFixture.CollectionName)]
public sealed class ApplyFixThenCompileTests(ApplyFixAlMcpFixture fixture, ITestOutputHelper output) : IDisposable
{
    private const int MaxCompileAttempts = 30;
    private static readonly TimeSpan CompileRetryDelay = TimeSpan.FromSeconds(1);

    private CancellationTokenSource Cts { get; } = new(TimeSpan.FromSeconds(90));

    public void Dispose() => Cts.Dispose();

    private static Dictionary<string, JsonElement> Args(object value) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(value))!;

    private static string ConcatTextContent(CallToolResult result) =>
        string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [AlMcpExceptMacOSFact]
    public async Task ApplyFix_ThenAlCompile_NoLongerReportsFixedDiagnostic()
    {
        var proxy = fixture.Proxy;
        var projectDir = fixture.ProjectDir;
        var filePath = Path.Combine(projectDir, "MyPage.al");

        // 1. Compile — LC0020 must be present before the fix
        var before = await proxy.ForwardAsync("al_compile", Args(new { options = new { onlyErrors = false } }), Cts.Token);
        var beforeText = ConcatTextContent(before);
        output.WriteLine("=== al_compile BEFORE fix ===");
        output.WriteLine(beforeText);
        foreach (var logLine in fixture.Logger.Lines)
            output.WriteLine($"  [log] {logLine}");

        Assert.False(before.IsError == true, $"al_compile failed before the fix.\n{beforeText}");
        var beforeDiagnostics = CompileDiagnosticsParser.Parse(before).Diagnostics;
        Assert.Single(beforeDiagnostics, d => d.Code == FixedCompile.FixedRule);
        Assert.Single(beforeDiagnostics, FixedCompile.IsSurvivor);
        // An analyzer that throws: a dependency missing from almcp's --codeanalyzers list (#71).
        Assert.DoesNotContain(beforeDiagnostics, d => d.Code == "AD0001");

        // 2. Apply the fix (same path as ApplyFixToolTests.ApplyFix_WritesModifiedContentToDisk)
        using var sessionManager = new ProjectSessionManager(new ProjectLoader());
        var codeFixRunner = new CodeFixRunner();
        var (analyzerResolver, _) = TestAnalyzers.CreateAnalyzerResolver();

        var session = await sessionManager.GetOrLoadProjectAsync(projectDir, Cts.Token);
        var analyzerSet = await analyzerResolver.ResolveAsync(projectDir, null, Cts.Token);

        const int line = 11, column = 17;
        var lookup = await codeFixRunner.GetFixesAsync(session, filePath, "LC0020", line, column, analyzerSet, Cts.Token);
        Assert.True(lookup.Fixes.Count > 0, "Expected a fixable LC0020 at line 11, column 17.");

        var applyResult = await ApplyFixTool.ApplyFix(
            sessionManager, codeFixRunner, analyzerResolver, new GuardedFileWriter(),
            projectDir, filePath, "LC0020", line, column,
            lookup.Fixes[0].EquivalenceKey, analyzers: null, cancellationToken: Cts.Token);

        Assert.True(ToolResultAssert.Ok(applyResult).GetProperty("applied").GetBoolean());

        // 3. Compile until almcp has picked up the write
        fixture.Logger.Lines.Clear();
        var afterText = string.Empty;
        string? problem = null;
        for (var attempt = 1; attempt <= MaxCompileAttempts; attempt++)
        {
            if (attempt > 1)
                await Task.Delay(CompileRetryDelay, Cts.Token);

            var after = await proxy.ForwardAsync("al_compile", Args(new { options = new { onlyErrors = false } }), Cts.Token);
            afterText = ConcatTextContent(after);

            // A failed call is not a stale compile: retrying would only hide it.
            Assert.False(after.IsError == true, $"al_compile failed on attempt {attempt} after the fix.\n{afterText}");

            problem = FixedCompile.Problem(CompileDiagnosticsParser.Parse(after).Diagnostics);
            output.WriteLine($"=== al_compile AFTER fix, attempt {attempt}: {problem ?? "fixed"} ===");
            if (problem is null)
                break;
        }

        output.WriteLine(afterText);
        foreach (var logLine in fixture.Logger.Lines)
            output.WriteLine($"  [log] {logLine}");

        Assert.True(problem is null, $"After {MaxCompileAttempts} al_compile attempts: {problem}\n{afterText}");
    }
}

/// <summary>
/// Decides whether an <c>al_compile</c> result shows ApplyFixProject with its LC0020 fixed and
/// <c>MyPage.al</c> still in the workspace, once.
/// </summary>
internal static class FixedCompile
{
    public const string FixedRule = "LC0020";

    /// <summary>
    /// Reported once in <c>MyPage.al</c>, before and after the fix. Missing means the document
    /// dropped out of the workspace; twice means it is in there twice.
    /// </summary>
    public const string SurvivingRule = "LC0092";

    /// <summary>"Package cache not found": the fixture has no <c>.alpackages</c>, on any OS.</summary>
    private const string ExpectedError = "AL1045";

    public static bool IsSurvivor(RawCompileDiagnostic diagnostic) =>
        diagnostic.Code == SurvivingRule &&
        Path.GetFileName(CompileDiagnosticsParser.ParseLocation(diagnostic.Location).Path) == "MyPage.al";

    /// <summary>The first condition that does not hold, with a count per diagnostic; null when all hold.</summary>
    public static string? Problem(IReadOnlyList<RawCompileDiagnostic> diagnostics)
    {
        var errors = diagnostics
            .Where(d => d.Severity == "Error" && d.Code != ExpectedError && CompileDiagnosticsParser.IsCompilerDiagnostic(d.Code))
            .Select(d => d.Code)
            .Distinct();
        var survivors = diagnostics.Count(IsSurvivor);

        var problem =
            diagnostics.Any(d => d.Code == FixedRule) ? $"{FixedRule} is still reported" :
            errors.Any() ? $"unexpected compiler errors {string.Join(", ", errors)}" :
            survivors != 1 ? $"{SurvivingRule} in MyPage.al is reported {survivors} times instead of once" :
            null;
        if (problem is null)
            return null;

        var counts = diagnostics.GroupBy(d => d.Code).Select(g => $"{g.Key} x{g.Count()}");
        return $"{problem} ({string.Join(", ", counts)})";
    }
}

public sealed class FixedCompileTests
{
    // The clean and the duplicated case are what CI run 52891404605 had on Ubuntu and on macOS, cut to the codes that count.
    [Theory]
    [InlineData("AL1045 LC0092", null)]
    [InlineData("AL1045 LC0092 LC0020", "LC0020 is still reported")]
    [InlineData("AL1045 AL0197 AL0197 AL0264 AL0264 LC0092 LC0092", "unexpected compiler errors")]
    [InlineData("AL1045 LC0092 LC0092", "LC0092 in MyPage.al is reported 2 times")]
    [InlineData("AL1045", "LC0092 in MyPage.al is reported 0 times")]
    public void Problem_NamesTheFailedCondition(string codes, string? expected)
    {
        var diagnostics = codes.Split(' ')
            .Select(code => new RawCompileDiagnostic(
                code.StartsWith("AL", StringComparison.Ordinal) ? "Error" : "Warning",
                code,
                code == "AL1045" ? "None" : "SourceFile(/ws/MyPage.al@7:14)",
                ""))
            .ToList();

        var problem = FixedCompile.Problem(diagnostics);

        if (expected is null)
            Assert.Null(problem);
        else
            Assert.StartsWith(expected, problem);
    }
}

/// <summary>
/// An almcp fact that skips on macOS because of issue #73 (found through issue #27): after
/// <c>apply_fix</c> moves the new text over the file, almcp there holds the document twice. The next
/// <c>al_compile</c> reports AL0197 and AL0264 (already declared) and every diagnostic of the file
/// twice: 24 of 25 repeats and all three runs of the test on macOS, 0 of 25 on Windows and Ubuntu.
/// </summary>
internal sealed class AlMcpExceptMacOSFactAttribute : AlMcpFactAttribute
{
    public AlMcpExceptMacOSFactAttribute()
    {
        if (OperatingSystem.IsMacOS())
            Skip = "Not on macOS: almcp holds a fixed file twice there and reports false AL0197/AL0264 errors (#73, found through #27).";
    }
}

/// <summary>
/// Dedicated fixture for apply-fix-then-compile tests: uses the ApplyFixProject fixture
/// (which has LC0020 at MyPage.al line 11 col 17) and its own almcp child.
/// </summary>
public sealed class ApplyFixAlMcpFixture : IAsyncLifetime
{
    public const string CollectionName = "almcp-applyfix";

    public AlMcpProxy Proxy { get; private set; } = null!;
    public CapturingLogger Logger { get; } = new();
    public string ProjectDir { get; private set; } = string.Empty;

    public static bool IsAvailable => AlMcpFixture.IsAvailable;

    public async Task InitializeAsync()
    {
        if (!IsAvailable)
            return;

        Proxy = AlMcpFixture.CreateProxy(Logger, out var projectDir, "ApplyFixProject");
        ProjectDir = projectDir;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await Proxy.StartAsync(cts.Token);
    }

    public async Task DisposeAsync()
    {
        if (Proxy is not null)
            await Proxy.DisposeBoundedAsync();

        TestAnalyzers.TryDeleteDirectory(ProjectDir);
    }
}

[CollectionDefinition(ApplyFixAlMcpFixture.CollectionName)]
public sealed class ApplyFixAlMcpCollection : ICollectionFixture<ApplyFixAlMcpFixture>;
