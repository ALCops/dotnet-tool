using ALCops.Mcp.Services;
using Xunit;

namespace ALCops.Mcp.Tests.Contracts;

/// <summary>
/// Pins the server's answer to <c>initialize</c>. A client of an older protocol version learns the server's
/// version from it (D23); protocol 2026-07-28 has no <c>initialize</c>, so asking for it there is an error.
/// </summary>
public sealed class InitializeWireTests
{
    /// <summary>The MCP error for a protocol version the server does not support.</summary>
    private const int UnsupportedProtocolVersion = -32022;

    [Fact]
    public async Task Initialize_WithProtocol20251125_AnswersThatVersionAndTheServerInfo()
    {
        await using var server = new WireServer();

        var result = WireServer.Result(await server.InitializeAsync("2025-11-25"));

        Assert.Equal("2025-11-25", result.GetProperty("protocolVersion").GetString());
        var version = typeof(McpHost).Assembly.GetName().Version!.ToString(4);
        Assert.Equal($$"""{"name":"alcops","version":"{{version}}"}""", result.GetProperty("serverInfo").GetRawText());
    }

    // The SDK compares versions as text, so a version it does not know but that sorts later is refused as well.
    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2027-01-01")]
    public async Task Initialize_WithProtocol20260728OrLater_IsAnError(string protocolVersion)
    {
        await using var server = new WireServer();

        var response = await server.InitializeAsync(protocolVersion);

        Assert.True(response.TryGetProperty("error", out var error), $"Expected an error: {response}");
        Assert.Equal(UnsupportedProtocolVersion, error.GetProperty("code").GetInt32());
    }
}
