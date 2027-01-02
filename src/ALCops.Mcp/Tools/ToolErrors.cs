using System.Text.Json;
using ALCops.Mcp.Models;
using ModelContextProtocol.Protocol;

namespace ALCops.Mcp.Tools;

/// <summary>
/// Translates a <see cref="ToolError"/> into the result of a native tool; the only place that does. Every result has
/// <see cref="CallToolResult.IsError"/> set and carries the envelope as its single text block, so a client
/// that hides error results still has the full message.
/// </summary>
internal static class ToolErrors
{
    internal static CallToolResult From(ToolError error) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(error, JsonDefaults.Options) }]
    };

    // Until every tool translates an operation.
    internal static CallToolResult Invalid(string message) => From(ToolError.Invalid(message));

    internal static CallToolResult NotFound(
        FixNotFoundReason reason, string message, string? filePath = null, string? diagnosticId = null,
        IReadOnlyList<CodeFixInfo>? candidates = null, string? detail = null) =>
        From(ToolError.NotFound(reason, message, filePath, diagnosticId, candidates, detail));

    internal static CallToolResult Ambiguous(
        string message, IReadOnlyList<CodeFixInfo> candidates, string? filePath = null, string? diagnosticId = null) =>
        From(ToolError.Ambiguous(message, candidates, filePath, diagnosticId));

    internal static CallToolResult Stale(string filePath, string? diagnosticId, string message) =>
        From(ToolError.Stale(filePath, diagnosticId, message));

    internal static CallToolResult Unavailable(string reason, string message, string? detail = null) =>
        From(ToolError.Unavailable(reason, message, detail));

    internal static CallToolResult Faulted(Exception ex) => From(ToolError.Faulted(ex));

    internal static CallToolResult Faulted(
        string reason, string message, string? filePath = null, string? diagnosticId = null, string? detail = null) =>
        From(ToolError.Faulted(reason, message, filePath, diagnosticId, detail));
}
