using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests.Spikes.EditHost;

/// <summary>
/// Runs <c>edit-host.cjs</c>, the throwaway Node server of spike b, as a child process. Disposing kills
/// it; the server also ends by itself when its stdin closes, so a crashed test run leaves no Node
/// process behind.
/// </summary>
internal sealed class NodeServer : IDisposable
{
    public const string TokenVariable = "ALCOPS_SPIKE_TOKEN";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    private readonly Process _process;

    private NodeServer(Process process, JsonObject outcome)
    {
        _process = process;
        Outcome = outcome;
    }

    /// <summary>The absolute path of <c>node</c>, or null when it isn't on PATH.</summary>
    public static string? NodePath { get; } = FindOnPath(OperatingSystem.IsWindows() ? "node.exe" : "node");

    /// <summary>What the server printed once it was listening, or once listening failed.</summary>
    public JsonObject Outcome { get; }

    public bool IsListening => (string?)Outcome["event"] == "listening";

    /// <summary>Starts a server on <paramref name="endpoint"/>, which Node gets as it is, and requires that it listens.</summary>
    public static async Task<NodeServer> ListenAsync(
        string endpoint, ITestOutputHelper output, string? token = null, string? workingDirectory = null)
    {
        var server = await TryListenAsync(endpoint, output, token, workingDirectory);
        if (server.IsListening)
            return server;

        server.Dispose();
        throw new InvalidOperationException($"Node does not listen on {endpoint}: {server.Outcome.ToJsonString()}");
    }

    /// <summary>As <see cref="ListenAsync"/>, but a failure to listen is in <see cref="Outcome"/>.</summary>
    public static async Task<NodeServer> TryListenAsync(
        string endpoint, ITestOutputHelper output, string? token = null, string? workingDirectory = null)
    {
        var startInfo = new ProcessStartInfo(NodePath!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (workingDirectory is not null)
            startInfo.WorkingDirectory = workingDirectory;
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Spikes", "EditHost", "edit-host.cjs"));
        startInfo.ArgumentList.Add(endpoint);
        if (token is not null)
            startInfo.Environment[TokenVariable] = token;

        var process = Process.Start(startInfo)!;
        try
        {
            var stderr = process.StandardError.ReadToEndAsync();
            var line = await process.StandardOutput.ReadLineAsync().WaitAsync(StartTimeout)
                ?? throw new InvalidOperationException($"The Node server printed nothing: {await stderr}");
            output.WriteLine($"node: {line}");
            return new NodeServer(process, JsonNode.Parse(line)!.AsObject());
        }
        catch
        {
            Stop(process);
            throw;
        }
    }

    /// <summary>Ends the process without a chance to clean up: SIGKILL on Unix, TerminateProcess on Windows.</summary>
    public void Kill()
    {
        _process.Kill();
        _process.WaitForExit();
    }

    public Task WaitForExitAsync() => _process.WaitForExitAsync().WaitAsync(StartTimeout);

    public void Dispose() => Stop(_process);

    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit();
        }

        process.Dispose();
    }

    private static string? FindOnPath(string fileName) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => Path.Combine(folder.Trim('"'), fileName))
            .FirstOrDefault(File.Exists);
}

/// <summary>Skips when <c>node</c> isn't on PATH.</summary>
internal class NodeFactAttribute : FactAttribute
{
    public NodeFactAttribute()
    {
        if (NodeServer.NodePath is null)
            Skip = "node is not on PATH.";
    }
}

/// <summary>A fact about Unix sockets on Linux and macOS: skips on Windows, and without <c>node</c>.</summary>
internal sealed class UnixNodeFactAttribute : NodeFactAttribute
{
    public UnixNodeFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "Only on Linux and macOS: Windows uses a named pipe.";
    }
}

/// <summary>A fact about named pipes on Windows: skips elsewhere, and without <c>node</c>.</summary>
internal sealed class WindowsNodeFactAttribute : NodeFactAttribute
{
    public WindowsNodeFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Only on Windows: Linux and macOS use a Unix socket.";
    }
}
