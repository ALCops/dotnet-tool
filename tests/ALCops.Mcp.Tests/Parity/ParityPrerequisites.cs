using ALCops.Mcp.Tests.Spikes;
using Xunit;

namespace ALCops.Mcp.Tests.Parity;

/// <summary>
/// What the parity tests need beyond the test build: <c>alc</c>, and for one fixture the symbols of Microsoft's apps.
/// A developer without them gets a skipped test that says why. <c>ALCOPS_TESTS_REQUIRE_PARITY=1</c>, which every CI
/// leg sets, turns the skip off, so the tests then fail instead.
/// </summary>
internal static class ParityPrerequisites
{
    public const string MicrosoftSymbolsFixture = "MicrosoftSymbolsProject";

    private static readonly bool Required =
        Environment.GetEnvironmentVariable("ALCOPS_TESTS_REQUIRE_PARITY") is "1" or "true";

    /// <summary>
    /// How long a developer waits at most for the download. What it got until then stays in the cache, so the next run
    /// goes on from there.
    /// </summary>
    private static readonly TimeSpan DownloadLimit = TimeSpan.FromMinutes(1);

    private static readonly Lazy<Task<string>> Symbols = new(() => Task.Run(DownloadSymbolsAsync));

    /// <summary>
    /// The folder with the symbols that <see cref="MicrosoftSymbolsFixture"/> asks for. Outside the repository, so
    /// nothing of Microsoft's gets into it, and kept for the next run. CI caches it.
    /// </summary>
    public static Task<string> GetMicrosoftSymbolsAsync() => Symbols.Value;

    public static string? AlcSkipReason { get; } =
        Required || AlCompiler.IsAvailable ? null : "alc is not available here (BC DevTools not found).";

    /// <summary>
    /// Waits for the download, about 7 MB in the first run, so only a test that runs may ask (<see cref="MicrosoftSymbolsTestCase"/>).
    /// When the symbols are required there is no reason to skip: the test itself then fails with the error of the download.
    /// </summary>
    public static async Task<string?> SymbolsSkipReasonAsync()
    {
        if (Required)
            return null;

        try
        {
            await Symbols.Value;
            return null;
        }
        catch (Exception ex)
        {
            return $"Microsoft's symbols are not available here. {ex.Message}";
        }
    }

    private static async Task<string> DownloadSymbolsAsync()
    {
        var cacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".alcops", "test-symbols");
        using var downloader = new SymbolDownloader(cacheRoot, attempts: Required ? 5 : 2, TimeSpan.FromSeconds(2));
        using var limit = new CancellationTokenSource(Required ? Timeout.InfiniteTimeSpan : DownloadLimit);
        try
        {
            return await downloader.DownloadAsync(
                Path.Combine(TestAnalyzers.GetFixturePath(MicrosoftSymbolsFixture), "app.json"), limit.Token);
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested)
        {
            throw new TimeoutException($"The download took longer than {DownloadLimit.TotalSeconds} seconds.", ex);
        }
    }
}

/// <summary>A parity test that needs <c>alc</c>.</summary>
internal sealed class ParityTheoryAttribute : TheoryAttribute
{
    public ParityTheoryAttribute() => Skip = ParityPrerequisites.AlcSkipReason;
}
