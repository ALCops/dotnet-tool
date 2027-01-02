using ALCops.Engine.Models;

namespace ALCops.Engine.Services.Operations;

/// <summary>Applies one code fix to the diagnostic at a position and writes the files it changes.</summary>
internal static class ApplyFixOperation
{
    internal static Task<OperationResult<ApplyFixResult>> RunAsync(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        ProjectAnalyzerResolver analyzerResolver,
        GuardedFileWriter fileWriter,
        string projectPath,
        string filePath,
        string diagnosticId,
        int line,
        int column,
        string? equivalenceKey,
        string? analyzers,
        bool dryRun,
        CancellationToken cancellationToken) =>
        RunAsync(
            sessionManager, codeFixRunner,
            async (path, specs, ct) => await analyzerResolver.ResolveAsync(path, specs, ct),
            fileWriter, projectPath, filePath, diagnosticId, line, column, equivalenceKey, analyzers, dryRun, cancellationToken);

    /// <summary>
    /// The operation with analyzer resolution passed in, so that tests can substitute an
    /// <see cref="IAnalyzerProvider"/> (e.g. one with test-only fix providers). Hosts use the other overload.
    /// </summary>
    internal static async Task<OperationResult<ApplyFixResult>> RunAsync(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        Func<string, IReadOnlyList<string>?, CancellationToken, Task<IAnalyzerProvider>> resolveAnalyzers,
        GuardedFileWriter fileWriter,
        string projectPath,
        string filePath,
        string diagnosticId,
        int line,
        int column,
        string? equivalenceKey,
        string? analyzers,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!ProjectScope.RequireProjectFolder(projectPath, out var invalidMessage))
                return ToolError.Invalid(invalidMessage!);

            if (!ProjectScope.TryNormalizePath(filePath, trimTrailingSeparator: false, out var fullFilePath, out var invalidFilePath, "filePath"))
                return ToolError.Invalid(invalidFilePath!);
            filePath = fullFilePath;

            var session = await sessionManager.GetOrLoadProjectAsync(projectPath, cancellationToken);

            var analyzerSpecs = AnalyzerSpec.ParseJsonArray(analyzers);
            var analyzerSet = await resolveAnalyzers(projectPath, analyzerSpecs, cancellationToken);

            var outcome = await codeFixRunner.ApplyFixAsync(
                session, filePath, diagnosticId, line, column, equivalenceKey, analyzerSet, cancellationToken);

            if (outcome.Status == FixApplyStatus.Ambiguous)
            {
                return ToolError.Ambiguous(
                    $"{diagnosticId} has {outcome.Candidates.Count} distinct fixes. Pass one candidate's equivalenceKey verbatim.",
                    outcome.Candidates, filePath, diagnosticId);
            }

            if (outcome.NotFoundReason is { } reason)
            {
                return ToolError.NotFound(reason,
                    outcome.MessageOverride
                        ?? ToolError.NotFoundMessage(reason, diagnosticId, filePath, line, column, equivalenceKey),
                    filePath, diagnosticId,
                    reason == FixNotFoundReason.NoFixForEquivalenceKey ? outcome.Candidates : null,
                    detail: await DependencyLoadFailures.DescribeAsync(session, reason, cancellationToken));
            }

            var fix = outcome.Fix!;

            if (!dryRun)
            {
                var writeError = fix.Changes.Count == 1
                    ? await WriteOneAsync(fileWriter, fix.Changes[0], diagnosticId, cancellationToken)
                    : await WriteAllOrNothingAsync(fileWriter, fix.Changes, diagnosticId, cancellationToken);
                if (writeError is not null)
                    return writeError;
            }

            return new ApplyFixResult(
                Applied: !dryRun,
                DryRun: dryRun,
                DiagnosticId: diagnosticId,
                FixTitle: fix.FixTitle,
                EquivalenceKey: fix.EquivalenceKey,
                FilePath: filePath,
                Changes: [.. fix.Changes.Select(c => UnifiedDiff.Report(c.FilePath, c.OriginalContent, c.ModifiedContent))]);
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

    /// <summary>The single-file write: <c>Stale</c> on a stale file, <c>Faulted</c> with the kind otherwise.</summary>
    private static async Task<ToolError?> WriteOneAsync(
        GuardedFileWriter fileWriter, DocumentChange change, string diagnosticId, CancellationToken cancellationToken)
    {
        FileWriteConflict? conflict;
        try
        {
            conflict = await fileWriter.WriteIfUnchangedAsync(
                change.FilePath, change.OriginalContent, change.ModifiedContent, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Warning: {change.FilePath} could not be written: {ex.Message}");
            return ToolError.Faulted(FileWriteConflictKind.WriteFailed,
                $"{change.FilePath} could not be written ({ex.GetType().Name}: {ex.Message}); the file is unchanged.",
                change.FilePath, diagnosticId, detail: ex.GetType().FullName);
        }

        if (conflict is null)
            return null;

        Console.Error.WriteLine($"Warning: {conflict.Message}");
        return conflict.Kind == FileWriteConflictKind.StaleFile
            ? ToolError.Stale(conflict.FilePath, diagnosticId, conflict.Message)
            : ToolError.Faulted(conflict.Kind, conflict.Message, conflict.FilePath, diagnosticId);
    }

    /// <summary>
    /// A fix that edits several files: all of them are written or none. A stale file is <c>Stale</c>
    /// (the message names every stale file); any other phase-1 conflict is <c>Faulted</c> with its kind;
    /// a failed commit, after the rollback, is <c>Faulted</c> / <c>WriteFailed</c> with the writer's message.
    /// </summary>
    private static async Task<ToolError?> WriteAllOrNothingAsync(
        GuardedFileWriter fileWriter, IReadOnlyList<DocumentChange> changes, string diagnosticId, CancellationToken cancellationToken)
    {
        var batch = await fileWriter.WriteAllIfUnchangedAsync(
            [.. changes.Select(c => new PendingWrite(c.FilePath, c.OriginalContent, c.ModifiedContent))],
            cancellationToken, allOrNothing: true);

        foreach (var conflict in batch.StaleConflicts.Concat(batch.RolledBack))
            Console.Error.WriteLine($"Warning: {conflict.Message}");

        var stale = batch.StaleConflicts.Where(c => c.Kind == FileWriteConflictKind.StaleFile).ToList();
        if (stale.Count > 0)
        {
            return ToolError.Stale(stale[0].FilePath, diagnosticId,
                $"The fix edits {changes.Count} files and {string.Join(", ", stale.Select(c => c.FilePath))} " +
                "changed on disk (or was deleted) after the fix was computed; nothing was written. Re-run apply_fix.");
        }

        if (batch.StaleConflicts.Count > 0)
        {
            var first = batch.StaleConflicts[0];
            return ToolError.Faulted(first.Kind,
                $"{first.Message} The fix edits {changes.Count} files; none was written.",
                first.FilePath, diagnosticId);
        }

        if (batch.FailureMessage is not null)
        {
            var failed = batch.RolledBack.FirstOrDefault(c => c.Kind == FileWriteConflictKind.WriteFailed);
            return ToolError.Faulted(FileWriteConflictKind.WriteFailed, batch.FailureMessage,
                failed?.FilePath, diagnosticId);
        }

        return null;
    }
}
