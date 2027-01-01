using System.Collections.Immutable;
using Microsoft.Dynamics.Nav.CodeAnalysis;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;

namespace ALCops.Mcp.Services;

internal sealed record TrackedDocument(DocumentId Id, FileStamp Stamp);

public readonly record struct RefreshSummary(int Updated, int Added, int Removed)
{
    public bool Any => Updated + Added + Removed > 0;
}

/// <summary>
/// One loaded AL project: its id in the shared workspace, its tracked documents and the gate of its
/// refresh. It does not own the workspace, which holds the other projects as well; the
/// <see cref="ProjectSessionManager"/> does.
/// </summary>
public sealed class ProjectSession : IDisposable
{
    private volatile bool _disposed;
    private ImmutableDictionary<string, TrackedDocument> _documents;
    private ImmutableDictionary<string, DocumentId> _filePathToDocumentId;

    /// <summary>Held by a running refresh. Never disposed: it holds no wait handle, and a refresh may still be in it.</summary>
    internal SemaphoreSlim RefreshGate { get; } = new(1, 1);

    /// <summary>What the project was last loaded from. Written inside the load gate of the <see cref="ProjectSessionManager"/>.</summary>
    internal ProjectInputs Inputs { get; set; }

    internal AlProjectWorkspace Workspace { get; }
    public ProjectId ProjectId { get; }
    public string ProjectPath { get; }
    public ImmutableDictionary<string, DocumentId> FilePathToDocumentId => _filePathToDocumentId;
    internal ImmutableDictionary<string, TrackedDocument> TrackedDocuments => _documents;

    internal ProjectSession(
        AlProjectWorkspace workspace,
        ProjectId projectId,
        string projectPath,
        ProjectInputs inputs,
        ImmutableDictionary<string, TrackedDocument> documents)
    {
        Workspace = workspace;
        ProjectId = projectId;
        ProjectPath = projectPath;
        Inputs = inputs;
        _documents = documents;
        _filePathToDocumentId = BuildDocumentIdMap(documents);
    }

    /// <summary>
    /// Gets the current project from the workspace's solution.
    /// </summary>
    public Project GetProject() => Workspace.CurrentSolution.GetProject(ProjectId)!;

    /// <summary>
    /// Gets the compilation for the project.
    /// </summary>
    public ValueTask<Compilation> GetCompilationAsync(CancellationToken ct = default) =>
        Workspace.GetCompilationAsync(GetProject(), ct);

    /// <summary>
    /// Gets a Document by file path.
    /// </summary>
    public Document? GetDocument(string filePath) => GetDocument(Workspace.CurrentSolution, filePath);

    /// <summary>
    /// The document in <paramref name="solution"/>, a snapshot of the workspace. Work that compares two
    /// solutions has to stay on one snapshot: a load of another project changes the current one.
    /// </summary>
    internal Document? GetDocument(Solution solution, string filePath) =>
        _documents.TryGetValue(Path.GetFullPath(filePath), out var tracked)
            ? solution.GetDocument(tracked.Id)
            : null;

    /// <summary>
    /// Incrementally syncs the .al files with on-disk changes: only changed/added/removed
    /// documents are touched, so untouched documents keep their DocumentId and compilation state.
    /// The other <see cref="Inputs"/> are the <see cref="ProjectSessionManager"/>'s, which reloads the project.
    /// Mutations go through Workspace.OnDocument* (like almcp's ProjectWatcher), never
    /// TryApplyChanges on a forked solution.
    /// </summary>
    public async Task<RefreshSummary> RefreshFromDiskAsync(CancellationToken ct = default)
    {
        await RefreshGate.WaitAsync(ct);
        ImmutableDictionary<string, TrackedDocument>.Builder? newDocs = null;
        int updated = 0, added = 0, removed = 0;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // The age guard keeps the temp file of a concurrent apply_fix_all that is mid-commit.
            ProjectLoader.SweepTempFiles(ProjectPath, TimeSpan.FromSeconds(30));

            var onDisk = new HashSet<string>(
                ProjectLoader.EnumerateAlFiles(ProjectPath),
                StringComparer.OrdinalIgnoreCase);

            newDocs = _documents.ToBuilder();

            // Tracked but not on disk → remove (OnDocument* calls are in-memory only)
            foreach (var (path, tracked) in _documents)
            {
                if (onDisk.Contains(path))
                    continue;

                await Workspace.RemoveDocumentAsync(tracked.Id);
                newDocs.Remove(path);
                removed++;
            }

            // On disk: added or potentially updated
            foreach (var path in onDisk)
            {
                ct.ThrowIfCancellationRequested();

                if (_documents.TryGetValue(path, out var tracked))
                {
                    var stamp = TryStat(path);
                    if (stamp is null)
                        continue;

                    if (stamp.Value == tracked.Stamp)
                        continue;

                    var newText = await TryReadAsync(path, ct);
                    if (newText is null)
                        continue;

                    var doc = Workspace.CurrentSolution.GetDocument(tracked.Id);
                    if (doc is null)
                        continue;

                    var currentText = (await doc.GetTextAsync(ct)).ToString();
                    if (!string.Equals(currentText, newText, StringComparison.Ordinal))
                    {
                        await Workspace.UpdateDocumentTextAsync(tracked.Id, SourceText.From(newText));
                        updated++;
                    }

                    // An edit that keeps both length and mtime identical is missed (FAT-class 2s
                    // timestamps only); the content compare protects the other direction (touch /
                    // git checkout without content change keeps compilation state).
                    newDocs[path] = tracked with { Stamp = stamp.Value };
                }
                else
                {
                    var stamp = TryStat(path);
                    if (stamp is null)
                        continue;

                    var content = await TryReadAsync(path, ct);
                    if (content is null)
                        continue;

                    // OnDocument* calls are in-memory only
                    var docInfo = ProjectLoader.CreateDocumentInfo(ProjectId, path, content);
                    await Workspace.AddDocumentAsync(docInfo);

                    newDocs[path] = new TrackedDocument(docInfo.Id, stamp.Value);
                    added++;
                }
            }

            var summary = new RefreshSummary(updated, added, removed);

            if (summary.Any)
            {
                Console.Error.WriteLine(
                    $"Refreshed {ProjectPath}: {updated} updated, {added} added, {removed} removed .al file(s).");
            }

            return summary;
        }
        finally
        {
            if (newDocs is not null)
            {
                _documents = newDocs.ToImmutable();
                if (added + removed > 0)
                    _filePathToDocumentId = BuildDocumentIdMap(_documents);
            }

            RefreshGate.Release();
        }
    }

    /// <summary>
    /// Refuses further refreshes and waits up to 5 seconds for a running one. The workspace stays: it is
    /// shared, and its owner disposes it.
    /// </summary>
    public void Dispose() => Stop(TimeSpan.FromSeconds(5));

    /// <summary><see cref="Dispose"/> with a wait of its own. False when a refresh is still running after it.</summary>
    internal bool Stop(TimeSpan timeout)
    {
        _disposed = true;
        if (!RefreshGate.Wait(timeout))
            return false;

        RefreshGate.Release();
        return true;
    }

    internal static FileStamp? TryStat(string path)
    {
        try
        {
            return FileStamp.Of(new FileInfo(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Warning: could not read {path} during refresh ({ex.GetType().Name}); skipped this round.");
            return null;
        }
    }

    internal static async Task<string?> TryReadAsync(string path, CancellationToken ct)
    {
        try
        {
            return await File.ReadAllTextAsync(path, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Warning: could not read {path} during refresh ({ex.GetType().Name}); skipped this round.");
            return null;
        }
    }

    private static ImmutableDictionary<string, DocumentId> BuildDocumentIdMap(
        ImmutableDictionary<string, TrackedDocument> documents) =>
        documents.ToImmutableDictionary(
            kv => kv.Key, kv => kv.Value.Id, StringComparer.OrdinalIgnoreCase);
}
