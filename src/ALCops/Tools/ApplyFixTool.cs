using System.ComponentModel;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ALCops.Mcp.Tools;

[McpServerToolType]
internal sealed class ApplyFixTool
{
    [McpServerTool(Name = "apply_fix", Title = ToolDescriptions.ApplyFixTitle,
        ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false),
     Description("Apply a code fix to resolve a diagnostic. Changed project files are re-read from disk first. " +
        "Writes the fixed content to the file on disk unless dryRun is true or the file changed after the fix was computed; " +
        "returns { applied, dryRun, diagnosticId, fixTitle, equivalenceKey, filePath, changes } where equivalenceKey is the key that was applied, filePath is the diagnostic's file (a fix may edit other files only, so read changes, not filePath, to see what changed) and " +
        "changes lists every file the fix changes (or would change, on a dry run) with a hunks-only unified diff (3 context lines; diff cut at 200 KB (200 × 1024 characters) per file with truncated: true). " +
        "If a file changed after the fix was computed, nothing is written and the error Stale is returned (re-run). " +
        "A fix that edits several files writes all of them or none. A fix that adds, removes or renames files, or edits a file outside the project, is NotFound with reason UnsupportedFix and nothing is written. " +
        "A file that is not valid in its detected encoding (e.g. a Windows-1252 file read as UTF-8) is never re-encoded: " +
        "nothing is written and the error Faulted with reason UnsupportedEncoding is returned (reason ReadFailed if the file cannot be read, WriteFailed if the write fails). " +
        "equivalenceKey is optional: without it, the rule's single fix is applied, and if the rule offers more than one distinct fix the error Ambiguous is returned whose candidates " +
        "list each fix's equivalenceKey, title and providerName; pass one equivalenceKey verbatim. " +
        "When no fix matches, returns NotFound with a reason, the same as get_fixes; for NoFixForEquivalenceKey, candidates lists the keys that do apply. " +
        "The write is atomic and preserves the file's encoding and line endings. " +
        ToolDescriptions.VerifyAfterWrite)]
    public static async Task<CallToolResult> ApplyFix(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        ProjectAnalyzerResolver analyzerResolver,
        GuardedFileWriter fileWriter,
        [Description("Absolute path to the AL project folder (must contain app.json).")] string projectPath,
        [Description("Absolute path to the .al file containing the diagnostic.")] string filePath,
        [Description("The diagnostic rule ID (e.g., 'AC0018', 'LC0001').")] string diagnosticId,
        [Description("Line number of the diagnostic (1-based).")] int line,
        [Description("Column number of the diagnostic (1-based).")] int column,
        [Description("Optional: equivalence key of the fix to apply (from get_fixes or an Ambiguous error's candidates), verbatim. Needed only when the rule offers several distinct fixes.")] string? equivalenceKey = null,
        [Description("Optional: JSON array of analyzer specs (e.g., '[\"${CodeCop}\",\"${UICop}\"]'). If omitted, auto-discovers from .vscode/settings.json.")] string? analyzers = null,
        [Description("If true, computes and reports the changes without writing to disk. Default: false.")] bool dryRun = false,
        CancellationToken cancellationToken = default) =>
        ToolResults.From(await ApplyFixOperation.RunAsync(
            sessionManager, codeFixRunner, analyzerResolver, fileWriter,
            projectPath, filePath, diagnosticId, line, column, equivalenceKey, analyzers, dryRun, cancellationToken));
}
