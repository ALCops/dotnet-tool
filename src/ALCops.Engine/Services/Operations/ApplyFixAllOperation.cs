using ALCops.Engine.Models;
using Microsoft.Dynamics.Nav.CodeAnalysis.CodeFixes;

namespace ALCops.Engine.Services.Operations;

/// <summary>Applies one code fix to every occurrence of a rule and writes the files it changes.</summary>
internal static class ApplyFixAllOperation
{
    internal static Task<OperationResult<ApplyFixAllResult>> RunAsync(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        ProjectAnalyzerResolver analyzerResolver,
        GuardedFileWriter fileWriter,
        string projectPath,
        string diagnosticId,
        string scope,
        string? filePath,
        string? equivalenceKey,
        string? analyzers,
        bool dryRun,
        CancellationToken cancellationToken) =>
        RunAsync(
            sessionManager, codeFixRunner,
            async (path, specs, ct) => await analyzerResolver.ResolveAsync(path, specs, ct),
            fileWriter, projectPath, diagnosticId, scope, filePath, equivalenceKey, analyzers, dryRun, cancellationToken);

    /// <summary>
    /// The operation with analyzer resolution passed in, so that tests can substitute an
    /// <see cref="IAnalyzerProvider"/> (e.g. one with test-only fix providers). Hosts use the other overload.
    /// </summary>
    internal static async Task<OperationResult<ApplyFixAllResult>> RunAsync(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        Func<string, IReadOnlyList<string>?, CancellationToken, Task<IAnalyzerProvider>> resolveAnalyzers,
        GuardedFileWriter fileWriter,
        string projectPath,
        string diagnosticId,
        string scope,
        string? filePath,
        string? equivalenceKey,
        string? analyzers,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        try
        {
            FixAllScope fixAllScope;
            if (string.Equals(scope, "project", StringComparison.OrdinalIgnoreCase))
                fixAllScope = FixAllScope.Project;
            else if (string.Equals(scope, "document", StringComparison.OrdinalIgnoreCase))
                fixAllScope = FixAllScope.Document;
            else
                return ToolError.Invalid($"Unknown scope '{scope}'. Use 'project' or 'document'.");

            if (fixAllScope == FixAllScope.Document && string.IsNullOrWhiteSpace(filePath))
                return ToolError.Invalid("filePath is required when scope='document'.");

            if (fixAllScope == FixAllScope.Document)
            {
                if (!ProjectScope.TryNormalizePath(filePath!, trimTrailingSeparator: false, out var fullFilePath, out var invalidFilePath, "filePath"))
                    return ToolError.Invalid(invalidFilePath!);
                filePath = fullFilePath;
            }

            if (!ProjectScope.RequireProjectFolder(projectPath, out var invalidMessage))
                return ToolError.Invalid(invalidMessage!);

            string? warning = null;
            if (fixAllScope == FixAllScope.Project && !string.IsNullOrWhiteSpace(filePath))
            {
                warning = "filePath is ignored when scope='project'; the scope is the whole project.";
                filePath = null;
            }

            var session = await sessionManager.GetOrLoadProjectAsync(projectPath, cancellationToken);

            var analyzerSpecs = AnalyzerSpec.ParseJsonArray(analyzers);
            var analyzerSet = await resolveAnalyzers(projectPath, analyzerSpecs, cancellationToken);

            var result = await codeFixRunner.ApplyFixAllAsync(
                session, diagnosticId, fixAllScope, filePath, equivalenceKey, analyzerSet, cancellationToken);

            switch (result.Status)
            {
                case FixAllStatus.NoDiagnosticsFound:
                    warning = await AddLoadFailuresAsync(warning, session, diagnosticId, cancellationToken);
                    return new ApplyFixAllNothingFound(
                        Applied: false,
                        DryRun: dryRun,
                        DiagnosticId: diagnosticId,
                        DiagnosticsFound: 0,
                        Message: $"No occurrences of {diagnosticId} were found in the given scope.",
                        Warning: warning);

                case FixAllStatus.NotFound:
                    var reason = result.NotFoundReason!.Value;
                    return ToolError.NotFound(reason,
                        ToolError.NotFoundMessage(reason, diagnosticId, filePath, equivalenceKey: equivalenceKey),
                        filePath, diagnosticId,
                        reason == FixNotFoundReason.NoFixForEquivalenceKey ? result.Candidates : null,
                        detail: await DependencyLoadFailures.DescribeAsync(session, reason, cancellationToken));

                case FixAllStatus.Ambiguous:
                    return ToolError.Ambiguous(
                        $"{diagnosticId} has {result.Candidates.Count} distinct fixes. Pass one candidate's equivalenceKey verbatim.",
                        result.Candidates, filePath, diagnosticId);
            }

            // Completed. The warning is built before the write, so that a failure to build it cannot hide what was written.
            warning = await AddLoadFailuresAsync(warning, session, diagnosticId, cancellationToken);
            IReadOnlyList<string> written = [];
            List<FileWriteConflict> conflicts = [];
            string? conflictMessage = null;
            var nothingWritten = false;

            if (!dryRun)
            {
                // A change without diagnostics of its own is a side edit. Skipping a stale side-edit file
                // while writing the file whose fix made it would leave the project half-fixed, and its
                // diagnostics could not be re-reported, so such a fix-all is written all or none.
                var hasSideEdits = result.Changes.Any(c => c.Diagnostics.Count == 0);
                var batch = await fileWriter.WriteAllIfUnchangedAsync(
                    [.. result.Changes.Select(c => new PendingWrite(c.FilePath, c.OriginalContent, c.ModifiedContent))],
                    cancellationToken, allOrNothing: hasSideEdits);

                written = batch.Written;
                conflicts = [.. batch.StaleConflicts, .. batch.RolledBack];

                foreach (var conflict in conflicts)
                    Console.Error.WriteLine($"Warning: {conflict.Message}");

                var stale = batch.StaleConflicts.Count;
                nothingWritten = hasSideEdits && stale > 0;
                conflictMessage = nothingWritten
                    ? $"The fix edits other files than the ones with occurrences of {diagnosticId}, and {stale} file(s) " +
                      "changed on disk, could not be read, or are not valid in their detected encoding (see conflicts); " +
                      "nothing was written. Re-run apply_fix_all."
                    : (batch.FailureMessage, stale) switch
                    {
                        (null, 0) => null,
                        (null, _) => $"{stale} file(s) were skipped (changed on disk, unreadable, or not valid in their detected encoding; see conflicts); their diagnostics are included in unfixedDiagnostics; re-run apply_fix_all to fix them.",
                        (var failure, 0) => failure,
                        (var failure, _) => $"{failure} {stale} other file(s) were skipped (changed on disk, unreadable, or not valid in their detected encoding; see conflicts).",
                    };
            }

            // A dry run reports what would remain after the fix; a real run reports what remains on disk,
            // which for every change that was not written (skipped, refused or rolled back) is its
            // original diagnostics, not the post-fix residuals.
            var unfixed = dryRun ? result.Unfixed : MergeUnfixed(result, written);

            // changes describes exactly filesChanged: every computed change on a dry run, else the written files.
            var changedFiles = dryRun
                ? result.Changes
                : [.. result.Changes.Where(c => written.Contains(c.FilePath, ProjectScope.PathComparer))];

            return new ApplyFixAllCompleted(
                Applied: !dryRun && written.Count > 0,
                DryRun: dryRun,
                DiagnosticId: diagnosticId,
                FixTitle: result.FixTitle,
                EquivalenceKey: result.EquivalenceKey,
                DiagnosticsFound: result.DiagnosticsFound,
                FilesChanged: [.. changedFiles.Select(c => c.FilePath)],
                Changes: [.. changedFiles.Select(c => UnifiedDiff.Report(c.FilePath, c.OriginalContent, c.ModifiedContent))],
                Conflicts: conflicts,
                Message: conflictMessage,
                UnfixedDiagnostics: unfixed,
                Warning: warning);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolError.Faulted(ex);
        }
    }

    /// <summary>
    /// <paramref name="warning"/> followed by the dependencies whose package could not be loaded, if any: without
    /// their symbols the compiler can miss occurrences, so neither "none found" nor "all fixed" is certain.
    /// </summary>
    private static async Task<string?> AddLoadFailuresAsync(
        string? warning, ProjectSession session, string diagnosticId, CancellationToken cancellationToken)
    {
        if (await DependencyLoadFailures.DescribeAsync(session, cancellationToken) is not { } loadFailures)
            return warning;

        var incomplete = "Packages of dependencies could not be loaded, so the compilation is incomplete and " +
            $"occurrences of {diagnosticId} can be missing; fix the package cache and restart the server.\n{loadFailures}";
        return warning is null ? incomplete : $"{warning}\n{incomplete}";
    }

    /// <summary>
    /// The unfixed diagnostics of a real run. <see cref="FixAllResult.Unfixed"/> is in post-fix
    /// coordinates, which only exist on disk for files that were written (<paramref name="writtenPaths"/>)
    /// or not changed at all. For every change that was not written (skipped as a conflict, refused
    /// all-or-nothing, or rolled back) its residuals are dropped and its original diagnostics are
    /// reported instead. Paths compare with
    /// <see cref="ProjectScope.PathComparer"/>; duplicates (a residual the fallback could not fix that is
    /// also an original) are listed once.
    /// </summary>
    internal static IReadOnlyList<FixAllUnfixedDiagnostic> MergeUnfixed(
        FixAllResult result, IReadOnlyCollection<string> writtenPaths)
    {
        var written = new HashSet<string>(writtenPaths, ProjectScope.PathComparer);
        var unwritten = result.Changes.Where(c => !written.Contains(c.FilePath)).ToList();
        if (unwritten.Count == 0)
            return result.Unfixed;

        var unwrittenPaths = new HashSet<string>(unwritten.Select(c => c.FilePath), ProjectScope.PathComparer);
        return result.Unfixed
            .Where(d => !unwrittenPaths.Contains(d.FilePath))
            .Concat(unwritten.SelectMany(c => c.Diagnostics))
            .Distinct()
            .ToList();
    }
}
