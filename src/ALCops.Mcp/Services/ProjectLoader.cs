using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;

namespace ALCops.Mcp.Services;

public sealed class ProjectLoader
{
    /// <summary>The compiler accepts both, comments with a warning.</summary>
    private static readonly JsonDocumentOptions AppJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    internal static string[] EnumerateAlFiles(string projectPath) =>
        Directory.GetFiles(projectPath, "*.al", SearchOption.AllDirectories)
            .Where(f => !f.Contains(".alpackages"))
            .Select(Path.GetFullPath)
            .ToArray();

    internal const string TempFilePattern = "*" + GuardedFileWriter.TempSuffix;

    /// <summary>
    /// Deletes temp files a crashed <see cref="GuardedFileWriter"/> commit left behind under the
    /// project (outside <c>.alpackages</c>); never deletes anything else. Files younger than
    /// <paramref name="minAge"/> are kept because a concurrent write may be between creating its
    /// temp file and moving it over the target.
    /// </summary>
    /// <returns>The number of files removed.</returns>
    internal static int SweepTempFiles(string projectPath, TimeSpan minAge)
    {
        string[] candidates;
        try
        {
            candidates = Directory.GetFiles(projectPath, TempFilePattern, SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Warning: could not scan {projectPath} for stray temp files ({ex.GetType().Name}: {ex.Message}).");
            return 0;
        }

        var cutoff = DateTime.UtcNow - minAge;
        var removed = 0;

        foreach (var file in candidates.Where(f => !f.Contains(".alpackages")))
        {
            try
            {
                if (!file.EndsWith(GuardedFileWriter.TempSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (minAge > TimeSpan.Zero && File.GetLastWriteTimeUtc(file) > cutoff)
                    continue;

                File.Delete(file);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Warning: could not remove stray temp file {file} ({ex.GetType().Name}: {ex.Message}).");
            }
        }

        if (removed > 0)
            Console.Error.WriteLine($"Removed {removed} stray *{GuardedFileWriter.TempSuffix} file(s) under {projectPath}.");

        return removed;
    }

    internal static DocumentInfo CreateDocumentInfo(ProjectId projectId, string normalizedPath, string content)
    {
        var docId = DocumentId.CreateNewId(projectId, Path.GetFileName(normalizedPath));
        var sourceText = SourceText.From(content);
        var loader = TextLoader.From(TextAndVersion.Create(sourceText, VersionStamp.Create(), normalizedPath));
        return DocumentInfo.Create(docId, Path.GetFileName(normalizedPath), loader: loader, filePath: normalizedPath);
    }

    /// <summary>
    /// Reads an AL project from disk and adds it to <paramref name="workspace"/> as its app.json
    /// declares it: references, compiler and parse options, InternalsVisibleTo. The session it returns
    /// does not own the workspace.
    /// </summary>
#pragma warning disable CA1822 // Not static: the loader is a service that the session manager is given.
    internal async Task<ProjectSession> LoadProjectAsync(
        AlProjectWorkspace workspace, string projectPath, CancellationToken ct = default)
#pragma warning restore CA1822
    {
        projectPath = ProjectScope.Normalize(projectPath);

        var appJsonPath = Path.Combine(projectPath, "app.json");
        if (!File.Exists(appJsonPath))
            throw new FileNotFoundException($"No app.json found at {appJsonPath}");

        SweepTempFiles(projectPath, TimeSpan.Zero);

        var inputs = await ProjectInputs.ReadAsync(projectPath, previous: null, ct);
        var alFiles = EnumerateAlFiles(projectPath);

        if (alFiles.Length == 0)
            throw new InvalidOperationException($"No .al files found in {projectPath}");

        var projectInfo = await DescribeProjectAsync(workspace, projectPath, ct);
        var documents = ImmutableDictionary.CreateBuilder<string, TrackedDocument>(StringComparer.OrdinalIgnoreCase);
        var documentInfos = new List<DocumentInfo>();

        foreach (var alFile in alFiles)
        {
            var normalizedPath = Path.GetFullPath(alFile);

            // Stamp BEFORE reading so a write landing between stamp and read is seen as newer on the next refresh.
            var stamp = FileStamp.Of(new FileInfo(normalizedPath));
            var content = await File.ReadAllTextAsync(alFile, ct);

            var docInfo = CreateDocumentInfo(projectInfo.Id, normalizedPath, content);
            documentInfos.Add(docInfo);
            documents[normalizedPath] = new TrackedDocument(docInfo.Id, stamp);
        }

        workspace.AddProject(projectInfo.WithDocuments(documentInfos));

        return new ProjectSession(workspace, projectInfo.Id, projectPath, inputs, documents.ToImmutable());
    }

    /// <summary>
    /// Reloads the project of <paramref name="session"/> in its workspace when its app.json, package cache or config
    /// has changed since it was loaded. The .al files are not read: they have a refresh of their own. When it fails, the
    /// project stays as it was and the next call tries again. One at a time: the caller has the load gate.
    /// </summary>
    /// <returns>Whether the project was reloaded.</returns>
#pragma warning disable CA1822 // Not static, like LoadProjectAsync.
    internal async Task<bool> ReloadIfChangedAsync(ProjectSession session, CancellationToken ct)
#pragma warning restore CA1822
    {
        var inputs = await ProjectInputs.ReadAsync(session.ProjectPath, session.Inputs, ct);
        var changes = inputs.ChangesSince(session.Inputs);
        if (changes.Count > 0)
        {
            var projectInfo = await DescribeProjectAsync(session.Workspace, session.ProjectPath, ct);
            await session.Workspace.ReloadProjectAsync(
                session.ProjectId, projectInfo, inputs.PackagesChangedSince(session.Inputs), ct);
            Console.Error.WriteLine($"Reloaded {session.ProjectPath}: changed {string.Join(", ", changes)}.");
        }

        session.Inputs = inputs;
        return changes.Count > 0;
    }

    /// <summary>The project as app.json and the config declare it, without documents and without adding it.</summary>
    private static async Task<ProjectInfo> DescribeProjectAsync(
        AlProjectWorkspace workspace, string projectPath, CancellationToken ct)
    {
        var appJsonPath = Path.Combine(projectPath, "app.json");
        var appJson = await ReadAppJsonAsync(appJsonPath, ct);

        var diagnostics = new List<Diagnostic>();
        var projectInfo = workspace.CreateProject(
            projectPath, appJson, FindPackageCachePaths(projectPath), FindAssemblyProbingPaths(projectPath), diagnostics);

        foreach (var diagnostic in diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning))
            Console.Error.WriteLine($"Warning: {appJsonPath}: {diagnostic.Id}: {diagnostic.GetMessage()}");

        return projectInfo;
    }

    /// <summary>
    /// The text of app.json. Fails when it is not complete JSON: the compiler's own reader never returns
    /// from a text that ends too early, such as a file that is being saved. So the compiler must get this
    /// text and not read the file again.
    /// </summary>
    internal static async Task<string> ReadAppJsonAsync(string appJsonPath, CancellationToken ct)
    {
        var text = await File.ReadAllTextAsync(appJsonPath, ct);
        try
        {
            using var _ = JsonDocument.Parse(text, AppJsonOptions);
            return text;
        }
        catch (JsonException ex)
        {
            throw new JsonException($"{appJsonPath} is not valid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// The package cache folders, which need not exist. Honours al.packageCachePath like the AL extension does
    /// (multi-app repos routinely point every project at one shared cache), falling back to the
    /// conventional .alpackages.
    /// </summary>
    internal static List<string> GetPackageCachePaths(string projectPath) =>
        ToAbsolutePaths(projectPath, ProjectAnalyzerResolver.GetConfiguredPackageCachePaths(projectPath) ?? [".alpackages"]);

    /// <summary>The folders of <see cref="GetPackageCachePaths"/> that exist.</summary>
    private static List<string> FindPackageCachePaths(string projectPath)
    {
        var candidates = GetPackageCachePaths(projectPath);
        var packagePaths = candidates.Where(Directory.Exists).ToList();

        if (packagePaths.Count == 0)
        {
            // Not fatal — syntax-level cops still run — but symbol-dependent diagnostics will be
            // missing and this is the first place to look when get_fixes finds nothing.
            Console.Error.WriteLine(
                $"Warning: No package cache found for {projectPath} (looked in: {string.Join("; ", candidates)}). " +
                "Compilation will lack symbols; run al_downloadsymbols or check al.packageCachePath.");
        }

        return packagePaths;
    }

    /// <summary>
    /// The folders with .NET assemblies for the project's <c>dotnet</c> declarations. None when
    /// al.assemblyProbingPaths is not set, as for <c>al compile</c> without the option. The compiler
    /// skips a folder that does not exist.
    /// </summary>
    private static List<string> FindAssemblyProbingPaths(string projectPath) =>
        ToAbsolutePaths(projectPath, ProjectAnalyzerResolver.GetConfiguredAssemblyProbingPaths(projectPath) ?? []);

    /// <summary>Absolute and without duplicates; a relative entry is relative to the project folder.</summary>
    private static List<string> ToAbsolutePaths(string projectPath, IEnumerable<string> paths) =>
        paths
            .Select(p => Path.GetFullPath(p, projectPath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
