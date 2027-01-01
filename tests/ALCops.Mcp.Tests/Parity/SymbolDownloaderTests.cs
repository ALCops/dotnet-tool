using System.IO.Compression;
using System.Net;
using ALCops.Mcp.Tests.Spikes;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Xunit;

namespace ALCops.Mcp.Tests.Parity;

/// <summary>The download that the parity tests rest on, against a feed in memory.</summary>
public sealed class SymbolDownloaderTests : IDisposable
{
    private const string Feeds = "https://pkgs.dev.azure.com/dynamicssmb2/DynamicsBCPublicFeeds/_packaging";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-symbols-{Guid.NewGuid():N}");
    private readonly FakeFeed _feed = new();

    private string Cache => Path.Combine(_root, "cache");

    public void Dispose()
    {
        _feed.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    [Fact]
    public void PackageUri_FollowsTheNamingOfMicrosoftsFeeds()
    {
        var appId = new Guid("8fc50dfb-d338-4fd9-9499-5e44cc8cbf50");

        Assert.Equal(
            [
                $"{Feeds}/MSSymbolsV2/nuget/v3/flat2/microsoft.platform.symbols/28.0.48222/microsoft.platform.symbols.28.0.48222.nupkg",
                $"{Feeds}/MSSymbolsV2/nuget/v3/flat2/microsoft.application.symbols/28.0.1.2/microsoft.application.symbols.28.0.1.2.nupkg",
                $"{Feeds}/MSSymbolsV2/nuget/v3/flat2/microsoft.email-smtpapi.symbols.{appId}/28.0.1.2/microsoft.email-smtpapi.symbols.{appId}.28.0.1.2.nupkg",
                $"{Feeds}/AppSourceSymbols/nuget/v3/flat2/apublisher.anapp.symbols.{appId}/1.0.0/apublisher.anapp.symbols.{appId}.1.0.0.nupkg",
            ],
            new SymbolReferenceSpecification[]
            {
                SymbolReferenceSpecification.PlatformReference(new Version(28, 0, 48222, 0)),
                SymbolReferenceSpecification.ApplicationReference(new Version(28, 0, 1, 2)),
                new("Microsoft", "Email - SMTP API", new Version(28, 0, 1, 2), appId: appId),
                new("A Publisher", "An App", new Version(1, 0, 0, 0), appId: appId),
            }.Select(p => SymbolDownloader.PackageUri(p).AbsoluteUri));
    }

    /// <summary>
    /// The application package here depends on version 1.0.0.0 of an app, and gets the version of the application. The
    /// first answer for it is an error that passes.
    /// </summary>
    [AlCompilerFact]
    public async Task DownloadAsync_GetsWhatAPackageDependsOnInTheVersionOfTheApplication_AndOnlyOnce()
    {
        var (application, dependency) = await BuildApplicationAsync();
        _feed.Answer("microsoft.application.symbols.1.2.3.4.nupkg", HttpStatusCode.OK, Nupkg(application));
        _feed.Answer("microsoft.dependency.symbols.00000000-0000-0000-0000-000000000006.1.2.3.4.nupkg",
            HttpStatusCode.ServiceUnavailable, []);
        _feed.Answer("microsoft.dependency.symbols.00000000-0000-0000-0000-000000000006.1.2.3.4.nupkg",
            HttpStatusCode.OK, Nupkg(dependency));

        var folder = await DownloadAsync(attempts: 2);

        Assert.Equal(Path.Combine(Cache, "1.2.3.4"), folder);
        Assert.Equal(
            ["Microsoft_Application_1.2.3.4.app", "Microsoft_Dependency_1.2.3.4.app"],
            FilesIn(folder));
        Assert.Equal(3, _feed.Requests);

        await DownloadAsync(attempts: 1);
        Assert.Equal(3, _feed.Requests);
    }

    [Fact]
    public async Task DownloadAsync_NamesThePackageAndTheAddress_AndDoesNotRetry_WhenTheFeedDoesNotHaveIt()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DownloadAsync(attempts: 3));

        Assert.StartsWith(
            $"Could not download Application 1.2.3.4 from {Feeds}/MSSymbolsV2/", failure.Message, StringComparison.Ordinal);
        Assert.Contains("404", failure.Message, StringComparison.Ordinal);
        Assert.Equal(1, _feed.Requests);
    }

    [Fact]
    public async Task DownloadAsync_LeavesNothingInTheCache_WhenTheFeedKeepsSendingAnErrorPage()
    {
        for (var i = 0; i < 2; i++)
            _feed.Answer("microsoft.application.symbols.1.2.3.4.nupkg", HttpStatusCode.OK, "<html>"u8.ToArray());

        await Assert.ThrowsAsync<InvalidOperationException>(() => DownloadAsync(attempts: 2));

        Assert.Equal(2, _feed.Requests);
        Assert.Empty(FilesIn(Path.Combine(Cache, "1.2.3.4")));
    }

    [Fact]
    public async Task DownloadAsync_NamesTheFile_WhenAPackageInTheCacheIsDamaged()
    {
        var package = Path.Combine(
            Directory.CreateDirectory(Path.Combine(Cache, "1.2.3.4")).FullName, "Microsoft_Application_1.2.3.4.app");
        await File.WriteAllTextAsync(package, "damaged");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DownloadAsync(attempts: 1));

        Assert.Contains(package, failure.Message, StringComparison.Ordinal);
        Assert.NotNull(failure.InnerException);
        Assert.Equal(0, _feed.Requests);
    }

    private async Task<string> DownloadAsync(int attempts)
    {
        Directory.CreateDirectory(_root);
        var appJson = Path.Combine(_root, "app.json");
        await File.WriteAllTextAsync(appJson,
            """
            {
              "id": "00000000-0000-0000-0000-000000000099", "name": "App", "publisher": "ALCops", "version": "1.0.0.0",
              "application": "1.2.3.4", "runtime": "15.0"
            }
            """);
        using var downloader = new SymbolDownloader(Cache, attempts, TimeSpan.FromMilliseconds(1), _feed);
        return await downloader.DownloadAsync(appJson);
    }

    /// <summary>Two packages of our own under Microsoft's names: an application and the app that it depends on.</summary>
    private async Task<(string Application, string Dependency)> BuildApplicationAsync()
    {
        var dependency = CopyFixture("Dependency");
        TestAnalyzers.SetAppJson(dependency, "publisher", "\"Microsoft\"");
        var application = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(application, "publisher", "\"Microsoft\"");
        TestAnalyzers.SetAppJson(application, "name", "\"Application\"");
        TestAnalyzers.SetAppJson(application, "version", "\"1.2.3.4\"");
        TestAnalyzers.SetAppJson(application, "dependencies",
            """[{ "id": "00000000-0000-0000-0000-000000000006", "name": "Dependency", "publisher": "Microsoft", "version": "1.0.0.0" }]""");

        var packageCache = Directory.CreateDirectory(Path.Combine(application, ".alpackages")).FullName;
        var dependencyPackage = Path.Combine(packageCache, "dependency.app");
        var applicationPackage = Path.Combine(_root, "application.app");
        Assert.Empty(await AlCompiler.CompileAsync(dependency, dependencyPackage));
        Assert.Empty(await AlCompiler.CompileAsync(application, applicationPackage));
        return (applicationPackage, dependencyPackage);
    }

    private string CopyFixture(string name)
    {
        var destination = Path.Combine(_root, name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), destination);
        return destination;
    }

    private static byte[] Nupkg(string appPath)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntryFromFile(appPath, Path.GetFileName(appPath));
        return buffer.ToArray();
    }

    private static string[] FilesIn(string folder) => [.. new DirectoryInfo(folder).GetFiles().Select(f => f.Name).Order()];

    /// <summary>Gives each file the answers it was told, in order, and then 404.</summary>
    private sealed class FakeFeed : HttpMessageHandler
    {
        private readonly Dictionary<string, Queue<(HttpStatusCode Status, byte[] Content)>> _answers = [];

        public int Requests { get; private set; }

        public void Answer(string file, HttpStatusCode status, byte[] content)
        {
            if (!_answers.TryGetValue(file, out var answers))
                _answers[file] = answers = new();
            answers.Enqueue((status, content));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            var (status, content) = _answers.TryGetValue(request.RequestUri!.Segments[^1], out var answers)
                && answers.TryDequeue(out var answer) ? answer : (HttpStatusCode.NotFound, []);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(content) });
        }
    }
}
