using System.ComponentModel;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ALCops.Mcp.Tools;

[McpServerToolType]
internal sealed class ApplyFixAllTool
{
    [McpServerTool(Name = "apply_fix_all", Title = ToolDescriptions.ApplyFixAllTitle,
        ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false),
     Description("Apply a code fix to every occurrence of a diagnostic rule across a project (or a single file). " +
        "Runs analysis once, then fixes all matches for that rule ID in one pass — like VS Code's 'Fix all in workspace'. " +
        "Writes changed files directly to disk unless dryRun is true. " +
        "changes lists exactly the files in filesChanged (every computed change on a dry run, the written files otherwise, none after a rolled-back batch, except files the rollback could not restore, which stay in filesChanged), " +
        "each with a hunks-only unified diff (3 context lines; diff cut at 200 KB (200 × 1024 characters) per file with truncated: true); conflicts carry no diff. " +
        "If the rule offers more than one distinct fix and no equivalenceKey is given, returns the error Ambiguous whose candidates " +
        "list each fix's equivalenceKey, title and providerName; pass one equivalenceKey verbatim. " +
        "Zero occurrences is a success (applied: false, diagnosticsFound: 0), except a rule the project ruleset suppresses (NotFound with reason SuppressedByRuleset) or one no loaded analyzer reports (NotFound with reason NoAnalyzerForRule). " +
        "Every file the fix changes is written, including side edits to files without an occurrence. A fix that adds, removes or renames files, or edits a file outside the project, is NotFound with reason UnsupportedFix and nothing is written. " +
        "Changed project files are re-read from disk first. Files that change on disk while the fix is being computed " +
        "(or that cannot be read, or are not valid in their detected encoding) " +
        "are left untouched and listed in 'conflicts' (each with a 'kind') and their diagnostics remain in 'unfixedDiagnostics' (positions as analysed, so they may have shifted if the file was edited); the other files are still written. " +
        "A fix-all whose changes include side edits to files without an occurrence is written all or none: if any file has a phase-1 conflict, nothing is written. " +
        "If a write fails, every file written in this call is restored (unless it was edited since) and all of them are listed in 'conflicts'. " +
        ToolDescriptions.VerifyAfterWrite)]
    public static async Task<CallToolResult> ApplyFixAll(
        ProjectSessionManager sessionManager,
        CodeFixRunner codeFixRunner,
        ProjectAnalyzerResolver analyzerResolver,
        GuardedFileWriter fileWriter,
        [Description("Absolute path to the AL project folder (must contain app.json).")] string projectPath,
        [Description("The diagnostic rule ID to fix everywhere (e.g., 'AC0018', 'LC0001'). Exactly one rule per call.")] string diagnosticId,
        [Description("Fix scope: 'project' (default, every file in the project) or 'document' (a single file, requires filePath). " +
            "There is no separate 'workspace' scope — each loaded AL project is already the whole workspace.")] string scope = "project",
        [Description("Absolute path to a single .al file. Required when scope='document'; ignored (with a warning) when scope='project'.")] string? filePath = null,
        [Description("Equivalence key of the fix to apply (from get_fixes results). Required only if the rule offers more than one distinct fix; omit otherwise.")] string? equivalenceKey = null,
        [Description("Optional: JSON array of analyzer specs (e.g., '[\"${CodeCop}\",\"${UICop}\"]'). If omitted, auto-discovers from .vscode/settings.json.")] string? analyzers = null,
        [Description("If true, computes and reports the changes without writing to disk. Default: false.")] bool dryRun = false,
        CancellationToken cancellationToken = default) =>
        ToolResults.From(await ApplyFixAllOperation.RunAsync(
            sessionManager, codeFixRunner, analyzerResolver, fileWriter,
            projectPath, diagnosticId, scope, filePath, equivalenceKey, analyzers, dryRun, cancellationToken));
}
