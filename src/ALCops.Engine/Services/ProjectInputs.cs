using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Dynamics.Nav.CodeAnalysis.CommandLine;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;

namespace ALCops.Engine.Services;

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
/// What a project was loaded from besides its .al files: app.json with its props file, the config files, and the packages
/// in its package caches. A project is reloaded when one of these changed (F15).
/// </summary>
internal sealed class ProjectInputs
{
    private const string PropsFileName = "Directory.App.Props.json";

    /// <summary>
    /// Stamp and text are null when the file does not exist. Also when it could not be read, so that the next call
    /// tries again; <paramref name="IsUnreadable"/> tells a file that could not be read, and of which no earlier text can
    /// be used, from one that does not exist. The path is absolute.
    /// </summary>
    private sealed record InputFile(string Path, FileStamp? Stamp, string? Text, bool IsUnreadable = false);

    /// <summary>The paths are as written, and null when they are not set or when there is a problem.</summary>
    private sealed record SettingsInput(
        InputFile File, IReadOnlyList<string>? PackageCachePaths, IReadOnlyList<string>? AssemblyProbingPaths, string? Problem);

    private sealed record PropsInput(InputFile File, string? Problem);

    private readonly string _projectPath;
    private readonly ImmutableArray<InputFile> _files;
    private readonly SettingsInput _settings;
    private readonly PropsInput? _props;
    private readonly ImmutableDictionary<string, FileStamp> _packages;

    private ProjectInputs(
        string projectPath,
        ImmutableArray<InputFile> files,
        SettingsInput settings,
        PropsInput? props,
        ImmutableDictionary<string, FileStamp> packages)
    {
        _projectPath = projectPath;
        _files = files;
        _settings = settings;
        _props = props;
        _packages = packages;
    }

    /// <summary>
    /// The package cache folders, absolute, which need not exist. Honours al.packageCachePath like the AL extension does
    /// (multi-app repos routinely point every project at one shared cache), falling back to the
    /// conventional .alpackages.
    /// </summary>
    public IReadOnlyList<string> PackageCachePaths => ResolvePackageCachePaths(_projectPath, _settings);

    /// <summary>
    /// The folders with .NET assemblies for the project's <c>dotnet</c> declarations, absolute. None when
    /// al.assemblyProbingPaths is not set, as for <c>al compile</c> without the option. The compiler
    /// skips a folder that does not exist.
    /// </summary>
    public IReadOnlyList<string> AssemblyProbingPaths => ToAbsolutePaths(_projectPath, _settings.AssemblyProbingPaths ?? []);

    /// <summary>
    /// The Directory.App.Props.json that the compiler fills app.json in from, or null: the first one from the project
    /// folder upward. The compiler gets this text and does not look for the file again. Also null when that first one
    /// could not be read and there is no earlier text to go on with: the compiler does not go on to the one above it either.
    /// </summary>
    public (string Path, string Text)? Props => _props?.File is { Text: { } text } file ? (file.Path, text) : null;

    /// <summary>Why .vscode/settings.json is ignored, or null.</summary>
    public string? SettingsProblem => _settings.Problem;

    /// <summary>
    /// The inputs of the project as they are now. Returns <paramref name="previous"/> itself when every file still has
    /// the stamp it had then; only a file with another stamp is read, and parsed. A file that cannot be read is as it was
    /// in <paramref name="previous"/>, if it was an input then; a props file that was missing then only while the lookup
    /// still ends at the file that was used. Call it before the project is read, so that a write in between is seen as a change by the next call.
    /// </summary>
    public static async Task<ProjectInputs> ReadAsync(string projectPath, ProjectInputs? previous, CancellationToken ct)
    {
        var files = ImmutableArray.CreateBuilder<InputFile>();
        await AddAsync(Path.Combine(projectPath, "app.json"));
        foreach (var path in ProjectAnalyzerResolver.GetSettingsFiles(projectPath))
            await AddAsync(path);

        // From what was read above: a settings file that is locked must not look like one without a ruleset.
        if (ProjectAnalyzerResolver.FindRulesetPath(projectPath, path => Find(files, Path.GetFullPath(path))?.Text) is { } ruleset)
            await AddAsync(Path.GetFullPath(ruleset));

        // The missing ones are inputs as well: one that appears takes the place of the one above it.
        InputFile? propsFile = null;
        int? appearedLocked = null;
        for (var folder = projectPath; propsFile is null && !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var (file, isLocked) = await AddAsync(Path.Combine(folder, PropsFileName));
            if (file.Text is not null || file.IsUnreadable)
                propsFile = file;
            else if (isLocked)
                appearedLocked ??= files.Count - 1;
        }

        // One that appeared locked counts as missing only while the lookup still ends at the file that was used before, so
        // that it changes nothing. Otherwise the lookup stops at the locked one, as the compiler's does.
        // A file that could not be read before was not used, so it does not count.
        var endedAt = previous?._props?.File;
        if (appearedLocked is { } index
            && (endedAt is { IsUnreadable: true } || !ProjectScope.PathComparer.Equals(propsFile?.Path, endedAt?.Path)))
        {
            propsFile = files[index] with { IsUnreadable = true };
            files.Count = index;
            files.Add(propsFile);
        }

        var settingsFile = Find(files, ProjectAnalyzerResolver.GetVsCodeSettingsPath(projectPath))!;
        var settings = previous?._settings is { } s && s.File == settingsFile ? s : ParseSettings(settingsFile);
        var props = previous?._props is { } p && p.File == propsFile ? p : propsFile is null ? null : ParseProps(propsFile);
        var packages = FindPackages(ResolvePackageCachePaths(projectPath, settings));
        return previous is not null
            && files.SequenceEqual(previous._files)
            && !HaveChanged(packages, previous._packages)
                ? previous
                : new ProjectInputs(projectPath, files.ToImmutable(), settings, props, packages);

        // IsLocked: the file exists and could not be read now, whatever the input says.
        async Task<(InputFile File, bool IsLocked)> AddAsync(string path)
        {
            var known = previous is null ? null : Find(previous._files, path);
            var stamp = FileStamp.OfExisting(path);
            var read = stamp is null ? new InputFile(path, null, null)
                : known is not null && known.Stamp == stamp ? known
                : await ProjectSession.TryReadAsync(path, ct) is { } text ? new InputFile(path, stamp, text)
                : null;
            var file = read ?? known ?? new InputFile(path, null, null, IsUnreadable: true);
            files.Add(file);
            return (file, read is null);
        }
    }

    /// <summary>
    /// Fails when the settings or the props file cannot be used, because it is being saved or has a typo, and that is new
    /// since <paramref name="previous"/>. A reload without it would take the package cache or the variables away from the
    /// project. It takes nothing away when the file could not be used then either.
    /// </summary>
    /// <exception cref="JsonException">It names the file.</exception>
    public void ThrowIfBrokenSince(ProjectInputs previous)
    {
        if (previous._settings.Problem is null && _settings.Problem is { } settingsProblem)
            throw new JsonException($"{_settings.File.Path} cannot be used: {settingsProblem}");
        if (previous._props?.Problem is null && _props?.Problem is { } propsProblem)
            throw new JsonException($"{_props.File.Path} cannot be used: {propsProblem}");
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
                .Where(path => Find(_files, path)?.Text != Find(previous._files, path)?.Text)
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

    private static InputFile? Find(IEnumerable<InputFile> files, string path) =>
        files.FirstOrDefault(file => ProjectScope.PathComparer.Equals(file.Path, path));

    private static SettingsInput ParseSettings(InputFile file)
    {
        try
        {
            return new SettingsInput(
                file,
                file.Text is null ? null : ProjectAnalyzerResolver.ParsePaths(file.Text, "al.packageCachePath"),
                file.Text is null ? null : ProjectAnalyzerResolver.ParsePaths(file.Text, "al.assemblyProbingPaths"),
                Problem: null);
        }
        catch (JsonException ex)
        {
            return new SettingsInput(file, null, null, ex.Message);
        }
    }

    /// <summary>The compiler's own reader decides. It reports a file that it cannot use, and goes on without it.</summary>
    private static PropsInput ParseProps(InputFile file)
    {
        if (file.Text is null)
            return new PropsInput(file, "it cannot be read");

        var diagnostics = new List<Diagnostic>();
        var props = ProjectManifestProps.ReadFromString(file.Path, file.Text, diagnostics);
        return new PropsInput(file, props is null ? string.Join("; ", diagnostics.Select(d => d.GetMessage())) : null);
    }

    private static List<string> ResolvePackageCachePaths(string projectPath, SettingsInput settings) =>
        ToAbsolutePaths(projectPath, settings.PackageCachePaths ?? [".alpackages"]);

    /// <summary>Absolute and without duplicates; a relative entry is relative to the project folder.</summary>
    private static List<string> ToAbsolutePaths(string projectPath, IEnumerable<string> paths) =>
        paths
            .Select(p => Path.GetFullPath(p, projectPath))
            .Distinct(ProjectScope.PathComparer)
            .ToList();

    /// <summary>The files that the compiler looks at: every <c>.app</c> in the package caches, subfolders included.</summary>
    private static ImmutableDictionary<string, FileStamp> FindPackages(IEnumerable<string> packageCachePaths)
    {
        var packages = ImmutableDictionary.CreateBuilder<string, FileStamp>(ProjectScope.PathComparer);
        foreach (var folder in packageCachePaths.Where(Directory.Exists))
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
