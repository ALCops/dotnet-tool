using System.ComponentModel;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ALCops.Mcp.Tools;

[McpServerToolType]
internal sealed class GetFixesTool
{
    [McpServerTool(Name = "get_fixes", Title = ToolDescriptions.GetFixesTitle,
        ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Get available code fixes for a specific diagnostic at a location. " +
        "Returns { diagnosticId, filePath, line, column, fixes: [{ equivalenceKey, title, providerName }] }; " +
        "pass a fix's equivalenceKey verbatim to apply_fix (or apply_fix_all); the key is needed only when a rule offers several fixes, otherwise apply_fix can be called without it. fixes is never empty. " +
        "A listed fix can still be refused by apply_fix / apply_fix_all as NotFound with reason UnsupportedFix when it adds, removes or renames files or edits a file outside the project. " +
        "When nothing matches, returns the error NotFound with a reason: NoDiagnosticAtPosition (re-run analyze and use its line/column), " +
        "SuppressedByRuleset or SuppressedByPragma (nothing to fix), NoFixProvider, NoAnalyzerForRule, FileNotInProject or NoFixForDiagnostic.")]
    public static async Task<CallToolResult> GetFixes(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        ProjectAnalyzerResolver analyzerResolver,
        [Description("Absolute path to the AL project folder (must contain app.json).")] string projectPath,
        [Description("Absolute path to the .al file containing the diagnostic.")] string filePath,
        [Description("The diagnostic rule ID (e.g., 'AC0018', 'LC0001').")] string diagnosticId,
        [Description("Line number of the diagnostic (1-based).")] int line,
        [Description("Column number of the diagnostic (1-based).")] int column,
        [Description("Optional: JSON array of analyzer specs (e.g., '[\"${CodeCop}\",\"${UICop}\"]'). If omitted, auto-discovers from .vscode/settings.json.")] string? analyzers = null,
        CancellationToken cancellationToken = default) =>
        ToolResults.From(await GetFixesOperation.RunAsync(
            sessionManager, codeFixRunner, analyzerResolver,
            projectPath, filePath, diagnosticId, line, column, analyzers, cancellationToken));
}
