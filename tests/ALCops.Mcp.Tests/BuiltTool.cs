using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ALCops.Mcp.Services;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>What one run of <see cref="BuiltTool"/> wrote. <see cref="Answers"/> has one answer per request, in order.</summary>
internal sealed record BuiltToolRun(
    IReadOnlyList<JsonElement> Answers, IReadOnlyList<string> StandardOutput, string StandardError);

/// <summary>
/// Runs the built tool as a process and speaks MCP to it over stdio, as a client does. The test project copies the
/// tool's output, which the package is made from, to <c>built-tool</c>, so the CI version matrix has it as well.
/// </summary>
internal static class BuiltTool
{
    // A ceiling for a hung process, not an expectation.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    /// <summary>The startup hook that reports what the tool loads, and can write to its stdout.</summary>
    public static readonly string LoadProbe = Path.Combine(AppContext.BaseDirectory, "load-probe", "ALCops.Mcp.LoadProbe.dll");

    public static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "built-tool");

    /// <summary>
    /// Starts the tool without almcp and without provisioned analyzers, sends <paramref name="requests"/> one after
    /// the other, and ends its input, which is how a stdio client stops it. A line on stdout that is not JSON does
    /// not end the exchange: it is in <see cref="BuiltToolRun.StandardOutput"/> for the caller to judge. Fails when
    /// the tool does not answer every request and stop by itself. <paramref name="beforeRequest"/> gets the number of
    /// every request, from 1, before it is sent.
    /// </summary>
    public static async Task<BuiltToolRun> RunAsync(
        string devToolsFolder, IReadOnlyList<(string Method, object Params)> requests,
        IReadOnlyDictionary<string, string>? environment = null, Action<int>? beforeRequest = null)
    {
        Assert.True(File.Exists(Path.Combine(Folder, "ALCops.Mcp.dll")), $"The build did not copy the tool to {Folder}.");

        var startInfo = new ProcessStartInfo(DotnetHost.Resolve())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Folder,
        };
        string[] arguments =
        [
            Path.Combine(Folder, "ALCops.Mcp.dll"),
            "--no-proxy", "--alcops-analyzers", "off", "--devtools-path", devToolsFolder,
        ];
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            startInfo.Environment[name] = value;

        var answers = new List<JsonElement>();
        var standardOutput = new List<string>();
        var stopped = false;

        using var cancellation = new CancellationTokenSource(Timeout);
        using var process = Process.Start(startInfo)!;
        var standardError = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await ExchangeAsync();
            await process.WaitForExitAsync(cancellation.Token);
            stopped = true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // The tool is gone or hangs. The assertion below fails then, with what it wrote.
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        await process.WaitForExitAsync(CancellationToken.None);
        var log = await standardError;
        Assert.True(stopped && process.ExitCode == 0,
            $"The tool did not answer every request and stop by itself (exit code {process.ExitCode}).\n" +
            $"Its stdout:\n{string.Join('\n', standardOutput)}\nIts stderr:\n{log}");

        return new BuiltToolRun(answers, standardOutput, log);

        async Task ExchangeAsync()
        {
            await SendAsync(new
            {
                jsonrpc = "2.0",
                id = 0,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-06-18",
                    capabilities = new { },
                    clientInfo = new { name = "built-tool-tests", version = "1.0" },
                },
            });
            await ReadAnswerAsync(0);
            await SendAsync(new { jsonrpc = "2.0", method = "notifications/initialized" });

            for (var id = 1; id <= requests.Count; id++)
            {
                var (method, parameters) = requests[id - 1];
                beforeRequest?.Invoke(id);
                await SendAsync(new { jsonrpc = "2.0", id, method, @params = parameters });
                answers.Add(await ReadAnswerAsync(id));
            }

            process.StandardInput.Close();
            while (await process.StandardOutput.ReadLineAsync(cancellation.Token) is { } line)
                standardOutput.Add(line);
        }

        async Task SendAsync(object message)
        {
            await process.StandardInput.WriteAsync((JsonSerializer.Serialize(message) + "\n").AsMemory(), cancellation.Token);
            await process.StandardInput.FlushAsync(cancellation.Token);
        }

        async Task<JsonElement> ReadAnswerAsync(int id)
        {
            while (await process.StandardOutput.ReadLineAsync(cancellation.Token) is { } line)
            {
                standardOutput.Add(line);
                if (TryParseMessage(line, out var message)
                    && message.TryGetProperty("id", out var messageId) && messageId.GetInt32() == id)
                {
                    return message; // anything else is a notification, or not part of the protocol
                }
            }

            throw new EndOfStreamException($"The tool closed its output before it answered request {id}.");
        }
    }

    /// <summary>Fails when a line on stdout, the protocol channel, is not a JSON-RPC message.</summary>
    public static void AssertOnlyProtocolOnStdout(BuiltToolRun run)
    {
        var foreign = run.StandardOutput.Where(line => !TryParseMessage(line, out _)).ToList();
        Assert.True(foreign.Count == 0,
            $"{foreign.Count} line(s) on stdout are not JSON-RPC messages:\n{string.Join('\n', foreign)}");
    }

    private static bool TryParseMessage(string line, out JsonElement message)
    {
        message = default;
        try
        {
            message = JsonSerializer.Deserialize<JsonElement>(line);
        }
        catch (JsonException)
        {
            return false;
        }

        return message.ValueKind == JsonValueKind.Object
            && message.TryGetProperty("jsonrpc", out var version) && version.ValueEquals("2.0");
    }
}
