using System.Text.Json;
using ALCops.Engine;
using ALCops.Engine.Models;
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
}
