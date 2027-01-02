using System.ComponentModel;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ALCops.Mcp.Tools;

[McpServerToolType]
internal sealed class ListRulesTool
{
    [McpServerTool(Name = "list_rules", Title = ToolDescriptions.ListRulesTitle,
        ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("List available analyzer rules. Rules come from the analyzers the project configures via al.codeAnalyzers — nothing is bundled. By default returns a compact list (ID, title, cop name). Use verbose=true for full metadata including description, severity, category, help URI, and code fix availability.")]
    public static async Task<CallToolResult> ListRules(
        ProjectAnalyzerResolver analyzerResolver,
        WorkspaceStartupResolver workspaceResolver,
        [Description("Optional: absolute path to one of the AL project folders this server was started with. Defaults to the project discovered at startup.")] string? projectPath = null,
        [Description("Filter rules by cop name (e.g., 'LinterCop', 'ApplicationCop', 'CodeCop'). Leave empty for all cops.")] string? copFilter = null,
        [Description("Optional: JSON array of analyzer specs (e.g., '[\"${CodeCop}\",\"${UICop}\"]'). If omitted, auto-discovers from .vscode/settings.json.")] string? analyzers = null,
        [Description("Return full rule metadata (description, severity, category, helpUri, hasCodeFix). Default: false.")] bool verbose = false,
        CancellationToken cancellationToken = default) =>
        ToolResults.From(await ListRulesOperation.RunAsync(
            analyzerResolver, workspaceResolver, projectPath, copFilter, analyzers, verbose, cancellationToken));
}
