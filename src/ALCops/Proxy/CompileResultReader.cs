using System.Text.Json;
using ALCops.Engine.Services;
using ModelContextProtocol.Protocol;

namespace ALCops.Mcp.Proxy;

/// <summary>
/// Takes the JSON out of almcp's <c>al_compile</c> result and has <see cref="CompileDiagnosticsParser"/> parse it, so
/// that the parser does not need the MCP SDK.
/// </summary>
internal static class CompileResultReader
{
    internal static (IReadOnlyList<RawCompileDiagnostic> Diagnostics, string? Message, bool Succeeded) Parse(CallToolResult result)
    {
        if (result.StructuredContent is JsonElement structured)
            return CompileDiagnosticsParser.Parse(structured.GetRawText());

        foreach (var block in result.Content.OfType<TextContentBlock>())
        {
            var text = block.Text?.Trim();
            if (text is not null && text.StartsWith('{'))
            {
                try
                {
                    return CompileDiagnosticsParser.Parse(text);
                }
                catch (JsonException) { }
            }
        }

        var preview = string.Join('\n', result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        if (preview.Length > 200) preview = preview[..200];
        throw new InvalidOperationException($"almcp returned no JSON payload for al_compile: {preview}");
    }
}
