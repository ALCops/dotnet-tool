using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ALCops.Mcp.Services;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Xunit;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// One reported diagnostic, reduced to what the compiler's text output and the tool's own compilation
/// both give. <see cref="Line"/> and <see cref="Column"/> are 1-based; 0 when there is no location.
/// </summary>
internal sealed record ReportedDiagnostic(string File, int Line, int Column, string Id)
{
    public override string ToString() => $"{File}({Line},{Column}): {Id}";

    /// <summary>The errors and warnings of an in-process compilation, in the shape of the compiler's output.</summary>
    public static IReadOnlySet<ReportedDiagnostic> From(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics
            .Where(d => d.Severity >= DiagnosticSeverity.Warning && !d.IsSuppressed)
            .Select(From)
            .ToHashSet();

    private static ReportedDiagnostic From(Diagnostic diagnostic)
    {
        if (!diagnostic.Location.IsInSource)
            return new ReportedDiagnostic("", 0, 0, diagnostic.Id);

        var span = diagnostic.Location.GetLineSpan();
        return new ReportedDiagnostic(
            Path.GetFileName(span.Path),
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1,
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
    public static async Task<IReadOnlySet<ReportedDiagnostic>> CompileAsync(
        string projectPath, string packagePath, IEnumerable<string>? analyzers = null, CancellationToken ct = default)
    {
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
        var packageCache = Path.Combine(projectPath, ".alpackages");
        if (Directory.Exists(packageCache))
            startInfo.ArgumentList.Add($"/packagecachepath:{packageCache}");
        foreach (var analyzer in analyzers ?? [])
            startInfo.ArgumentList.Add($"/analyzer:{analyzer}");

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

        var output = await stdout + await stderr;
        var diagnostics = output.Split('\n')
            .Select(line => DiagnosticLine().Match(line.Trim()))
            .Where(match => match.Success)
            .Select(ToDiagnostic)
            .ToHashSet();

        // A usage error or a crash prints no diagnostic; without this it would read as "clean".
        Assert.True(process.ExitCode == 0 || diagnostics.Count > 0,
            $"alc failed with exit code {process.ExitCode} and no diagnostics:\n{output}");
        return diagnostics;
    }

    private static ReportedDiagnostic ToDiagnostic(Match match) => new(
        Path.GetFileName(match.Groups["path"].Value),
        ToInt(match.Groups["line"]),
        ToInt(match.Groups["column"]),
        match.Groups["id"].Value);

    private static int ToInt(Group group) =>
        group.Success ? int.Parse(group.Value, CultureInfo.InvariantCulture) : 0;

    [GeneratedRegex(@"^(?:(?<path>.+?)\((?<line>\d+),(?<column>\d+)\): )?(?:error|warning) (?<id>[A-Z]+\d+): ")]
    private static partial Regex DiagnosticLine();
}

/// <summary>
/// Skips when the DevTools payload, and with it <c>alc</c>, is not there (a CI matrix leg without the
/// full payload). <c>ALCOPS_TESTS_REQUIRE_ALMCP=1</c> turns the skip off, so the tests then fail instead.
/// </summary>
internal sealed class AlCompilerFactAttribute : FactAttribute
{
    public AlCompilerFactAttribute()
    {
        if (!AlCompiler.IsAvailable && !AlMcpFixture.RequireAlMcp)
            Skip = "alc is not available here (BC DevTools not found).";
    }
}
