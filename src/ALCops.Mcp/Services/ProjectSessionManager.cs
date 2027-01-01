using System.Collections.Concurrent;

namespace ALCops.Mcp.Services;

/// <summary>
/// Owns the one <see cref="AlProjectWorkspace"/> and hands out a <see cref="ProjectSession"/> per project in it.
/// </summary>
public sealed class ProjectSessionManager : IDisposable
{
    private readonly ProjectLoader _loader;
    private readonly AlProjectWorkspace _workspace = new();
    private readonly ConcurrentDictionary<string, ProjectSession> _sessions = new(ProjectScope.PathComparer);

    /// <summary>
    /// One first load at a time, up to and including the synchronization of the project references. In a
    /// shared workspace, two first calls for the same project would leave it in there twice. Never
    /// disposed: it holds no wait handle, and a load may still be in it.
    /// </summary>
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private volatile bool _disposed;

    public ProjectSessionManager(ProjectLoader loader)
    {
        _loader = loader;
    }

    /// <summary>
    /// Gets an existing session (refreshing it from disk) or loads the project for the first time. After a
    /// load, every loaded project references the loaded projects it depends on. Those are refreshed as
    /// well, because the project compiles against their source.
    /// </summary>
    /// <exception cref="ProjectConflictException">The project cannot be loaded next to the loaded ones.</exception>
    public async Task<ProjectSession> GetOrLoadProjectAsync(string projectPath, CancellationToken ct = default)
    {
        var normalizedPath = ProjectScope.Normalize(projectPath);
        var justLoaded = false;

        if (!_sessions.TryGetValue(normalizedPath, out var session))
        {
            await _loadGate.WaitAsync(ct);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (!_sessions.TryGetValue(normalizedPath, out session))
                {
                    session = await _loader.LoadProjectAsync(_workspace, normalizedPath, ct);
                    _workspace.SynchronizeProjectReferences();
                    _sessions[normalizedPath] = session;
                    justLoaded = true;
                }
            }
            finally
            {
                _loadGate.Release();
            }
        }

        if (!justLoaded)
            await session.RefreshFromDiskAsync(ct);

        await RefreshDependenciesAsync(session, ct);
        return session;
    }

    private async Task RefreshDependenciesAsync(ProjectSession session, CancellationToken ct)
    {
        var dependencies = _workspace.CurrentSolution.GetProjectDependencyGraph()
            .GetProjectsThatThisProjectTransitivelyDependsOn(session.ProjectId);

        foreach (var dependency in _sessions.Values.Where(s => dependencies.Contains(s.ProjectId)))
        {
            try
            {
                await dependency.RefreshFromDiskAsync(ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The caller asked for another project, which still compiles against what was loaded.
                Console.Error.WriteLine(
                    $"Warning: could not refresh {dependency.ProjectPath}, which {session.ProjectPath} depends on " +
                    $"({ex.GetType().Name}: {ex.Message}).");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var session in _sessions.Values)
            session.Dispose();
        _sessions.Clear();
        _workspace.Dispose();
    }
}
