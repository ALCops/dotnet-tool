using ALCops.Engine.Models;

namespace ALCops.Engine.Services.Operations;

/// <summary>Lists the rules of the analyzers that a project configures.</summary>
internal static class ListRulesOperation
{
    internal static async Task<OperationResult<ListRulesResult>> RunAsync(
        ProjectAnalyzerResolver analyzerResolver,
        WorkspaceStartupResolver workspaceResolver,
        string? projectPath,
        string? copFilter,
        string? analyzers,
        bool verbose,
        CancellationToken cancellationToken)
    {
        try
        {
            // No projectPath: fall back to the project discovered at startup, the same one the proxied
            // MS tools operate on. There is no project-independent rule list any more — analyzers are
            // whatever the project configures. An explicit projectPath must be one of the startup
            // projects, exactly as for analyze.
            var project = ProjectScope.Resolve(workspaceResolver.Config, projectPath, out var invalidMessage);
            if (project is null)
                return ToolError.Invalid(invalidMessage!);

            var analyzerSpecs = AnalyzerSpec.ParseJsonArray(analyzers);
            var provider = await analyzerResolver.ResolveAsync(project, analyzerSpecs, cancellationToken);
            var warnings = provider.Warnings.Count > 0 ? provider.Warnings : null;

            var descriptors = provider.GetAllDescriptors();

            var filtered = descriptors.Values
                .Select(d => (Descriptor: d, CopName: provider.GetCopName(d.Id)))
                .Where(r => copFilter is null || r.CopName.Equals(copFilter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Descriptor.Id);

            if (verbose)
            {
                return new VerboseRuleList(
                    [.. filtered.Select(r => new RuleInfo(
                        Id: r.Descriptor.Id,
                        Title: r.Descriptor.Title.ToString(),
                        Description: r.Descriptor.Description.ToString(),
                        Severity: r.Descriptor.DefaultSeverity.ToString(),
                        Category: r.Descriptor.Category,
                        CopName: r.CopName,
                        HasCodeFix: provider.HasCodeFix(r.Descriptor.Id),
                        HelpUri: r.Descriptor.HelpLinkUri))],
                    warnings);
            }

            return new CompactRuleList(
                [.. filtered.Select(r => new RuleSummary(r.Descriptor.Id, r.Descriptor.Title.ToString(), r.CopName))],
                warnings);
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
