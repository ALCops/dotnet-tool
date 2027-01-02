using System.Text.Json;
using ALCops.Engine;
using ALCops.Engine.Services.Operations;
using ModelContextProtocol.Protocol;

namespace ALCops.Mcp.Tools;

/// <summary>
/// Translates what an operation returns into the result of a native tool. Errors go through <see cref="ToolErrors"/> only.
/// </summary>
internal static class ToolResults
{
    /// <summary>The answer of a tool that is the translation of an operation: everything such a tool does.</summary>
    internal static CallToolResult From<T>(OperationResult<T> result)
        where T : class =>
        result.Succeeded ? Ok(result.Value) : ToolErrors.From(result.Error);

    /// <summary>
    /// The payload serialized with <see cref="JsonDefaults.Options"/> as a single text block.
    /// <see cref="CallToolResult.IsError"/> is left unset: only errors set it.
    /// </summary>
    internal static CallToolResult Ok<T>(T payload) => new()
    {
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(payload, JsonDefaults.Options) }]
    };
}
