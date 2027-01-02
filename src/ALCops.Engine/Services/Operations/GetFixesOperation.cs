using ALCops.Engine.Models;

namespace ALCops.Engine.Services.Operations;

/// <summary>Lists the code fixes for the diagnostic at a position.</summary>
internal static class GetFixesOperation
{
    internal static async Task<OperationResult<GetFixesResult>> RunAsync(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        ProjectAnalyzerResolver analyzerResolver,
        string projectPath,
        string filePath,
        string diagnosticId,
        int line,
        int column,
        string? analyzers,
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
            var analyzerSet = await analyzerResolver.ResolveAsync(projectPath, analyzerSpecs, cancellationToken);

            var lookup = await codeFixRunner.GetFixesAsync(
                session, filePath, diagnosticId, line, column, analyzerSet, cancellationToken);

            if (lookup.NotFoundReason is { } reason)
            {
                return ToolError.NotFound(reason,
                    ToolError.NotFoundMessage(reason, diagnosticId, filePath, line, column),
                    filePath, diagnosticId,
                    detail: await DependencyLoadFailures.DescribeAsync(session, reason, cancellationToken));
            }

            return new GetFixesResult(diagnosticId, filePath, line, column, lookup.Fixes);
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
}
