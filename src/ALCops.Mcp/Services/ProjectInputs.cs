using System.Collections.Immutable;

namespace ALCops.Mcp.Services;

internal readonly record struct FileStamp(long Length, DateTime LastWriteTimeUtc)
{
    public static FileStamp Of(FileInfo fi) => new(fi.Length, fi.LastWriteTimeUtc);

    /// <summary>The stamp of the file, or null when there is none.</summary>
    public static FileStamp? OfExisting(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? Of(file) : null;
    }
}

/// <summary>
/// What a project was loaded from besides its .al files: app.json, the config files, and the packages in its package
/// caches. A project is reloaded when one of these changed (F15).
/// </summary>
internal sealed class ProjectInputs
{
    /// <summary>
    /// Stamp and text are null when the file does not exist. Also when it could not be read, so that the next call
    /// tries again. The path is absolute.
    /// </summary>
    private sealed record InputFile(string Path, FileStamp? Stamp, string? Text);

    private readonly string _projectPath;
    private readonly ImmutableArray<InputFile> _files;
    private readonly ImmutableDictionary<string, FileStamp> _packages;

    private ProjectInputs(
        string projectPath, ImmutableArray<InputFile> files, ImmutableDictionary<string, FileStamp> packages)
    {
        _projectPath = projectPath;
        _files = files;
        _packages = packages;
    }

    /// <summary>
    /// The inputs of the project as they are now. Returns <paramref name="previous"/> itself when every file still has
    /// the stamp it had then; only a file with another stamp is read. Call it before the project is read, so that a
    /// write in between is seen as a change by the next call.
    /// </summary>
    public static async Task<ProjectInputs> ReadAsync(string projectPath, ProjectInputs? previous, CancellationToken ct)
    {
        string[] paths = [Path.Combine(projectPath, "app.json"), .. ProjectAnalyzerResolver.GetConfigurationFiles(projectPath)];
        var files = ImmutableArray.CreateBuilder<InputFile>(paths.Length);
        foreach (var path in paths)
        {
            var known = previous?.Find(path);
            var stamp = FileStamp.OfExisting(path);
            if (known is not null && known.Stamp == stamp)
                files.Add(known);
            else if (stamp is null)
                files.Add(new InputFile(path, null, null));
            else if (await ProjectSession.TryReadAsync(path, ct) is { } text)
                files.Add(new InputFile(path, stamp, text));
            else
                files.Add(known ?? new InputFile(path, null, null));
        }

        var packages = FindPackages(projectPath);
        return previous is not null
            && files.SequenceEqual(previous._files)
            && !HaveChanged(packages, previous._packages)
                ? previous
                : new ProjectInputs(projectPath, files.ToImmutable(), packages);
    }

    /// <summary>
    /// What has other content than in <paramref name="previous"/>, for the log: the files, and
    /// <c>package cache</c>. Empty when only stamps differ. A package counts as changed by its stamp.
    /// </summary>
    public IReadOnlyList<string> ChangesSince(ProjectInputs previous)
    {
        return
        [
            .. _files.Concat(previous._files)
                .Select(file => file.Path)
                .Distinct(ProjectScope.PathComparer)
                .Where(path => Find(path)?.Text != previous.Find(path)?.Text)
                .Select(path => Path.GetRelativePath(_projectPath, path)),
            .. PackagesChangedSince(previous) ? ["package cache"] : Array.Empty<string>(),
        ];
    }

    /// <summary>Also when other folders are the package caches now.</summary>
    public bool PackagesChangedSince(ProjectInputs previous) => HaveChanged(_packages, previous._packages);

    private static bool HaveChanged(
        ImmutableDictionary<string, FileStamp> packages, ImmutableDictionary<string, FileStamp> previous) =>
        packages.Count != previous.Count
        || packages.Any(package => !previous.TryGetValue(package.Key, out var stamp) || stamp != package.Value);

    private InputFile? Find(string path) => _files.FirstOrDefault(file => ProjectScope.PathComparer.Equals(file.Path, path));

    /// <summary>The files that the compiler looks at: every <c>.app</c> in the package caches, subfolders included.</summary>
    private static ImmutableDictionary<string, FileStamp> FindPackages(string projectPath)
    {
        var packages = ImmutableDictionary.CreateBuilder<string, FileStamp>(ProjectScope.PathComparer);
        foreach (var folder in ProjectLoader.GetPackageCachePaths(projectPath).Where(Directory.Exists))
        {
            try
            {
                foreach (var package in new DirectoryInfo(folder).EnumerateFiles("*.app", SearchOption.AllDirectories))
                    packages[package.FullName] = FileStamp.Of(package);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The compiler reports a folder that it cannot read itself (AL1023).
            }
        }

        return packages.ToImmutable();
    }
}
