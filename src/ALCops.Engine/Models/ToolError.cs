using System.Text.Json.Serialization;

namespace ALCops.Engine.Models;

/// <summary>
/// The single error envelope of every operation and native tool (with <c>isError: true</c> in MCP). Build one only
/// with the factory methods, which keep the fields of an error the same everywhere. Only
/// <see cref="Error"/> and <see cref="Message"/> are always present; the optional fields are omitted
/// when null. The parameter order is the JSON key order.
/// </summary>
internal sealed record ToolError(
    string Error,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CodeFixInfo>? Candidates = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FilePath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DiagnosticId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null)
{
    /// <summary>The arguments are unusable as given.</summary>
    internal static ToolError Invalid(string message) =>
        new(ToolErrorCode.Invalid, message);

    /// <summary>
    /// Nothing matched; <paramref name="reason"/> is written by name. <paramref name="detail"/> names the
    /// dependencies that could not be loaded (<c>DependencyLoadFailures</c>).
    /// </summary>
    internal static ToolError NotFound(
        FixNotFoundReason reason,
        string message,
        string? filePath = null,
        string? diagnosticId = null,
        IReadOnlyList<CodeFixInfo>? candidates = null,
        string? detail = null) =>
        new(ToolErrorCode.NotFound, message, reason.ToString(), candidates, filePath, diagnosticId, detail);

    /// <summary>Several distinct fixes apply; the caller has to pick one of <paramref name="candidates"/>.</summary>
    internal static ToolError Ambiguous(
        string message,
        IReadOnlyList<CodeFixInfo> candidates,
        string? filePath = null,
        string? diagnosticId = null) =>
        new(ToolErrorCode.Ambiguous, message, Candidates: candidates, FilePath: filePath, DiagnosticId: diagnosticId);

    /// <summary>The file changed or was deleted after the fix was computed; nothing was written.</summary>
    internal static ToolError Stale(string filePath, string? diagnosticId, string message) =>
        new(ToolErrorCode.Stale, message, FilePath: filePath, DiagnosticId: diagnosticId);

    /// <summary>A dependency is down; <paramref name="reason"/> is an <see cref="UnavailableReason"/> value.</summary>
    internal static ToolError Unavailable(string reason, string message, string? detail = null) =>
        new(ToolErrorCode.Unavailable, message, reason, Detail: detail);

    /// <summary>An unexpected exception: <c>message</c> is its message, <c>detail</c> its full type name.</summary>
    internal static ToolError Faulted(Exception ex) =>
        new(ToolErrorCode.Faulted, ex.Message, Detail: ex.GetType().FullName);

    /// <summary>A refused or failed write; <paramref name="reason"/> is the <see cref="FileWriteConflictKind"/>.</summary>
    internal static ToolError Faulted(
        string reason,
        string message,
        string? filePath = null,
        string? diagnosticId = null,
        string? detail = null) =>
        new(ToolErrorCode.Faulted, message, reason, FilePath: filePath, DiagnosticId: diagnosticId, Detail: detail);

    /// <summary>
    /// The shared wording of a <see cref="ToolErrorCode.NotFound"/> message, so the three fix tools
    /// say the same thing for the same reason. <paramref name="line"/>/<paramref name="column"/> are
    /// null for apply_fix_all, which has no position.
    /// </summary>
    internal static string NotFoundMessage(
        FixNotFoundReason reason,
        string diagnosticId,
        string? filePath,
        int? line = null,
        int? column = null,
        string? equivalenceKey = null)
    {
        var at = line is null
            ? (filePath is null ? "in the project" : $"in {filePath}")
            : $"at {filePath}:{line}:{column}";

        return reason switch
        {
            FixNotFoundReason.NoFixProvider =>
                $"No code fix provider is registered for {diagnosticId} by the configured analyzers.",
            FixNotFoundReason.FileNotInProject =>
                $"{filePath} is not an .al file of this project.",
            FixNotFoundReason.NoAnalyzerForRule =>
                $"No loaded analyzer reports {diagnosticId}, so the diagnostic cannot be located. Check al.codeAnalyzers.",
            FixNotFoundReason.SuppressedByRuleset =>
                $"{diagnosticId} is suppressed by the project ruleset (action None); there is nothing to fix.",
            FixNotFoundReason.SuppressedByPragma =>
                $"{diagnosticId} {at} is suppressed by #pragma warning disable; there is nothing to fix.",
            FixNotFoundReason.NoDiagnosticAtPosition =>
                $"No {diagnosticId} {at}; re-run analyze and use its line/column.",
            FixNotFoundReason.NoFixForDiagnostic =>
                $"{diagnosticId} {at} was found, but no code fix applies to it.",
            FixNotFoundReason.UnsupportedFix =>
                $"{diagnosticId} {at} has a fix, but it adds, removes or renames files or projects, or edits a file outside the project, which this server cannot apply; apply it in VS Code or by hand.",
            FixNotFoundReason.NoFixForEquivalenceKey =>
                $"No fix for {diagnosticId} {at} has equivalence key '{equivalenceKey}'. Pass one candidate's equivalenceKey verbatim.",
            _ => $"No fix found for {diagnosticId} {at}.",
        };
    }
}

/// <summary>The fixed vocabulary of <see cref="ToolError.Error"/>.</summary>
internal static class ToolErrorCode
{
    /// <summary>The arguments are unusable as given; fix the call.</summary>
    public const string Invalid = "Invalid";
    /// <summary>Nothing matched; <c>reason</c> is a <see cref="FixNotFoundReason"/> name.</summary>
    public const string NotFound = "NotFound";
    /// <summary>Several distinct fixes apply; <c>candidates</c> lists them.</summary>
    public const string Ambiguous = "Ambiguous";
    /// <summary>The file changed or was deleted after the fix was computed; nothing was written.</summary>
    public const string Stale = "Stale";
    /// <summary>A dependency is down; <c>reason</c> is an <see cref="UnavailableReason"/> value.</summary>
    public const string Unavailable = "Unavailable";
    /// <summary>An unexpected exception, or a refused or failed write (<c>reason</c> = the write kind).</summary>
    public const string Faulted = "Faulted";
}

/// <summary>The <c>reason</c> values of an <see cref="ToolErrorCode.Unavailable"/> error.</summary>
internal static class UnavailableReason
{
    /// <summary>The server runs with <c>--no-proxy</c>.</summary>
    public const string NoProxy = "NoProxy";
    /// <summary>almcp is not in the DevTools directory.</summary>
    public const string AlmcpNotFound = "AlmcpNotFound";
    /// <summary>almcp failed to start, or has been stopped.</summary>
    public const string AlmcpNotReady = "AlmcpNotReady";
    /// <summary>The proxied call failed or almcp reported an error; <c>detail</c> carries the almcp text.</summary>
    public const string AlmcpCallFailed = "AlmcpCallFailed";
}
