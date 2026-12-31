using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using ALCops.Mcp.Services;
using ALCops.Mcp.Tests.Spikes.EditHost;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests;

/// <summary>
/// A child that is hard to stop must not hold up the shutdown. The child is <c>fake-almcp.cjs</c>, a Node
/// script, because the real almcp does not misbehave on request.
/// </summary>
public sealed class AlMcpProxyShutdownTests : IDisposable
{
    private static readonly TimeSpan ShortGrace = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan EndlessGrace = TimeSpan.FromHours(1);

    // Turns a shutdown that hangs into a failure. Shorter than the life of the process that the script
    // leaves behind and than the HTTP timeout of the MCP client: either would end the hang by itself.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(45);

    private readonly ITestOutputHelper _output;
    private readonly CapturingLogger _logger = new();
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(90));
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

    /// <summary>A start that does not react to its cancellation: here it is held just before the launch.</summary>
    [Fact]
    public async Task StopAsync_StartDoesNotEnd_WarnsAndReturnsWhenTheTokenIsCancelled()
    {
        var proxy = CreateProxy(EndlessGrace);
        // Once released, the start must not leave a process behind.
        LaunchOf(proxy) = new BcToolsLocator.AlMcpLaunch(Path.Combine(_directory, "missing"), [], "missing");

        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _logger.OnLine = line =>
        {
            if (line.StartsWith("Starting almcp on port", StringComparison.Ordinal))
            {
                held.Set();
                release.Wait(_cts.Token);
            }
        };

        var startupLogger = new CapturingLogger<AlMcpProxyStartup>();
        var startup = new AlMcpProxyStartup(proxy, startupLogger);
        try
        {
            await startup.StartAsync(_cts.Token);
            await Task.Run(() => held.Wait(_cts.Token));

            using var shutdown = new CancellationTokenSource(ShortGrace);
            await MeasureAsync(() => startup.StopAsync(shutdown.Token));

            Assert.Single(startupLogger.Lines, l => l.Contains("start did not end in time", StringComparison.Ordinal));
            Assert.False(await proxy.Ready.WaitAsync(_cts.Token));
        }
        finally
        {
            release.Set();
            await StartupOf(startup).WaitAsync(HangGuard);
        }
    }

    private AlMcpProxy CreateProxy(TimeSpan grace, params string[] scriptArgs)
    {
        // Only there to make the locator find an almcp; the proxy is then pointed at the script.
        File.WriteAllText(Path.Combine(_directory, "almcp.exe"), "stub");
        File.WriteAllText(Path.Combine(_directory, "almcp.dll"), "stub");

        var (analyzerResolver, loader) = TestAnalyzers.CreateAnalyzerResolver();
        var resolver = new WorkspaceStartupResolver(
            analyzerResolver, loader, NullLogger<WorkspaceStartupResolver>.Instance, [_directory]);
        var proxy = new AlMcpProxy(new BcToolsLocator(_directory), resolver, _logger) { ShutdownGracePeriod = grace };

        var script = Path.Combine(AppContext.BaseDirectory, "FakeAlMcp", "fake-almcp.cjs");
        LaunchOf(proxy) = new BcToolsLocator.AlMcpLaunch(NodeServer.NodePath!, [script, .. scriptArgs], "fake almcp");
        return proxy;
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

    private void AssertWarnedAboutTheChild(Process child) =>
        Assert.Single(_logger.Lines, l => l.Contains($"almcp process (PID {child.Id}) was killed, but", StringComparison.Ordinal));

    public void Dispose()
    {
        // Here and not in the tests, so that a test that fails halfway leaves nothing running either.
        if (_child is { HasExited: false })
            _child.Kill();
        _child?.Dispose();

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
