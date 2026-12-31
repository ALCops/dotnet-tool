using System.IO.Pipelines;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ALCops.Mcp.Services;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Xunit;

namespace ALCops.Mcp.Tests.Contracts;

/// <summary>
/// Pins the native tools' <c>tools/list</c> answer (<c>--no-proxy</c>): every name, title, description, schema
/// and annotation, and the order. The proxied <c>al_*</c> tools are not pinned (WP08 removes them).
/// <see cref="ToolContractTests"/> looks at the registered tools; what the SDK adds or reorders on the way out
/// only shows here.
///
/// <para>The server runs in-process on the SDK's stream transport, not as a child process. That is the class
/// the stdio transport derives from, so the framing, the serialization and the request handlers are the ones a
/// client of the tool gets, while the version matrix's swapped DevTools DLLs are used and no process can
/// outlive the test. The client side is plain JSON-RPC lines instead of the SDK's client, which would drop
/// every field it does not know.</para>
/// </summary>
[Collection(ToolContractCollection.Name)]
public sealed class ToolsListWireTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    // Relaxed escaping keeps quotes and apostrophes in the descriptions readable; how a character is escaped is
    // not part of the contract.
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A change here is a contract change: see <c>tests/README.md</c>.</summary>
    [ToolOrderFact]
    public async Task ToolsList()
    {
        var result = await RequestToolsListAsync();

        await Verify(JsonSerializer.Serialize(result, Indented));
    }

    private static async Task<JsonElement> RequestToolsListAsync()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var toServer = new Pipe();
        var fromServer = new Pipe();

        // The server's own registration, with the stream transport where McpHost.RunAsync puts stdio. No host
        // runs, so nothing touches NuGet or almcp.
        var services = new ServiceCollection().AddLogging();
        McpHost.ConfigureServices(services, TestAnalyzers.ToolsLocator,
                ProxyOptions.Parse(["--no-proxy", "--alcops-analyzers", "off"]))
            .WithStreamServerTransport(toServer.Reader.AsStream(), fromServer.Writer.AsStream());
        await using var provider = services.BuildServiceProvider();
        var running = provider.GetRequiredService<McpServer>().RunAsync(cancellation.Token);

        await using var input = toServer.Writer.AsStream();
        using var output = new StreamReader(fromServer.Reader.AsStream(), Encoding.UTF8);

        await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"snapshot","version":"1.0"}}}""");
        await ReadResultAsync(1);
        await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var result = await ReadResultAsync(2);

        // End of input is how a stdio client stops the server.
        await toServer.Writer.CompleteAsync();
        await running;
        return result;

        async Task SendAsync(string message)
        {
            await input.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"), cancellation.Token);
            await input.FlushAsync(cancellation.Token);
        }

        async Task<JsonElement> ReadResultAsync(int id)
        {
            while (await output.ReadLineAsync(cancellation.Token) is { } line)
            {
                var message = JsonSerializer.Deserialize<JsonElement>(line);
                if (!message.TryGetProperty("id", out var messageId) || messageId.GetInt32() != id)
                    continue; // a notification

                Assert.True(message.TryGetProperty("result", out var result), $"Request {id} failed: {line}");
                return result;
            }

            throw new EndOfStreamException($"The server closed its output before it answered request {id}.");
        }
    }

    /// <summary>
    /// Runs where the order of the tools is the one in the snapshot. ModelContextProtocol 0.9 lists them in the
    /// order of a <c>ConcurrentDictionary</c>, whose bucket count follows the processor count above its default
    /// capacity: measured, 1 to 37 processors all give one order, and 38, 40 and 48 give others.
    /// SDK 2.3 and later list the tools in the order of registration, so WP03 can make this a plain fact.
    /// </summary>
    private sealed class ToolOrderFactAttribute : FactAttribute
    {
        private const int MaxProcessors = 37;

        public ToolOrderFactAttribute()
        {
            if (Environment.ProcessorCount > MaxProcessors)
            {
                Skip = $"The MCP SDK orders the tools differently on more than {MaxProcessors} processors; " +
                    "set DOTNET_PROCESSOR_COUNT=4 to run this test.";
            }
        }
    }
}
