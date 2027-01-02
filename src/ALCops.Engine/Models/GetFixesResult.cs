namespace ALCops.Engine.Models;

/// <summary>Success result of <c>get_fixes</c>. <see cref="Fixes"/> is never empty.</summary>
internal record GetFixesResult(
    string DiagnosticId,
    string FilePath,
    int Line,
    int Column,
    IReadOnlyList<CodeFixInfo> Fixes);
