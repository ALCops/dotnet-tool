using System.IO.Compression;
using System.Net;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.CommandLine;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Packaging;

namespace ALCops.Mcp.Tests.Parity;

/// <summary>
/// Downloads the symbol packages that an app.json asks for, with everything they depend on, from Microsoft's
/// public NuGet feeds (D28). These are the feeds of almcp's <c>al_downloadsymbols</c> with
/// <c>globalSourcesOnly</c>. Each package goes into the cache once; a complete cache needs no network.
///
/// <para>The versions are exact, so every run compiles against the same symbols: a dependency in app.json has the
/// version it states there, and what Microsoft's packages depend on has the version of <c>application</c>, because
/// Microsoft publishes one build of all of them together. Almcp takes the newest build instead.</para>
/// </summary>
internal sealed class SymbolDownloader : IDisposable
{
    private const string Feeds = "https://pkgs.dev.azure.com/dynamicssmb2/DynamicsBCPublicFeeds/_packaging";
    private const string Microsoft = "Microsoft";

    private readonly HttpClient _http;
    private readonly string _cacheRoot;
    private readonly int _attempts;
    private readonly TimeSpan _retryDelay;

    /// <summary>A downloader that keeps the packages in <paramref name="cacheRoot"/>.</summary>
    /// <param name="cacheRoot">Gets one folder per BC version.</param>
    /// <param name="attempts">How often a request that fails in a way that can pass is sent.</param>
    /// <param name="retryDelay">The wait before the second attempt; it doubles before each next one.</param>
    /// <param name="handler">For the tests of this class.</param>
    public SymbolDownloader(string cacheRoot, int attempts, TimeSpan retryDelay, HttpMessageHandler? handler = null)
    {
        _cacheRoot = cacheRoot;
        _attempts = attempts;
        _retryDelay = retryDelay;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The package cache folder with every package that <paramref name="appJsonPath"/> needs.</summary>
    public async Task<string> DownloadAsync(string appJsonPath, CancellationToken ct = default)
    {
        var references = ReadAppJson(appJsonPath);
        var bcVersion = references.FirstOrDefault(r => r.IsApplicationSymbolReference())?.Version
            ?? throw new InvalidOperationException($"{appJsonPath} has no 'application', which pins the BC version.");
        var folder = Directory.CreateDirectory(Path.Combine(_cacheRoot, bcVersion.ToString())).FullName;

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<SymbolReferenceSpecification>(references.Where(r => known.Add(KeyOf(r))));
        while (queue.TryDequeue(out var package))
        {
            var path = Path.Combine(folder, $"{package.Publisher}_{package.Name}_{package.Version}.app");
            if (!File.Exists(path))
                await DownloadPackageAsync(package, path, ct);

            foreach (var dependency in ReadPackage(path).Where(r => known.Add(KeyOf(r))))
                queue.Enqueue(IsMicrosoft(dependency) ? dependency.WithVersion(bcVersion) : dependency);
        }

        return folder;
    }

    /// <summary>
    /// The address of a package. The ID is <c>publisher.name.symbols.appid</c> without the characters that NuGet does
    /// not allow; the platform and the application have a short ID of their own.
    /// </summary>
    internal static Uri PackageUri(SymbolReferenceSpecification package)
    {
        var feed = IsMicrosoft(package) ? "MSSymbolsV2" : "AppSourceSymbols";
        var id = package switch
        {
            _ when package.IsPlatformSymbolReference() => "microsoft.platform.symbols",
            _ when package.IsApplicationSymbolReference() => "microsoft.application.symbols",
            _ => $"{IdPart(package.Publisher)}.{IdPart(package.Name)}.symbols.{package.AppId}".ToLowerInvariant(),
        };
        // NuGet leaves out a fourth number that is 0.
        var version = package.Version.ToString(package.Version.Revision > 0 ? 4 : 3);
        return new Uri($"{Feeds}/{feed}/nuget/v3/flat2/{id}/{version}/{id}.{version}.nupkg");
    }

    private static string IdPart(string value) =>
        string.Concat(value.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));

    private static bool IsMicrosoft(SymbolReferenceSpecification package) =>
        package.Publisher.Equals(Microsoft, StringComparison.OrdinalIgnoreCase);

    private static string KeyOf(SymbolReferenceSpecification package) => $"{package.Publisher}_{package.Name}";

    private static List<SymbolReferenceSpecification> ReadAppJson(string appJsonPath)
    {
        var manifest = ProjectManifest.ReadFromString(appJsonPath, File.ReadAllText(appJsonPath), new List<Diagnostic>())
            ?? throw new InvalidOperationException($"The compiler could not read {appJsonPath}.");
        return [.. manifest.GetAllReferences()];
    }

    private static List<SymbolReferenceSpecification> ReadPackage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = NavAppPackageReader.Create(stream);
            // Every package names the platform, in its lowest version; the one of app.json is known by now.
            return [.. reader.ReadNavAppManifest().GetAllReferences().Where(r => !r.IsPlatformSymbolReference())];
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not read the symbol package {path}. Delete it to download it again. {ex.Message}", ex);
        }
    }

    private async Task DownloadPackageAsync(SymbolReferenceSpecification package, string path, CancellationToken ct)
    {
        var uri = PackageUri(package);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var nupkg = await _http.GetByteArrayAsync(uri, ct);
                await ExtractAppAsync(nupkg, uri, path, ct);
                return;
            }
            catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested && attempt < _attempts)
            {
                await Task.Delay(_retryDelay * Math.Pow(2, attempt - 1), ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                throw new InvalidOperationException(
                    $"Could not download {package.Name} {package.Version} from {uri} (attempt {attempt}): {ex.Message}", ex);
            }
        }
    }

    /// <summary>
    /// No answer, a time-out, a server that is busy or broken, or a file that is not a zip. Not a package that the feed
    /// does not have.
    /// </summary>
    private static bool IsTransient(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: { } status } =>
            status >= HttpStatusCode.InternalServerError
            || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests,
        HttpRequestException or OperationCanceledException or InvalidDataException => true,
        _ => false,
    };

    /// <summary>Writes through a temporary file, so a run that is broken off leaves no half package behind.</summary>
    private static async Task ExtractAppAsync(byte[] nupkg, Uri uri, string path, CancellationToken ct)
    {
        using var zip = new ZipArchive(new MemoryStream(nupkg), ZipArchiveMode.Read);
        var entry = zip.Entries.SingleOrDefault(e => e.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"{uri} has no .app file.");

        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var source = entry.Open())
            await using (var target = File.Create(temp))
                await source.CopyToAsync(target, ct);

            File.Move(temp, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another test run was first, with the same package.
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
