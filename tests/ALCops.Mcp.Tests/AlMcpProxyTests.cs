using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using ALCops.Engine.Services;
using ALCops.Mcp.Proxy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>
/// Drives <see cref="AlMcpProxy"/> against the <em>real</em> almcp from the restored DevTools
/// package. A fake MCP server would prove nothing here: what is under test is that one session
/// survives many calls and that Microsoft's own HTTP transport hands us a recoverable failure when
/// that session goes away.
/// </summary>
[Collection(AlMcpFixture.CollectionName)]
public sealed class AlMcpProxyTests(AlMcpFixture fixture) : IDisposable
{
    private const string DiagnosticsTool = "al_getdiagnostics";

    // The first al_getdiagnostics on a project compiles it, which is not instant. A ceiling rather
    // than an expectation — it only exists so a hung child fails the test instead of the run.
    private CancellationTokenSource Cts { get; } = new(TimeSpan.FromSeconds(60));

    public void Dispose() => Cts.Dispose();

    private static Dictionary<string, JsonElement> Args(object value) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(value))!;

    [AlMcpFact]
    public void StartAsync_DiscoversTools()
    {
        var tools = fixture.Proxy.GetCachedTools();

        Assert.NotEmpty(tools);
        Assert.Contains(tools, t => t.Name == DiagnosticsTool);
    }

    [AlMcpFact]
    public async Task ForwardAsync_RepeatedCalls_ReuseOneSession()
    {
        var sessionId = fixture.Proxy.CurrentSessionId;
        Assert.NotNull(sessionId);

        for (var i = 0; i < 3; i++)
        {
            var result = await fixture.Proxy.ForwardAsync(
                DiagnosticsTool,
                Args(new { projectPath = fixture.ProjectDir }),
                Cts.Token);

            Assert.NotEqual(true, result.IsError);
        }

        // The direct assertion that no handshake happened in between: a new session would mean a
        // new Mcp-Session-Id.
        Assert.Equal(sessionId, fixture.Proxy.CurrentSessionId);
    }

    [AlMcpFact]
    public async Task ForwardAsync_ToolError_KeepsSession()
    {
        var sessionId = fixture.Proxy.CurrentSessionId;

        // A tool-level failure (al_addproject reports Succeeded=false for a missing path) is a normal
        // MCP response, not a transport fault, so the cached client must survive it untouched.
        var failed = await fixture.Proxy.ForwardAsync(
            "al_addproject",
            Args(new { projectPath = Path.Combine(Path.GetTempPath(), $"alcops-missing-{Guid.NewGuid():N}") }),
            Cts.Token);

        Assert.NotEqual(true, failed.IsError);
        Assert.Equal(sessionId, fixture.Proxy.CurrentSessionId);

        var good = await fixture.Proxy.ForwardAsync(
            DiagnosticsTool,
            Args(new { projectPath = fixture.ProjectDir }),
            Cts.Token);

        Assert.NotEqual(true, good.IsError);
        Assert.Equal(sessionId, fixture.Proxy.CurrentSessionId);
    }

    [AlMcpFact]
    public async Task ForwardAsync_JsonRpcError_KeepsSession()
    {
        var sessionId = fixture.Proxy.CurrentSessionId;
        Assert.NotNull(sessionId);

        // Unlike a tool-level failure, this reaches the proxy as an exception, which is where the prefix comes from.
        var failed = await fixture.Proxy.ForwardAsync("al_doesnotexist", null, Cts.Token);

        Assert.True(failed.IsError);
        Assert.StartsWith(
            "Error calling MS AL MCP tool 'al_doesnotexist':",
            Assert.IsType<TextContentBlock>(Assert.Single(failed.Content)).Text,
            StringComparison.Ordinal);
        Assert.Equal(sessionId, fixture.Proxy.CurrentSessionId);
    }

    [AlMcpFact]
    public async Task ForwardAsync_SessionEvicted_ReconnectsAndRetries()
    {
        var sessionId = await EvictSessionAsync();

        // Normally the call is the first to notice, through a 404. On a slow machine the client may be first.
        // AlMcpProxyShutdownTests.ForwardAsync_CallGetsA404_RetriesOnAFreshSession pins the 404 path by itself.
        await AssertNextCallReconnectsAsync(sessionId, "session expired; reconnecting");
    }

    [AlMcpFact]
    public async Task ForwardAsync_ClientNoticedTheEviction_ReconnectsBeforeTheCall()
    {
        var client = fixture.Proxy.CurrentClient;
        Assert.NotNull(client);
        var sessionId = await EvictSessionAsync();

        // The client's background GET stream ends with the session, reconnects after a second and gets the 404.
        // The client is closed from then on, and a call on it throws a cancellation instead of a 404.
        await client.Completion.WaitAsync(Cts.Token);

        await AssertNextCallReconnectsAsync(sessionId, "session expired; reconnecting before");
    }

    /// <summary>
    /// Deletes the session out of band, which is what idle eviction looks like from our side: the next
    /// request with this Mcp-Session-Id gets a 404. Returns the id of the deleted session.
    /// </summary>
    private async Task<string> EvictSessionAsync()
    {
        var sessionId = fixture.Proxy.CurrentSessionId;
        Assert.NotNull(sessionId);
        fixture.Logger.Lines.Clear();

        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"http://localhost:{fixture.Proxy.Port}/");
        request.Headers.Add("Mcp-Session-Id", sessionId);
        using var response = await http.SendAsync(request, Cts.Token);
        Assert.True(response.IsSuccessStatusCode, $"DELETE returned {(int)response.StatusCode}");
        return sessionId;
    }

    private async Task AssertNextCallReconnectsAsync(string evictedSessionId, string expectedLog)
    {
        var result = await fixture.Proxy.ForwardAsync(
            DiagnosticsTool,
            Args(new { projectPath = fixture.ProjectDir }),
            Cts.Token);

        Assert.False(result.IsError is true, string.Join('\n', result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        Assert.NotEqual(evictedSessionId, fixture.Proxy.CurrentSessionId);
        Assert.NotNull(fixture.Proxy.CurrentSessionId);
        Assert.Single(fixture.Logger.Lines, l => l.Contains(expectedLog));
    }
}

/// <summary>
/// Skips when almcp cannot be run here — a 16.2-and-earlier toolchain, or no DevTools at all.
/// Set <c>ALCOPS_TESTS_REQUIRE_ALMCP=1</c> to turn skips into hard failures so CI never silently
/// drops these tests when the tools are supposed to be present.
/// </summary>
internal class AlMcpFactAttribute : FactAttribute
{
    public AlMcpFactAttribute()
    {
        if (!AlMcpFixture.IsAvailable)
            Skip = "almcp is not runnable here (16.2 toolchain, or BC DevTools not found).";
    }
}

/// <summary>
/// Spawns one almcp child for the whole class: loading an AL project takes seconds, and the point
/// of the tests is that a single child serves many calls anyway.
/// </summary>
public sealed class AlMcpFixture : IAsyncLifetime
{
    public const string CollectionName = "almcp";

    /// <summary>
    /// The restored DevTools folder. Unlike <see cref="TestAnalyzers.ToolsLocator"/> (which points
    /// at the test output, holding only the three Private=true DLLs) this is where almcp itself is.
    /// The folder that the test project was built against wins, unless the DLLs in the test output were swapped for
    /// those of another version and <see cref="BcToolsLocator.ResolveToolsDirectory(string?)"/> finds that one. In the CI
    /// version matrix it does, through <c>BCDEVELOPMENTTOOLSPATH</c>.
    /// </summary>
    internal static readonly string? BcToolsPath = ResolveBcToolsPath();

    private static readonly BcToolsLocator? Locator =
        string.IsNullOrEmpty(BcToolsPath) ? null : new BcToolsLocator(BcToolsPath);

    public static bool IsAvailable { get; } = Locator?.HasAlMcp == true;

    internal static readonly bool RequireAlMcp =
        Environment.GetEnvironmentVariable("ALCOPS_TESTS_REQUIRE_ALMCP") is "1" or "true";

    internal AlMcpProxy Proxy { get; private set; } = null!;
    internal CapturingLogger Logger { get; } = new();
    public string ProjectDir { get; private set; } = string.Empty;

    private static string? ResolveBcToolsPath()
    {
        var built = typeof(AlMcpFixture).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BcToolsPath")?.Value;

        return ChooseBcToolsPath(built, FindBcToolsPath, AppContext.BaseDirectory);
    }

    private static string? FindBcToolsPath()
    {
        try
        {
            return BcToolsLocator.ResolveToolsDirectory();
        }
        catch (InvalidOperationException)
        {
            // No DevTools besides those of the build.
            return null;
        }
    }

    /// <summary>
    /// The first of the two folders that exists and has the compiler version of <paramref name="testOutput"/>, else the
    /// first that exists. <paramref name="find"/> logs the folder it finds, so it is called only when
    /// <paramref name="built"/> does not match.
    /// </summary>
    internal static string? ChooseBcToolsPath(string? built, Func<string?> find, string testOutput)
    {
        var version = CompilerVersion(testOutput);
        if (Matches(built))
            return built;

        var found = find();
        if (Matches(found))
            return found;

        return new[] { built, found }.FirstOrDefault(Directory.Exists);

        bool Matches(string? folder) => Directory.Exists(folder) && CompilerVersion(folder) == version;
    }

    /// <summary>The file version of the compiler in <paramref name="folder"/>, null when there is none.</summary>
    internal static string? CompilerVersion(string folder)
    {
        var compiler = Path.Combine(folder, "Microsoft.Dynamics.Nav.CodeAnalysis.dll");
        return File.Exists(compiler) ? FileVersionInfo.GetVersionInfo(compiler).FileVersion : null;
    }

    /// <summary>
    /// A proxy over a fresh copy of the MinimalProject fixture, not yet started. The lifecycle tests
    /// drive start/stop themselves, so they cannot share this fixture's already-running child.
    /// </summary>
    internal static AlMcpProxy CreateProxy(CapturingLogger logger, out string projectDir, string fixtureName = "MinimalProject")
    {
        projectDir = TestAnalyzers.CopyFixtureWithAnalyzers(fixtureName, "alcops-proxy-test");

        var (analyzerResolver, loader) = TestAnalyzers.CreateAnalyzerResolver(Locator!);
        var resolver = new WorkspaceStartupResolver(
            analyzerResolver,
            loader,
            NullLogger<WorkspaceStartupResolver>.Instance,
            [projectDir]);

        return new AlMcpProxy(Locator!, resolver, logger);
    }

    /// <summary>
    /// A proxy over multiple project directories, not yet started. For tests that need diagnostics
    /// from more than one AL project in the same almcp workspace.
    /// </summary>
    internal static AlMcpProxy CreateProxy(CapturingLogger logger, IReadOnlyList<string> projectDirs)
    {
        var (analyzerResolver, loader) = TestAnalyzers.CreateAnalyzerResolver(Locator!);
        var resolver = new WorkspaceStartupResolver(
            analyzerResolver,
            loader,
            NullLogger<WorkspaceStartupResolver>.Instance,
            [.. projectDirs]);

        return new AlMcpProxy(Locator!, resolver, logger);
    }

    public async Task InitializeAsync()
    {
        if (!IsAvailable)
        {
            if (RequireAlMcp)
            {
                throw new InvalidOperationException(
                    "ALCOPS_TESTS_REQUIRE_ALMCP is set but almcp is not available. " +
                    "Ensure BC DevTools are extracted and BCDEVELOPMENTTOOLSPATH is set.");
            }

            return;
        }

        Proxy = CreateProxy(Logger, out var projectDir);
        ProjectDir = projectDir;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await Proxy.StartAsync(cts.Token);
    }

    public async Task DisposeAsync()
    {
        if (Proxy is not null)
        {
            await Proxy.DisposeBoundedAsync();
        }

        TestAnalyzers.TryDeleteDirectory(ProjectDir);
    }
}

[CollectionDefinition(AlMcpFixture.CollectionName)]
public sealed class AlMcpCollection : ICollectionFixture<AlMcpFixture>;

internal static class AlMcpProxyExtensions
{
    // Far more than the proxy's own grace periods add up to, on any runner.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Test cleanup disposes a proxy through this: a disposal that hangs fails the test, or the run when
    /// a fixture does it, instead of hanging the run. A test of the shutdown itself bounds its own call.
    /// </summary>
    public static async Task DisposeBoundedAsync(this AlMcpProxy proxy)
    {
        // On the pool, so that one that blocks its caller fails here as well.
        var disposal = Task.Run(() => proxy.DisposeAsync().AsTask());
        if (await Task.WhenAny(disposal, Task.Delay(HangGuard)) != disposal)
            throw new TimeoutException($"Disposing the almcp proxy did not end within {HangGuard.TotalSeconds}s.");

        await disposal;
    }
}

/// <summary>
/// Records formatted log lines so a test can assert the reconnect path was taken. Ten lines beats
/// taking a dependency on Microsoft.Extensions.Logging.Testing for one assertion.
/// </summary>
internal sealed class CapturingLogger : CapturingLogger<AlMcpProxy>;

internal class CapturingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<string> Lines { get; } = new();

    /// <summary>
    /// Called with each line on the thread that logs it, so a test can hold the proxy at that line.
    /// </summary>
    public Action<string>? OnLine { get; set; }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var line = formatter(state, exception);
        Lines.Enqueue(line);
        OnLine?.Invoke(line);
    }
}
