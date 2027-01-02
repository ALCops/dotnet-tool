using System.Collections.Immutable;
using ALCops.Engine.Models;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Packaging;

namespace ALCops.Engine.Services;

/// <summary>
/// The dependencies whose package the compiler could not load. It compiles without their symbols then, so a rule
/// that needs them reports nothing.
/// </summary>
internal static class DependencyLoadFailures
{
    /// <summary>No package in the cache matches, which includes an empty, truncated or locked file.</summary>
    private const string PackageNotFound = "AL1022";

    /// <summary>The package file is not valid, or the package cache folder cannot be read. See <see cref="Describe"/>.</summary>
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
        PackageNotFound,
        InvalidPackageFile,
        "AL1024", // The package could not be loaded.
        "AL1045", // The package cache does not exist (any more).
        "AL1054", // The package's symbols are not valid.
    };

    /// <summary>The most failures <see cref="DescribeAsync(ProjectSession, CancellationToken)"/> lists.</summary>
    private const int MaxListed = 5;

    /// <summary>
    /// What the compiler reported while it loaded the references of <paramref name="compilation"/>, equal errors once:
    /// it reports a problem with the package cache again for every dependency. Later compilations have the same errors.
    /// Takes no cancellation token, because the compiler returns an incomplete list when it is cancelled.
    /// </summary>
    public static ImmutableArray<Diagnostic> Reported(Compilation compilation) =>
        // The cheapest public way to what the compiler's reference loader reported; the parsing is done already.
        [.. compilation.GetParseDiagnostics(CancellationToken.None).Where(d => Ids.Contains(d.Id)).Distinct()];

    /// <summary>
    /// The errors of <paramref name="reported"/> that are about a dependency, as <c>ID: text</c>, each on one line
    /// and listed once: the AL1045 of several package caches is a new, unequal error for every dependency.
    /// Looks at the files, so it has to be called when the references load and not again for the same errors.
    /// </summary>
    public static IReadOnlyList<string> Describe(ImmutableArray<Diagnostic> reported)
    {
        var somethingNotFound = reported.Any(d => d.Id == PackageNotFound);
        return
        [
            .. reported
                .Where(d => d.Id != InvalidPackageFile || d.Arguments is not [string path]
                    || (Directory.Exists(path) ? somethingNotFound : HasReadableManifest(path)))
                .Select(d => $"{d.Id}: {d.GetMessage().ReplaceLineEndings(" ")}")
                .Distinct(StringComparer.Ordinal),
        ];

        // An AL1023 can be about something else than a dependency. The compiler looks for one by the manifests of all
        // packages, and remembers 100 of them. So in a larger cache it reads an invalid file again for every
        // dependency, and reports it also with one that loads. Such a file has no readable manifest. A dependency's
        // package with an AL1023 has one, because that is how the compiler found it; without one it is an AL1022.
        // A folder that the compiler cannot list is reported with every dependency too, and is the cause of an AL1022.
        static bool HasReadableManifest(string path)
        {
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

    /// <summary>
    /// The <c>detail</c> of a <c>NotFound</c> error: the lines of <see cref="DescribeAsync(ProjectSession, CancellationToken)"/>.
    /// Null without a failure, and for a <paramref name="reason"/> that missing symbols cannot explain: no fix
    /// provider, no analyzer, a file outside the project or a suppressed rule. Most of those are found before any
    /// compilation, and asking for one here would load the project's symbols only for this.
    /// </summary>
    public static async Task<string?> DescribeAsync(ProjectSession session, FixNotFoundReason reason, CancellationToken ct)
    {
        if (reason is not (FixNotFoundReason.NoDiagnosticAtPosition or FixNotFoundReason.NoFixForDiagnostic
            or FixNotFoundReason.NoFixForEquivalenceKey or FixNotFoundReason.UnsupportedFix))
        {
            return null;
        }

        return await DescribeAsync(session, ct);
    }

    /// <summary>
    /// One line per failure, at most <see cref="MaxListed"/>, and how many more there are. Null without a failure.
    /// Compiles the project if that has not been done yet.
    /// </summary>
    public static async Task<string?> DescribeAsync(ProjectSession session, CancellationToken ct)
    {
        _ = await session.GetCompilationAsync(ct);
        var failures = session.Workspace.GetLoadFailures(session.ProjectId);
        if (failures.Count == 0)
            return null;

        var lines = failures.Take(MaxListed);
        if (failures.Count > MaxListed)
            lines = lines.Append($"({failures.Count - MaxListed} more)");
        return string.Join('\n', lines);
    }
}
