using System.Text.Encodings.Web;
using System.Text.Json;
using Xunit;

namespace ALCops.Mcp.Tests.Contracts;

/// <summary>
/// Pins the native tools' <c>tools/list</c> answer (<c>--no-proxy</c>): every name, title, description, schema
/// and annotation, and the order. The proxied <c>al_*</c> tools are not pinned (WP08 removes them).
/// <see cref="ToolContractTests"/> looks at the registered tools; what the SDK adds or reorders on the way out
/// only shows here.
/// </summary>
public sealed class ToolsListWireTests
{
    // Relaxed escaping keeps quotes and apostrophes in the descriptions readable; how a character is escaped is
    // not part of the contract.
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A change here is a contract change: see <c>tests/README.md</c>.</summary>
    [Fact]
    public async Task ToolsList()
    {
        await using var server = new WireServer();
        WireServer.Result(await server.InitializeAsync("2025-06-18"));
        await server.SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await server.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        var result = WireServer.Result(await server.ReadResponseAsync(2));

        await Verify(JsonSerializer.Serialize(result, Indented));
    }
}
