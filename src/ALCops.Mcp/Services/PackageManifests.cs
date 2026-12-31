using Microsoft.Dynamics.Nav.CodeAnalysis.Packaging;

namespace ALCops.Mcp.Services;

/// <summary>
/// The manifests of the packages in the package caches, each read once for as long as its file stays the same.
/// A cache with the Microsoft apps takes about half a second to read, and projects often share one. Not
/// thread-safe.
/// </summary>
internal sealed class PackageManifests
{
    private readonly Dictionary<string, (FileStamp Stamp, NavAppManifest? Manifest)> _manifests = new(StringComparer.Ordinal);

    /// <summary>
    /// The packages in <paramref name="packageCachePaths"/>, subfolders included, as the compiler looks for
    /// them. One that cannot be read is left out: the compiler reports it when a project needs it.
    /// </summary>
    public List<NavAppManifest> ReadAll(IEnumerable<string> packageCachePaths) =>
        [.. packageCachePaths.Distinct().SelectMany(FindPackages).Select(Read).OfType<NavAppManifest>()];

    private static List<FileInfo> FindPackages(string folder)
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateFiles("*.app", SearchOption.AllDirectories)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private NavAppManifest? Read(FileInfo package)
    {
        try
        {
            var stamp = FileStamp.Of(package);
            if (_manifests.TryGetValue(package.FullName, out var known) && known.Stamp == stamp)
                return known.Manifest;

            using var stream = new FileStream(package.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            NavAppManifest? manifest = null;
            try
            {
                manifest = NavAppManifest.ReadFromPackage(stream);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Not a package, whatever the compiler's reader throws for it. Known from now on.
            }

            _manifests[package.FullName] = (stamp, manifest);
            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Being written, for example: the next look reads it.
            return null;
        }
    }
}
