using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using ALCops.Engine.Services;
using ALCops.Mcp.Proxy;
using ALCops.Mcp.Tests.Spikes.EditHost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests;

/// <summary>
/// A child that is hard to stop must not hold up the shutdown, and one that does not let go of an old session
/// must not hold up the calls on a new one. The child is <c>fake-almcp.cjs</c>, a Node script, because the real
/// almcp does not misbehave on request.
/// </summary>
public sealed class AlMcpProxyShutdownTests : IDisposable
{
    // The proxy logs this just before it launches the child.
    private const string LaunchingLine = "Starting almcp on port";

    // And this, with the PID and a closing parenthesis behind it, just before it kills the child.
    private const string StoppingLine = "Stopping almcp process (PID ";

    // And this when a call got a 404, before it is sent again on a new session.
    private const string RetryingLine = "session expired; reconnecting and retrying";

    private static readonly TimeSpan ShortGrace = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan EndlessGrace = TimeSpan.FromHours(1);

    // Turns a shutdown that hangs into a failure. Shorter than the life of the process that the script
    // leaves behind and than the HTTP timeout of the MCP client: either would end the hang by itself.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(45);

    private readonly ITestOutputHelper _output;
    private readonly CapturingLogger _logger = new();
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(90));
    private AlMcpProxy? _proxy;
    private Process? _child;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"alcops-shutdown-{Guid.NewGuid():N}");

    public AlMcpProxyShutdownTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_directory);
    }

    private string OrphanPidFile => Path.Combine(_directory, "orphan.pid");

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_launch")]
    private static extern ref BcToolsLocator.AlMcpLaunch? LaunchOf(AlMcpProxy proxy);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_childProcess")]
    private static extern ref Process? ChildProcessOf(AlMcpProxy proxy);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_startup")]
    private static extern ref Task StartupOf(AlMcpProxyStartup startup);

    /// <summary>
    /// The child itself dies, but a process it left behind keeps its output open, and waiting for a child
    /// with redirected output includes waiting for the end of that output.
    /// </summary>
    [NodeFact]
    public async Task DisposeAsync_OrphanHoldsTheOutput_WarnsAndReturnsAfterTheGracePeriod()
    {
        var proxy = CreateProxy(ShortGrace, "orphan", OrphanPidFile);
        await proxy.StartAsync(_cts.Token);
        var child = OpenChild(proxy);
        using var orphan = OpenOrphan();

        await MeasureAsync(() => proxy.DisposeAsync().AsTask());

        AssertWarnedAboutTheChild(child);
        Assert.True(child.WaitForExit(HangGuard), "the child was not killed");
        Assert.False(orphan.HasExited, "nothing outlived the child, so this test proves nothing");
    }

    /// <summary>As above, but the grace period never ends: only the token of the host can end the wait.</summary>
    [NodeFact]
    public async Task StopAsync_OrphanHoldsTheOutput_WarnsAndReturnsWhenTheTokenIsCancelled()
    {
        var proxy = CreateProxy(EndlessGrace, "orphan", OrphanPidFile);
        var startup = new AlMcpProxyStartup(proxy, NullLogger<AlMcpProxyStartup>.Instance);
        await startup.StartAsync(_cts.Token);
        Assert.True(await proxy.Ready.WaitAsync(_cts.Token));
        var child = OpenChild(proxy);
        using var orphan = OpenOrphan();

        using var shutdown = new CancellationTokenSource(ShortGrace);
        await MeasureAsync(() => startup.StopAsync(shutdown.Token));

        AssertWarnedAboutTheChild(child);
        Assert.True(child.WaitForExit(HangGuard), "the child was not killed");
        Assert.False(orphan.HasExited, "nothing outlived the child, so this test proves nothing");
    }

    /// <summary>The MCP session is ended before the kill, and a stuck child does not answer that either.</summary>
    [NodeFact]
    public async Task DisposeAsync_ChildDoesNotAnswerTheGoodbye_KillsItAfterTheGracePeriod()
    {
        var proxy = CreateProxy(ShortGrace, "mute-goodbye");
        await proxy.StartAsync(_cts.Token);
        var child = OpenChild(proxy);

        await MeasureAsync(() => proxy.DisposeAsync().AsTask());

        Assert.True(child.WaitForExit(HangGuard), "the child was not killed");
        Assert.Contains(_logger.Lines, l => l.Contains("did not end its MCP session", StringComparison.Ordinal));
    }

    /// <summary>
    /// The call itself is the one to find out that the session is gone, through a 404: the script refuses the
    /// GET stream on which the client could notice first.
    /// </summary>
    [NodeFact]
    public async Task ForwardAsync_CallGetsA404_RetriesOnAFreshSession()
    {
        var proxy = CreateProxy(ShortGrace, "evict");
        await proxy.StartAsync(_cts.Token);
        OpenChild(proxy);

        AssertCalledOnTheSecondSession(await proxy.ForwardAsync("al_build", null, _cts.Token));

        Assert.Single(_logger.Lines, l => l.Contains(RetryingLine, StringComparison.Ordinal));
    }

    /// <summary>The old session is ended before the retry, and a stuck child does not answer that.</summary>
    [NodeFact]
    public async Task ForwardAsync_OldSessionDoesNotEnd_WarnsAndRetriesAfterTheGracePeriod()
    {
        var proxy = CreateProxy(ShortGrace, "evict-mute-goodbye");
        await proxy.StartAsync(_cts.Token);
        OpenChild(proxy);

        AssertCalledOnTheSecondSession(await proxy.ForwardAsync("al_build", null, _cts.Token).WaitAsync(HangGuard));

        Assert.Single(_logger.Lines, l => l.Contains("did not end its old MCP session", StringComparison.Ordinal));
    }

    /// <summary>As above, but the grace period never ends: only the token of the caller can end the wait.</summary>
    [NodeFact]
    public async Task ForwardAsync_CancelledWhileTheOldSessionDoesNotEnd_ThrowsAndTheNextCallWorks()
    {
        var proxy = CreateProxy(EndlessGrace, "evict-mute-goodbye");
        await proxy.StartAsync(_cts.Token);
        OpenChild(proxy);

        using var call = new CancellationTokenSource();
        _logger.OnLine = line =>
        {
            if (line.Contains("ignoring the goodbye", StringComparison.Ordinal))
                call.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => proxy.ForwardAsync("al_build", null, call.Token).WaitAsync(HangGuard));

        Assert.True(call.IsCancellationRequested, "the child was never asked to end the old session");
        AssertCalledOnTheSecondSession(await proxy.ForwardAsync("al_build", null, _cts.Token).WaitAsync(HangGuard));
    }

    /// <summary>
    /// A call that fails with anything but a 404 is not retried, but its session is ended too, before the caller
    /// gets the error. A stuck child does not answer that.
    /// </summary>
    [NodeFact]
    public async Task ForwardAsync_FailedSessionDoesNotEnd_WarnsAndReturnsTheErrorAfterTheGracePeriod()
    {
        var proxy = CreateProxy(ShortGrace, "fail-mute-goodbye");
        await proxy.StartAsync(_cts.Token);
        OpenChild(proxy);

        var failed = await proxy.ForwardAsync("al_build", null, _cts.Token).WaitAsync(HangGuard);

        Assert.True(failed.IsError);
        Assert.Single(_logger.Lines, l => l.Contains("did not end its failed MCP session", StringComparison.Ordinal));
        AssertCalledOnTheSecondSession(await proxy.ForwardAsync("al_build", null, _cts.Token).WaitAsync(HangGuard));
    }

    /// <summary>As above, but the grace period never ends: only the token of the caller can end the wait.</summary>
    [NodeFact]
    public async Task ForwardAsync_CancelledWhileTheFailedSessionDoesNotEnd_ThrowsAndTheNextCallWorks()
    {
        var proxy = CreateProxy(EndlessGrace, "fail-mute-goodbye");
        await proxy.StartAsync(_cts.Token);
        OpenChild(proxy);

        using var call = new CancellationTokenSource();
        _logger.OnLine = line =>
        {
            if (line.Contains("ignoring the goodbye", StringComparison.Ordinal))
                call.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => proxy.ForwardAsync("al_build", null, call.Token).WaitAsync(HangGuard));

        Assert.True(call.IsCancellationRequested, "the child was never asked to end the failed session");

        // The call had failed before it was cancelled, and the caller no longer gets to see why.
        Assert.Single(_logger.Lines, l => l.Contains("Error forwarding tool call", StringComparison.Ordinal));
        AssertCalledOnTheSecondSession(await proxy.ForwardAsync("al_build", null, _cts.Token).WaitAsync(HangGuard));
    }

    /// <summary>
    /// A JSON-RPC error is an answer, so the session works. Ending it would cancel the other calls on it, a long
    /// al_build for example.
    /// </summary>
    [NodeFact]
    public async Task ForwardAsync_JsonRpcErrorNextToAPendingCall_ThePendingCallCompletes()
    {
        var (failed, pending, next) = await FailNextToAPendingCallAsync("json-rpc-error");

        Assert.Equal("Error calling MS AL MCP tool 'al_compile': Request failed (remote): fake failure", TextOf(failed));
        Assert.True(failed.IsError);
        Assert.Equal("called on fake-1", TextOf(pending));
        Assert.Equal("called on fake-1", TextOf(next));
    }

    /// <summary>As above, but the error is the answer to the retry after a 404: the fresh session works too.</summary>
    [NodeFact]
    public async Task ForwardAsync_RetryAfterA404GetsAJsonRpcError_KeepsTheFreshSession()
    {
        var proxy = CreateProxy(ShortGrace, "evict-then-error");
        await proxy.StartAsync(_cts.Token);
        OpenChild(proxy);

        var failed = await proxy.ForwardAsync("al_compile", null, _cts.Token).WaitAsync(HangGuard);

        Assert.True(failed.IsError);
        Assert.Equal("Error calling MS AL MCP tool 'al_compile': Request failed (remote): fake failure", TextOf(failed));
        Assert.Single(_logger.Lines, l => l.Contains(RetryingLine, StringComparison.Ordinal));
        AssertCalledOnTheSecondSession(await proxy.ForwardAsync("al_getdiagnostics", null, _cts.Token).WaitAsync(HangGuard));
    }

    /// <summary>
    /// Without a reply the connection may be lost, so this does end the session, although the SDK reports it with the
    /// base class of the exception for a JSON-RPC error.
    /// </summary>
    [NodeFact]
    public async Task ForwardAsync_NoReplyNextToAPendingCall_TheNextCallGetsAFreshSession()
    {
        var (failed, pending, next) = await FailNextToAPendingCallAsync("no-reply");

        Assert.Contains("completed without a reply", TextOf(failed), StringComparison.Ordinal);
        Assert.True(pending.IsError);
        AssertCalledOnTheSecondSession(next);
    }

    /// <summary>
    /// Makes al_compile fail while al_build is pending on the same session, then calls al_getdiagnostics, on which
    /// the script answers al_build if that is still there.
    /// </summary>
    private async Task<(CallToolResult Failed, CallToolResult Pending, CallToolResult Next)> FailNextToAPendingCallAsync(string failure)
    {
        var proxy = CreateProxy(ShortGrace, "fail-one", failure);
        await proxy.StartAsync(_cts.Token);
        OpenChild(proxy);

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _logger.OnLine = line =>
        {
            if (line.Contains("holding the call", StringComparison.Ordinal))
                held.TrySetResult();
        };

        var pending = proxy.ForwardAsync("al_build", null, _cts.Token);
        await held.Task.WaitAsync(HangGuard);
        var failed = await proxy.ForwardAsync("al_compile", null, _cts.Token).WaitAsync(HangGuard);
        var next = await proxy.ForwardAsync("al_getdiagnostics", null, _cts.Token).WaitAsync(HangGuard);
        return (failed, await pending.WaitAsync(HangGuard), next);
    }

    /// <summary>
    /// A start that does not react to its cancellation. Here it is held in the launch, past its own check of
    /// the token. The stop has to wait for that launch, although the host has run out of patience: returning
    /// would let the server exit before anything kills the child.
    /// </summary>
    [NodeFact]
    public async Task StopAsync_StartDoesNotEnd_WarnsAndTheLateChildIsKilled()
    {
        var proxy = CreateProxy(EndlessGrace, "plain");

        await StopWhileStartIsHeldAsync(proxy, stopWaitsForStart: true, hold => _logger.OnLine = line =>
        {
            if (line.StartsWith(LaunchingLine, StringComparison.Ordinal))
                hold();
            else if (line.StartsWith(StoppingLine, StringComparison.Ordinal))
                _child = Process.GetProcessById(int.Parse(line[StoppingLine.Length..^1], CultureInfo.InvariantCulture));
        });

        Assert.NotNull(_child);
        Assert.True(_child.WaitForExit(HangGuard), "the stop left the child running");
    }

    /// <summary>
    /// As above, but held after the launch: the stop does not wait, and what it lets go of must not make the
    /// start fail when that goes on.
    /// </summary>
    [NodeFact]
    public async Task StopAsync_StartHeldAfterTheLaunch_KillsTheChildAndTheStartEndsAsCancelled()
    {
        var proxy = CreateProxy(EndlessGrace, "plain");

        await StopWhileStartIsHeldAsync(proxy, stopWaitsForStart: false, hold => _logger.OnLine = line =>
        {
            if (line.StartsWith("almcp server ready", StringComparison.Ordinal))
            {
                OpenChild(proxy);
                hold();
            }
        });

        Assert.NotNull(_child);
        Assert.True(_child.WaitForExit(HangGuard), "the stop left the child running");
    }

    /// <summary>Held before the check of the token: then nothing is launched at all.</summary>
    [NodeFact]
    public async Task StopAsync_StartHeldBeforeTheTokenCheck_LaunchesNothing()
    {
        var resolverLogger = new CapturingLogger<WorkspaceStartupResolver>();
        var proxy = CreateProxy(EndlessGrace, resolverLogger, "plain");

        // The resolver logs this while the start collects the arguments for almcp, if there is a project.
        File.WriteAllText(
            Path.Combine(_directory, "app.json"), """{"id":"","name":"Test","publisher":"T","version":"1.0.0.0"}""");
        await StopWhileStartIsHeldAsync(proxy, stopWaitsForStart: false, hold => resolverLogger.OnLine = line =>
        {
            if (line.StartsWith("Package cache:", StringComparison.Ordinal))
                hold();
        });

        Assert.DoesNotContain(_logger.Lines, l => l.StartsWith(LaunchingLine, StringComparison.Ordinal));
        Assert.Null(ChildProcessOf(proxy));
    }

    /// <summary>
    /// Stops the proxy while its start is held, with a host that has no patience left. The start goes on after
    /// the stop has returned or, with <paramref name="stopWaitsForStart"/>, once it is clear that it does not.
    /// <paramref name="arm"/> gets the action that holds the start, to be called on the thread of the start.
    /// </summary>
    private async Task StopWhileStartIsHeldAsync(AlMcpProxy proxy, bool stopWaitsForStart, Action<Action> arm)
    {
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        arm(() =>
        {
            held.Set();
            release.Wait(_cts.Token);
        });

        var startupLogger = new CapturingLogger<AlMcpProxyStartup>();
        var startup = new AlMcpProxyStartup(proxy, startupLogger);
        try
        {
            await startup.StartAsync(_cts.Token);
            await Task.Run(() => held.Wait(_cts.Token));

            var stop = MeasureAsync(() => startup.StopAsync(new CancellationToken(canceled: true)));
            if (stopWaitsForStart)
            {
                await Task.WhenAny(stop, Task.Delay(ShortGrace));
                Assert.False(stop.IsCompleted, "the stop did not wait for the launch");
                release.Set();
            }

            await stop;
            Assert.Null(ChildProcessOf(proxy));
        }
        finally
        {
            release.Set();
            await StartupOf(startup).WaitAsync(HangGuard);
        }

        Assert.False(await proxy.Ready.WaitAsync(_cts.Token));

        // The start ended because of its cancellation, not because it failed.
        Assert.DoesNotContain(startupLogger.Lines, l => l.Contains("Failed to start almcp proxy", StringComparison.Ordinal));
        Assert.Contains("start did not end in time", Assert.Single(startupLogger.Lines), StringComparison.Ordinal);
    }

    private AlMcpProxy CreateProxy(TimeSpan grace, params string[] scriptArgs) =>
        CreateProxy(grace, NullLogger<WorkspaceStartupResolver>.Instance, scriptArgs);

    private AlMcpProxy CreateProxy(
        TimeSpan grace, ILogger<WorkspaceStartupResolver> resolverLogger, params string[] scriptArgs)
    {
        // Only there to make the locator find an almcp; the proxy is then pointed at the script.
        File.WriteAllText(Path.Combine(_directory, "almcp.exe"), "stub");
        File.WriteAllText(Path.Combine(_directory, "almcp.dll"), "stub");

        var (analyzerResolver, loader) = TestAnalyzers.CreateAnalyzerResolver();
        var resolver = new WorkspaceStartupResolver(
            analyzerResolver, loader, resolverLogger, [_directory]);
        var proxy = new AlMcpProxy(new BcToolsLocator(_directory), resolver, _logger) { ShutdownGracePeriod = grace };

        var script = Path.Combine(AppContext.BaseDirectory, "FakeAlMcp", "fake-almcp.cjs");
        LaunchOf(proxy) = new BcToolsLocator.AlMcpLaunch(NodeServer.NodePath!, [script, .. scriptArgs], "fake almcp");
        return _proxy = proxy;
    }

    /// <summary>A handle of our own, because the proxy lets go of its handle when it stops.</summary>
    private Process OpenChild(AlMcpProxy proxy) => _child = Process.GetProcessById(ChildProcessOf(proxy)!.Id);

    private Process OpenOrphan() =>
        Process.GetProcessById(int.Parse(File.ReadAllText(OrphanPidFile), CultureInfo.InvariantCulture));

    private async Task MeasureAsync(Func<Task> shutdown)
    {
        var start = Stopwatch.GetTimestamp();
        await Task.Run(shutdown).WaitAsync(HangGuard);
        _output.WriteLine($"shut down in {Stopwatch.GetElapsedTime(start).TotalSeconds:F1}s");
    }

    private static void AssertCalledOnTheSecondSession(CallToolResult result) =>
        Assert.Equal("called on fake-2", TextOf(result));

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private void AssertWarnedAboutTheChild(Process child) =>
        Assert.Single(_logger.Lines, l => l.Contains($"almcp process (PID {child.Id}) was killed, but", StringComparison.Ordinal));

    private static void KillAndRelease(Process? process)
    {
        using (process)
        {
            if (process is { HasExited: false })
            {
                process.Kill();
                process.WaitForExit(HangGuard);
            }
        }
    }

    public void Dispose()
    {
        // Here and not in the tests, so that a test that fails halfway leaves nothing running either. By
        // hand and not through the proxy, because its shutdown is what may have failed.
        if (_proxy is not null)
        {
            // A start that is still running takes a killed child for one to retry; this makes it fail instead.
            LaunchOf(_proxy) = null;
            KillAndRelease(ChildProcessOf(_proxy));
        }

        KillAndRelease(_child);

        if (File.Exists(OrphanPidFile))
        {
            try
            {
                using var orphan = OpenOrphan();
                orphan.Kill();
                orphan.WaitForExit(HangGuard);
            }
            catch (ArgumentException)
            {
                // Already gone.
            }
        }

        foreach (var line in _logger.Lines)
            _output.WriteLine(line);

        _cts.Dispose();
        TestAnalyzers.TryDeleteDirectory(_directory);
    }
}
