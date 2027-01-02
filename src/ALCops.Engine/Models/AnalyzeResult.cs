namespace ALCops.Engine.Models;

internal record AnalyzeDiagnostic(
    string? FilePath,
    int? Line,
    int? Column,
    string Id,
    string Severity,
    string Message,
    string Analyzer,
    bool HasFix);

internal record AnalyzeSummary(
    IReadOnlyDictionary<string, int> BySeverity,
    IReadOnlyDictionary<string, int> ByAnalyzer);

internal record AnalyzeResult(
    string Project,
    int Count,
    int TotalCount,
    bool Truncated,
    AnalyzeSummary Summary,
    IReadOnlyList<AnalyzeDiagnostic> Diagnostics,
    IReadOnlyList<string>? Warnings);
