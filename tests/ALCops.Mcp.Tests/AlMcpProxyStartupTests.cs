using System.Diagnostics;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ALCops.Mcp.Proxy;
using ALCops.Mcp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Server;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>
/// The startup contract: <see cref="AlMcpProxyStartup"/> must hand control back to the host
/// immediately so the stdio MCP server can answer <c>initialize</c>, and everything that needs
/// almcp must go through <see cref="AlMcpProxy.Ready"/> instead of a blocked startup.
///
/// <para>Each test owns its own child process — the lifecycle is what is under test — but the class
/// shares the <c>almcp</c> collection so it never spawns children in parallel with
/// <see cref="AlMcpProxyTests"/>.</para>
/// </summary>
[Collection(AlMcpFixture.CollectionName)]
public sealed class AlMcpProxyStartupTests : IDisposable
{
    private const string DiagnosticsTool = "al_getdiagnostics";
    private const string ToolListChanged = "notifications/tools/list_changed";

    // The start logs these just before it launches the child, and once the child answers but before
    // Ready completes.
    private const string LaunchingLine = "Starting almcp on port";
    private const string AnsweringLine = "almcp server ready on port";

    // Only bounds a stop that hangs in spite of its token; killing a child takes far less on any runner.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(90);

    private CancellationTokenSource Cts { get; } = new(TimeSpan.FromSeconds(90));

    public void Dispose() => Cts.Dispose();

    private static Dictionary<string, JsonElement> Args(object value) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(value))!;

    private static AlMcpProxyStartup NewStartup(AlMcpProxy proxy) =>
        new(proxy, NullLogger<AlMcpProxyStartup>.Instance);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_childProcess")]
    private static extern ref Process? ChildProcessOf(AlMcpProxy proxy);

    /// <summary>
    /// Parks the background start when it logs <paramref name="line"/>, until <paramref name="gate"/>
    /// is set: the test decides what happens first, not the speed of the runner.
    /// </summary>
    private void HoldStartAt(CapturingLogger logger, string line, ManualResetEventSlim gate) =>
        logger.OnLine = logged =>
        {
            if (logged.StartsWith(line, StringComparison.Ordinal))
                gate.Wait(Cts.Token);
        };

    [AlMcpFact]
    public async Task StartAsync_ReturnsBeforeAlmcpIsReady()
    {
        var logger = new CapturingLogger();
        var proxy = AlMcpFixture.CreateProxy(logger, out var projectDir);
        var startup = NewStartup(proxy);

        using var launch = new ManualResetEventSlim();
        HoldStartAt(logger, LaunchingLine, launch);

        try
        {
            // The child is not launched until the gate opens, so a StartAsync that waits for it never
            // returns. On the pool, so one that blocks its caller fails here as well.
            await Task.Run(() => startup.StartAsync(Cts.Token), Cts.Token).WaitAsync(Cts.Token);
            Assert.False(proxy.Ready.IsCompleted);

            launch.Set();

            Assert.True(await proxy.Ready.WaitAsync(Cts.Token));
            Assert.True(proxy.IsReady);
            Assert.NotEmpty(proxy.GetCachedTools());

            // A reworded line would silently disarm the holds and checks on it in the stop tests.
            Assert.Contains(logger.Lines, l => l.StartsWith(LaunchingLine, StringComparison.Ordinal));
            Assert.Contains(logger.Lines, l => l.StartsWith(AnsweringLine, StringComparison.Ordinal));
        }
        finally
        {
            launch.Set();
            await startup.StopAsync(Cts.Token).WaitAsync(HangGuard);
            TestAnalyzers.TryDeleteDirectory(projectDir);
        }
    }

    [AlMcpFact]
    public async Task ForwardAsync_BeforeReady_WaitsThenForwards()
    {
        var proxy = AlMcpFixture.CreateProxy(new CapturingLogger(), out var projectDir);
        var startup = NewStartup(proxy);

        try
        {
            await startup.StartAsync(Cts.Token);

            // Issued while the child is still booting: the call must park on Ready, not fail fast.
            var result = await proxy.ForwardAsync(
                DiagnosticsTool,
                Args(new { projectPath = projectDir }),
                Cts.Token);

            Assert.NotEqual(true, result.IsError);
            Assert.True(proxy.IsReady);
        }
        finally
        {
            await startup.StopAsync(Cts.Token).WaitAsync(HangGuard);
            TestAnalyzers.TryDeleteDirectory(projectDir);
        }
    }

    /// <summary>
    /// The project's <c>al.assemblyProbingPaths</c> reach almcp, which resolves the relative entry against
    /// the project: it finds the .NET type, as the tool's own compilation does
    /// (<see cref="AlProjectWorkspaceTests.AssemblyProbingPaths_ResolveADotNetType"/>).
    /// </summary>
    [AlMcpFact]
    public async Task AssemblyProbingPaths_ReachAlmcp()
    {
        var projectDir = Path.Combine(Path.GetTempPath(), $"alcops-probing-test-{Guid.NewGuid():N}");
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath("DotNetProject"), projectDir);
        AlProjectWorkspaceTests.CreateProbingFolder(projectDir);
        AlProjectWorkspaceTests.WriteSettings(projectDir, """{ "al.assemblyProbingPaths": ["./probing"] }""");
        var proxy = AlMcpFixture.CreateProxy(new CapturingLogger(), [projectDir]);

        try
        {
            await proxy.StartAsync(Cts.Token);

            var result = await proxy.ForwardAsync(
                "al_compile", Args(new { options = new { onlyErrors = false } }), Cts.Token);

            Assert.NotEqual(true, result.IsError);
            Assert.DoesNotContain(CompileDiagnosticsParser.Parse(result).Diagnostics, d => d.Severity == "Error");
        }
        finally
        {
            await proxy.DisposeBoundedAsync();
            TestAnalyzers.TryDeleteDirectory(projectDir);
        }
    }

    /// <summary>
    /// Proves that the readiness poll honours cancellation. The stop is requested while the start is
    /// held before the launch, so the poll begins with a cancelled token and must give up at once. One that
    /// ignores the token sits out almcp's boot and ends in its "answering" line, or in a failed start
    /// when almcp never answers. How fast almcp boots does not matter. That the child is killed is for
    /// <see cref="StopAsync_DuringStartup_CancelsAndStopsChild"/>.
    /// </summary>
    [AlMcpFact]
    public async Task StopAsync_RequestedBeforeReadinessPoll_DoesNotWaitForAlmcp()
    {
        var logger = new CapturingLogger();
        var proxy = AlMcpFixture.CreateProxy(logger, out var projectDir);
        var startupLogger = new CapturingLogger<AlMcpProxyStartup>();
        var startup = new AlMcpProxyStartup(proxy, startupLogger);

        using var launch = new ManualResetEventSlim();
        HoldStartAt(logger, LaunchingLine, launch);

        Task? stop = null;
        try
        {
            await startup.StartAsync(Cts.Token);

            // The line is captured before the hold, so once it is here the start cannot get past it.
            while (!logger.Lines.Any(l => l.StartsWith(LaunchingLine, StringComparison.Ordinal))
                && !proxy.Ready.IsCompleted)
            {
                await Task.Delay(10, Cts.Token);
            }

            Assert.False(proxy.Ready.IsCompleted, "the start ended before it launched almcp");

            // StopAsync has cancelled the start by the time it returns its task, which then waits for
            // the held start: open the gate before awaiting it.
            stop = startup.StopAsync(Cts.Token);
            Assert.False(stop.IsCompleted, "the start was not held when the stop was requested");
            launch.Set();
            await stop.WaitAsync(HangGuard);

            // Ready is false even when the readiness poll ignores the cancellation, because the cancelled
            // token stops the start one step later. Only the logs show the difference: a cancelled start
            // is silent, a poll that ran on logs its answer or makes the start fail.
            Assert.DoesNotContain(logger.Lines, l => l.StartsWith(AnsweringLine, StringComparison.Ordinal));
            Assert.Empty(startupLogger.Lines);
            Assert.True(proxy.Ready.IsCompleted);
            Assert.False(await proxy.Ready);
        }
        finally
        {
            launch.Set();
            try
            {
                // Not a second StopAsync call: the first one disposes its token source.
                await (stop ?? startup.StopAsync(Cts.Token)).WaitAsync(HangGuard);
            }
            finally
            {
                // Null unless the stop failed or hung: a stopped proxy has let go of its child.
                using var child = ChildProcessOf(proxy);
                if (child is { HasExited: false })
                    child.Kill(entireProcessTree: true);

                TestAnalyzers.TryDeleteDirectory(projectDir);
            }
        }
    }

    /// <summary>
    /// Proves that a stop during the boot ends and takes the child with it. It says nothing about how
    /// long the poll went on: almcp may answer just as the stop is requested, so that is for
    /// <see cref="StopAsync_RequestedBeforeReadinessPoll_DoesNotWaitForAlmcp"/>.
    /// </summary>
    [AlMcpFact]
    public async Task StopAsync_DuringStartup_CancelsAndStopsChild()
    {
        var logger = new CapturingLogger();
        var proxy = AlMcpFixture.CreateProxy(logger, out var projectDir);
        var startup = NewStartup(proxy);

        // Should almcp answer before the stop below, the start waits here instead of completing Ready.
        using var stopRequested = new ManualResetEventSlim();
        HoldStartAt(logger, AnsweringLine, stopRequested);

        Task? stop = null;
        Process? child = null;
        try
        {
            await startup.StartAsync(Cts.Token);

            // Stop once the child exists, so there is something to kill.
            while (!proxy.IsStarted && !proxy.Ready.IsCompleted)
                await Task.Delay(10, Cts.Token);

            Assert.False(proxy.Ready.IsCompleted, "the start ended before the test could stop it");
            child = Process.GetProcessById(ChildProcessOf(proxy)!.Id);

            // StopAsync has cancelled the start by the time it returns its task.
            stop = startup.StopAsync(Cts.Token);
            stopRequested.Set();
            await stop.WaitAsync(HangGuard);

            Assert.True(proxy.Ready.IsCompleted);
            Assert.False(await proxy.Ready);
            Assert.False(proxy.IsStarted);
            Assert.True(child.HasExited, "StopAsync left the almcp child running");
        }
        finally
        {
            stopRequested.Set();
            try
            {
                // Not a second StopAsync call: the first one disposes its token source.
                await (stop ?? startup.StopAsync(Cts.Token)).WaitAsync(HangGuard);
            }
            finally
            {
                if (child is { HasExited: false })
                    child.Kill(entireProcessTree: true);

                child?.Dispose();
                TestAnalyzers.TryDeleteDirectory(projectDir);
            }
        }
    }

    /// <summary>
    /// The only one of these that needs no almcp: a toolchain without it must settle
    /// <see cref="AlMcpProxy.Ready"/> at construction, or every <c>al_*</c> call would hang forever
    /// now that <c>ForwardAsync</c> waits on it.
    /// </summary>
    [Fact]
    public async Task Ready_WhenAlmcpUnavailable_IsFalseImmediately()
    {
        var toolsDir = Path.Combine(Path.GetTempPath(), $"alcops-noalmcp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(toolsDir);
        File.WriteAllText(Path.Combine(toolsDir, "Microsoft.Dynamics.Nav.CodeAnalysis.dll"), "stub");

        try
        {
            var locator = new BcToolsLocator(toolsDir);
            Assert.False(locator.HasAlMcp);

            var (analyzerResolver, loader) = TestAnalyzers.CreateAnalyzerResolver(locator);
            var resolver = new WorkspaceStartupResolver(
                analyzerResolver,
                loader,
                NullLogger<WorkspaceStartupResolver>.Instance,
                []);

            var proxy = new AlMcpProxy(locator, resolver, new CapturingLogger());
            var startup = NewStartup(proxy);

            Assert.True(proxy.Ready.IsCompleted);
            Assert.False(await proxy.Ready);
            Assert.False(proxy.IsReady);

            await startup.StartAsync(Cts.Token);

            var result = await proxy.ForwardAsync("al_compile", null, Cts.Token);

            Assert.True(result.IsError);
            Assert.Contains(
                "not available",
                string.Concat(result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text)));

            await startup.StopAsync(Cts.Token).WaitAsync(HangGuard);
        }
        finally
        {
            TestAnalyzers.TryDeleteDirectory(toolsDir);
        }
    }

    /// <summary>
    /// A host that lists tools twice while almcp boots must still be pinged once, not twice — the
    /// notification is the only thing that gets the <c>al_*</c> tools in front of it.
    /// </summary>
    [AlMcpFact]
    public async Task NotifyToolListChangedWhenReady_ArmsOnce()
    {
        var proxy = AlMcpFixture.CreateProxy(new CapturingLogger(), out var projectDir);
        var startup = NewStartup(proxy);

        // Nothing is ever written to the input pipe, so the transport's read loop parks instead of
        // hitting EOF and disconnecting; the output pipe is what we assert on.
        var input = new Pipe();
        var output = new Pipe();
        await using var transport = new StreamServerTransport(input.Reader.AsStream(), output.Writer.AsStream());
        await using var server = McpServer.Create(transport, new McpServerOptions());

        try
        {
            proxy.NotifyToolListChangedWhenReady(server);
            proxy.NotifyToolListChangedWhenReady(server);

            await startup.StartAsync(Cts.Token);
            Assert.True(await proxy.Ready.WaitAsync(Cts.Token));

            var written = await ReadThroughFirstAsync(output.Reader, ToolListChanged, Cts.Token)
                + await DrainAsync(output.Reader, TimeSpan.FromSeconds(5));

            Assert.Equal(1, CountOccurrences(written, ToolListChanged));
        }
        finally
        {
            await startup.StopAsync(Cts.Token).WaitAsync(HangGuard);
            TestAnalyzers.TryDeleteDirectory(projectDir);
        }
    }

    /// <summary>
    /// Collects what is written to <paramref name="reader"/> up to and including the first
    /// <paramref name="needle"/>, however long that takes.
    /// </summary>
    private static async Task<string> ReadThroughFirstAsync(
        PipeReader reader, string needle, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();

        while (CountOccurrences(text.ToString(), needle) == 0)
        {
            var result = await reader.ReadAsync(cancellationToken);
            foreach (var segment in result.Buffer)
                text.Append(Encoding.UTF8.GetString(segment.Span));

            reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted)
                break;
        }

        return text.ToString();
    }

    /// <summary>Collects everything written to <paramref name="reader"/> during a fixed window.</summary>
    private static async Task<string> DrainAsync(PipeReader reader, TimeSpan window)
    {
        var text = new StringBuilder();
        using var cts = new CancellationTokenSource(window);

        try
        {
            while (true)
            {
                var result = await reader.ReadAsync(cts.Token);
                foreach (var segment in result.Buffer)
                    text.Append(Encoding.UTF8.GetString(segment.Span));

                reader.AdvanceTo(result.Buffer.End);
                if (result.IsCompleted)
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // The window is the point: nothing more is expected after it.
        }

        return text.ToString();
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
