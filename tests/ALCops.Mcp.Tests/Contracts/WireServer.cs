using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using ALCops.Mcp.Services;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Xunit;

namespace ALCops.Mcp.Tests.Contracts;

/// <summary>
/// The server with <c>--no-proxy</c>, spoken to in raw JSON-RPC lines.
///
/// <para>It runs in-process on the SDK's stream transport, not as a child process. That is the class the stdio
/// transport derives from, so the framing, the serialization and the request handlers are the ones a client of
/// the tool gets, while the version matrix's swapped DevTools DLLs are used and no process can outlive the test.
/// The client side is plain lines instead of the SDK's client, which would drop every field it does not
/// know.</para>
/// </summary>
internal sealed class WireServer : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly CancellationTokenSource cancellation = new(Timeout);
    private readonly Pipe toServer = new();
    private readonly Pipe fromServer = new();
    private readonly ServiceProvider provider;
    private readonly Stream input;
    private readonly StreamReader output;
    private readonly Task running;

    public WireServer()
    {
        // The server's own registration, with the stream transport where McpHost.RunAsync puts stdio. No host
        // runs, so nothing touches NuGet or almcp.
        var services = new ServiceCollection().AddLogging();
        McpHost.ConfigureServices(services, TestAnalyzers.ToolsLocator,
                ProxyOptions.Parse(["--no-proxy", "--alcops-analyzers", "off"]))
            .WithStreamServerTransport(toServer.Reader.AsStream(), fromServer.Writer.AsStream());
        provider = services.BuildServiceProvider();
        input = toServer.Writer.AsStream();
        output = new StreamReader(fromServer.Reader.AsStream(), Encoding.UTF8);
        running = provider.GetRequiredService<McpServer>().RunAsync(cancellation.Token);
    }

    public async Task SendAsync(string message)
    {
        await input.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"), cancellation.Token);
        await input.FlushAsync(cancellation.Token);
    }

    /// <summary>Sends <c>initialize</c> as request 1 and returns the whole answer.</summary>
    public async Task<JsonElement> InitializeAsync(string protocolVersion)
    {
        await SendAsync($$$$"""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"{{{{protocolVersion}}}}","capabilities":{},"clientInfo":{"name":"snapshot","version":"1.0"}}}""");
        return await ReadResponseAsync(1);
    }

    /// <summary>The whole answer to a request: the message with its <c>result</c> or <c>error</c>.</summary>
    public async Task<JsonElement> ReadResponseAsync(int id)
    {
        while (await output.ReadLineAsync(cancellation.Token) is { } line)
        {
            var message = JsonSerializer.Deserialize<JsonElement>(line);
            if (message.TryGetProperty("id", out var messageId) && messageId.GetInt32() == id)
                return message; // anything else is a notification
        }

        throw new EndOfStreamException($"The server closed its output before it answered request {id}.");
    }

    public static JsonElement Result(JsonElement response)
    {
        Assert.True(response.TryGetProperty("result", out var result), $"The request failed: {response}");
        return result;
    }

    /// <summary>Ends the input, which is how a stdio client stops the server, and waits for it to stop.</summary>
    public async ValueTask DisposeAsync()
    {
        await toServer.Writer.CompleteAsync();
        await running;
        output.Dispose();
        await input.DisposeAsync();
        await provider.DisposeAsync();
        cancellation.Dispose();
    }
}
