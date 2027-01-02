using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ALCops.Engine.Services;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Xunit;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// One reported diagnostic, reduced to what the compiler's text output and the tool's own compilation
/// both give. <see cref="File"/> is relative to the project folder, with forward slashes.
/// <see cref="Line"/> and <see cref="Column"/> are 1-based; 0 when there is no location.
/// <see cref="Severity"/> is the word <c>alc</c> prints: <c>error</c>, <c>warning</c> or <c>info</c>.
/// </summary>
internal sealed record ReportedDiagnostic(string File, int Line, int Column, string Severity, string Id)
{
    public override string ToString() => $"{File}({Line},{Column}): {Severity} {Id}";

    /// <summary>
    /// The diagnostics of an in-process compilation that the compiler prints, in the shape of the compiler's output. The
    /// ruleset comes before the filter on hidden ones: it can raise a hidden rule, and it can hide a rule.
    /// </summary>
    public static IReadOnlyList<ReportedDiagnostic> From(
        string projectPath, IEnumerable<Diagnostic> diagnostics, Dictionary<string, RuleAction>? ruleActions = null) =>
        Sorted(diagnostics
            .Where(d => !d.IsSuppressed)
            .Select(d => (Diagnostic: d, Severity: SeverityOf(d, ruleActions)))
            .Where(d => d.Severity is not (null or DiagnosticSeverity.Hidden))
            .Select(d => From(projectPath, d.Diagnostic, Word(d.Severity!.Value))));

    /// <summary>A fixed order that keeps duplicates: a diagnostic reported twice is not the same as one reported once.</summary>
    public static IReadOnlyList<ReportedDiagnostic> Sorted(IEnumerable<ReportedDiagnostic> diagnostics) =>
    [
        .. diagnostics
            .OrderBy(d => d.File, StringComparer.Ordinal)
            .ThenBy(d => d.Line)
            .ThenBy(d => d.Column)
            .ThenBy(d => d.Severity, StringComparer.Ordinal)
            .ThenBy(d => d.Id, StringComparer.Ordinal),
    ];

    /// <summary><paramref name="path"/> relative to the project folder, the same on Windows and Unix.</summary>
    public static string RelativeFile(string projectPath, string path) =>
        Path.GetRelativePath(projectPath, Path.GetFullPath(path, projectPath)).Replace('\\', '/');

    /// <summary>The word <c>alc</c> prints for a severity.</summary>
    private static string Word(DiagnosticSeverity severity) => severity.ToString().ToLowerInvariant();

    /// <summary>The severity with the ruleset applied; null when the ruleset turns the rule off.</summary>
    private static DiagnosticSeverity? SeverityOf(Diagnostic diagnostic, Dictionary<string, RuleAction>? ruleActions) =>
        RulesetFilter.IsSuppressed(ruleActions, diagnostic.Id, out var severity) ? null : severity ?? diagnostic.Severity;

    private static ReportedDiagnostic From(string projectPath, Diagnostic diagnostic, string severity)
    {
        // Not Location.IsInSource: a diagnostic about app.json has a position in that file.
        var span = diagnostic.Location.GetLineSpan();
        if (string.IsNullOrEmpty(span.Path))
            return new ReportedDiagnostic("", 0, 0, severity, diagnostic.Id);

        return new ReportedDiagnostic(
            RelativeFile(projectPath, span.Path),
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1,
            severity,
            diagnostic.Id);
    }
}

/// <summary>
/// Runs <c>alc</c>, the compiler that ships beside almcp in the BC DevTools package. <c>al compile</c>
/// passes its arguments straight to it, so its output is what the tool's compilation has to match.
/// </summary>
internal static partial class AlCompiler
{
    private static readonly string? AlcPath =
        AlMcpFixture.BcToolsPath is { Length: > 0 } tools ? Path.Combine(tools, "alc.dll") : null;

    public static bool IsAvailable { get; } = File.Exists(AlcPath);

    /// <summary>Compiles <paramref name="projectPath"/> into <paramref name="packagePath"/> and returns every diagnostic with an ID.</summary>
    public static async Task<IReadOnlyList<ReportedDiagnostic>> CompileAsync(
        string projectPath, string packagePath, IEnumerable<string>? analyzers = null, string? assemblyProbingPath = null,
        string? packageCachePath = null, string? rulesetPath = null, CancellationToken ct = default)
    {
        Assert.True(IsAvailable, "alc is not available: BC DevTools not found.");
        var startInfo = new ProcessStartInfo(DotnetHost.Resolve())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(AlcPath!);
        startInfo.ArgumentList.Add($"/project:{projectPath}");
        startInfo.ArgumentList.Add($"/out:{packagePath}");
        // Without this, alc stops at the first stage with an error (parse, declaration, ...) and leaves
        // out what later stages would report, while the tool's compilation always reports every stage.
        startInfo.ArgumentList.Add("/continuebuildonerror+");
        // alc refuses a package cache folder that does not exist (AL1018).
        var packageCache = packageCachePath ?? Path.Combine(projectPath, ".alpackages");
        if (Directory.Exists(packageCache))
            startInfo.ArgumentList.Add($"/packagecachepath:{packageCache}");
        foreach (var analyzer in analyzers ?? [])
            startInfo.ArgumentList.Add($"/analyzer:{analyzer}");
        if (assemblyProbingPath is not null)
            startInfo.ArgumentList.Add($"/assemblyprobingpaths:{assemblyProbingPath}");
        if (rulesetPath is not null)
            startInfo.ArgumentList.Add($"/ruleset:{rulesetPath}");

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return ParseOutput(projectPath, process.ExitCode, await stdout + await stderr);
    }

    /// <summary>The diagnostics in what <c>alc</c> printed. Fails when the run failed without reporting an error.</summary>
    internal static IReadOnlyList<ReportedDiagnostic> ParseOutput(string projectPath, int exitCode, string output)
    {
        var lines = output.Split('\n')
            .Select(line => DiagnosticLine().Match(line.Trim()))
            .Where(match => match.Success)
            .ToList();

        // A crash reports no error, but warnings can come before it; without this the run would read as
        // clean, or as a compilation with only those warnings.
        Assert.True(exitCode == 0 || lines.Any(match => match.Groups["severity"].Value == "error"),
            $"alc failed with exit code {exitCode} and reported no error:\n{output}");
        return ReportedDiagnostic.Sorted(lines.Select(match => ToDiagnostic(projectPath, match)));
    }

    private static ReportedDiagnostic ToDiagnostic(string projectPath, Match match) => new(
        match.Groups["path"] is { Success: true } path ? ReportedDiagnostic.RelativeFile(projectPath, path.Value) : "",
        ToInt(match.Groups["line"]),
        ToInt(match.Groups["column"]),
        match.Groups["severity"].Value,
        match.Groups["id"].Value);

    private static int ToInt(Group group) =>
        group.Success ? int.Parse(group.Value, CultureInfo.InvariantCulture) : 0;

    [GeneratedRegex(@"^(?:(?<path>.+?)\((?<line>\d+),(?<column>\d+)\): )?(?<severity>error|warning|info) (?<id>[A-Z]+\d+): ")]
    private static partial Regex DiagnosticLine();
}

/// <summary>
/// Skips when the DevTools payload, and with it <c>alc</c>, is not there (a CI matrix leg without the
/// full payload). <c>ALCOPS_TESTS_REQUIRE_ALMCP=1</c> turns the skip off, so the tests then fail instead.
/// </summary>
internal sealed class AlCompilerFactAttribute : FactAttribute
{
    public AlCompilerFactAttribute() => Skip = SkipReason;

    internal static string? SkipReason { get; } =
        !AlCompiler.IsAvailable && !AlMcpFixture.RequireAlMcp ? "alc is not available here (BC DevTools not found)." : null;
}

/// <summary><see cref="AlCompilerFactAttribute"/> for a theory.</summary>
internal sealed class AlCompilerTheoryAttribute : TheoryAttribute
{
    public AlCompilerTheoryAttribute() => Skip = AlCompilerFactAttribute.SkipReason;
}
