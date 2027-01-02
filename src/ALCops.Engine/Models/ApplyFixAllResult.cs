using System.Text.Json.Serialization;

namespace ALCops.Engine.Models;

/// <summary>
/// Success result of <c>apply_fix_all</c>: <see cref="ApplyFixAllNothingFound"/> or <see cref="ApplyFixAllCompleted"/>.
/// Serialized as the one it is, without a type discriminator. Not to be confused with <see cref="FixAllResult"/>,
/// which is what the fix computed, before anything is written.
/// </summary>
[JsonDerivedType(typeof(ApplyFixAllNothingFound))]
[JsonDerivedType(typeof(ApplyFixAllCompleted))]
internal abstract record ApplyFixAllResult;

/// <summary>The rule has no occurrence in the scope. The parameter order is the JSON key order.</summary>
/// <param name="Applied">Always false.</param>
/// <param name="DryRun">The requested mode.</param>
/// <param name="DiagnosticId">The requested rule.</param>
/// <param name="DiagnosticsFound">Always 0.</param>
/// <param name="Message">Says that nothing was found.</param>
/// <param name="Warning">An ignored argument, or packages that could not be loaded; null without either.</param>
internal sealed record ApplyFixAllNothingFound(
    bool Applied,
    bool DryRun,
    string DiagnosticId,
    int DiagnosticsFound,
    string Message,
    string? Warning) : ApplyFixAllResult;

/// <summary>The fix-all ran. The parameter order is the JSON key order.</summary>
/// <param name="Applied">Whether any file was written; false on a dry run.</param>
/// <param name="DryRun">The requested mode.</param>
/// <param name="DiagnosticId">The requested rule.</param>
/// <param name="FixTitle">The title of the fix.</param>
/// <param name="EquivalenceKey">The key of the fix, also when the caller gave none.</param>
/// <param name="DiagnosticsFound">The number of occurrences before the fix.</param>
/// <param name="FilesChanged">The files that were written, or would be on a dry run.</param>
/// <param name="Changes">The diff of every file in <paramref name="FilesChanged"/>.</param>
/// <param name="Conflicts">The files that were not written or were restored, and why.</param>
/// <param name="Message">What the conflicts mean for the caller; null without conflicts.</param>
/// <param name="UnfixedDiagnostics">The occurrences that remain on disk, or would remain after a dry run's fix.</param>
/// <param name="Warning">An ignored argument, or packages that could not be loaded; null without either.</param>
internal sealed record ApplyFixAllCompleted(
    bool Applied,
    bool DryRun,
    string DiagnosticId,
    string? FixTitle,
    string? EquivalenceKey,
    int DiagnosticsFound,
    IReadOnlyList<string> FilesChanged,
    IReadOnlyList<FileChangeReport> Changes,
    IReadOnlyList<FileWriteConflict> Conflicts,
    string? Message,
    IReadOnlyList<FixAllUnfixedDiagnostic> UnfixedDiagnostics,
    string? Warning) : ApplyFixAllResult;
