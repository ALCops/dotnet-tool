using ALCops.Mcp.Models;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Packaging;

namespace ALCops.Mcp.Services;

/// <summary>
/// The dependencies whose package the compiler could not load. It compiles without their symbols then, so a rule
/// that needs them reports nothing.
/// </summary>
internal static class DependencyLoadFailures
{
    /// <summary>The package file is not valid. See <see cref="IsAboutADependency"/>.</summary>
    private const string InvalidPackageFile = "AL1023";

    /// <summary>
    /// The errors after which the compiler goes on without the dependency's symbols. Not AL1153 (a package for a newer
    /// runtime) and AL1076 (a renamed dependency), which it reports about a package that it does load. Not AL1085 (a
    /// locked file) either: it can be about any file in the package cache, and a dependency that is not found because
    /// of it has an AL1022 of its own.
    /// </summary>
    private static readonly HashSet<string> Ids = new(StringComparer.Ordinal)
    {
        "AL1021", // No package cache.
        "AL1022", // No package in the cache matches, which includes an empty, truncated or locked file.
        InvalidPackageFile,
        "AL1024", // The package could not be loaded.
        "AL1045", // The package cache does not exist (any more).
        "AL1054", // The package's symbols are not valid.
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
                .DistinctBy(d => (d.Id, d.GetMessage()))
                .Where(IsAboutADependency)
                .Select(d => $"{d.Id}: {d.GetMessage().ReplaceLineEndings(" ")}"),
        ];
    }

    /// <summary>
    /// The <c>detail</c> of a <c>NotFound</c> error: one line per failure, and how many more there are. Null without a
    /// failure, and for a <paramref name="reason"/> that missing symbols cannot explain: no fix provider, no analyzer,
    /// a file outside the project or a suppressed rule. Most of those are found before any compilation, and asking for
    /// one here would load the project's symbols only for this.
    /// </summary>
    public static async Task<string?> DescribeAsync(ProjectSession session, FixNotFoundReason reason, CancellationToken ct)
    {
        if (reason is not (FixNotFoundReason.NoDiagnosticAtPosition or FixNotFoundReason.NoFixForDiagnostic
            or FixNotFoundReason.NoFixForEquivalenceKey or FixNotFoundReason.UnsupportedFix))
        {
            return null;
        }

        var failures = Of(await session.GetCompilationAsync(ct), ct);
        if (failures.Count == 0)
            return null;

        var lines = failures.Take(MaxListed);
        if (failures.Count > MaxListed)
            lines = lines.Append($"({failures.Count - MaxListed} more)");
        return string.Join('\n', lines);
    }

    /// <summary>
    /// False for an AL1023 about some other file in the package cache. The compiler looks for a dependency by the
    /// manifests of all packages. It remembers 100 of them, so in a larger cache it reads an invalid file again for
    /// every dependency, and reports it also with one that loads. Such a file has no readable manifest. A dependency's
    /// package with an AL1023 has one, because that is how the compiler found it; without one it is an AL1022.
    /// </summary>
    private static bool IsAboutADependency(Diagnostic diagnostic)
    {
        if (diagnostic.Id != InvalidPackageFile || diagnostic.Arguments is not [string path])
            return true;

        try
        {
            return NavAppManifest.ReadFromPackage(path) is not null;
        }
        catch (Exception)
        {
            return false; // Like the compiler, which takes any exception here as a file that is not a package.
        }
    }
}
