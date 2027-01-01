using ALCops.Mcp.Models;
using Microsoft.Dynamics.Nav.CodeAnalysis;

namespace ALCops.Mcp.Services;

/// <summary>
/// The dependencies whose package the compiler could not load. It compiles without their symbols then, so a rule
/// that needs them reports nothing.
/// </summary>
internal static class DependencyLoadFailures
{
    /// <summary>
    /// The errors after which the compiler goes on without the dependency's symbols. Not AL1153 (a package for a newer
    /// runtime) and AL1076 (a renamed dependency), which it reports about a package that it does load.
    /// </summary>
    private static readonly HashSet<string> Ids = new(StringComparer.Ordinal)
    {
        "AL1021", // No package cache.
        "AL1022", // No package in the cache matches, which includes an empty, truncated or locked file.
        "AL1023", // The package file is not valid.
        "AL1024", // The package could not be loaded.
        "AL1045", // The package cache does not exist (any more).
        "AL1054", // The package's symbols are not valid.
        "AL1085", // The package file is locked.
    };

    /// <summary>The most failures <see cref="DescribeAsync"/> lists.</summary>
    private const int MaxListed = 5;

    /// <summary>
    /// The failures of <paramref name="compilation"/> as <c>ID: text</c>, each on one line and listed once: the
    /// compiler reports a problem with the package cache again for every dependency.
    /// </summary>
    public static IReadOnlyList<string> Of(Compilation compilation, CancellationToken ct)
    {
        // The cheapest public way to what the compiler's reference loader reported; the parsing is done already.
        var diagnostics = compilation.GetParseDiagnostics(ct);

        // The compiler returns an incomplete list when it is cancelled.
        ct.ThrowIfCancellationRequested();

        return
        [
            .. diagnostics
                .Where(d => Ids.Contains(d.Id))
                .Select(d => $"{d.Id}: {d.GetMessage().ReplaceLineEndings(" ")}")
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// The <c>detail</c> of a <c>NotFound</c> error: one line per failure, and how many more there are. Null without a
    /// failure, and for a suppressed rule, where nothing needs fixing whatever the compilation lacks.
    /// </summary>
    public static async Task<string?> DescribeAsync(ProjectSession session, FixNotFoundReason reason, CancellationToken ct)
    {
        if (reason is FixNotFoundReason.SuppressedByRuleset or FixNotFoundReason.SuppressedByPragma)
            return null;

        var failures = Of(await session.GetCompilationAsync(ct), ct);
        if (failures.Count == 0)
            return null;

        var lines = failures.Take(MaxListed);
        if (failures.Count > MaxListed)
            lines = lines.Append($"({failures.Count - MaxListed} more)");
        return string.Join('\n', lines);
    }
}
