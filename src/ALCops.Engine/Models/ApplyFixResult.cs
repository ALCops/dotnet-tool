namespace ALCops.Engine.Models;

/// <summary>Success result of <c>apply_fix</c>. The parameter order is the JSON key order.</summary>
/// <param name="Applied">Whether the changes were written; false on a dry run.</param>
/// <param name="DryRun">The requested mode.</param>
/// <param name="DiagnosticId">The requested rule.</param>
/// <param name="FixTitle">The title of the fix.</param>
/// <param name="EquivalenceKey">The key of the fix, also when the caller gave none.</param>
/// <param name="FilePath">The file of the diagnostic, which the fix does not have to change.</param>
/// <param name="Changes">Every file that the fix changes, or would change on a dry run.</param>
internal sealed record ApplyFixResult(
    bool Applied,
    bool DryRun,
    string DiagnosticId,
    string FixTitle,
    string EquivalenceKey,
    string FilePath,
    IReadOnlyList<FileChangeReport> Changes);
