using System.Text.Json;
using Xunit;

namespace ALCops.Mcp.Tests.Contracts;

/// <summary>
/// Pins what a client of protocol 2026-07-28 gets. That version has no <c>initialize</c>: the client sends its
/// version and capabilities in the <c>_meta</c> of every request, and the server says who it is in the
/// <c>_meta</c> of every result.
/// </summary>
public sealed class PerRequestProtocolWireTests
{
    private const string RequestMeta =
        """{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{},"io.modelcontextprotocol/clientInfo":{"name":"snapshot","version":"1.0"}}""";

    [Fact]
    public async Task ServerDiscover_ListsProtocol20260728()
    {
        await using var server = new WireServer();

        var result = await RequestAsync(server, "server/discover", $$"""{"_meta":{{RequestMeta}}}""");

        Assert.Contains("2026-07-28", result.GetProperty("supportedVersions").EnumerateArray().Select(v => v.GetString()));
        AssertServerInfo(result);
    }

    [Fact]
    public async Task ToolsList_WithoutInitialize_CarriesTheServerInfo()
    {
        await using var server = new WireServer();

        var result = await RequestAsync(server, "tools/list", $$"""{"_meta":{{RequestMeta}}}""");

        Assert.Equal(5, result.GetProperty("tools").GetArrayLength());
        AssertServerInfo(result);
    }

    [Fact]
    public async Task ToolsCall_WithoutInitialize_CarriesTheServerInfo()
    {
        await using var server = new WireServer();

        // A folder that does not exist: the tool itself answers, and no project has to be loaded.
        var result = await RequestAsync(server, "tools/call",
            $$"""{"name":"get_fixes","arguments":{"projectPath":"does-not-exist","filePath":"a.al","diagnosticId":"LC0001","line":1,"column":1},"_meta":{{RequestMeta}}}""");

        var text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.Equal("Invalid", JsonSerializer.Deserialize<JsonElement>(text).GetProperty("error").GetString());
        AssertServerInfo(result);
    }

    private static async Task<JsonElement> RequestAsync(WireServer server, string method, string parameters)
    {
        await server.SendAsync($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{parameters}}}""");
        return WireServer.Result(await server.ReadResponseAsync(1));
    }

    private static void AssertServerInfo(JsonElement result)
    {
        var serverInfo = result.GetProperty("_meta").GetProperty("io.modelcontextprotocol/serverInfo");
        Assert.Equal("alcops", serverInfo.GetProperty("name").GetString());
        Assert.True(Version.TryParse(serverInfo.GetProperty("version").GetString(), out _), $"Not a version: {serverInfo}");
    }
}
