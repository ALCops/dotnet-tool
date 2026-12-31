using System.Collections.Concurrent;

namespace ALCops.Mcp.Services;

/// <summary>
/// Owns the one <see cref="AlProjectWorkspace"/> and hands out a <see cref="ProjectSession"/> per project in it.
/// </summary>
public sealed class ProjectSessionManager : IDisposable
{
    private readonly ProjectLoader _loader;
    private readonly AlProjectWorkspace _workspace = new();
    private readonly ConcurrentDictionary<string, ProjectSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One first load at a time. In a shared workspace, two first calls for the same project would leave
    /// it in there twice. Never disposed: it holds no wait handle, and a load may still be in it.
    /// </summary>
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private volatile bool _disposed;

    public ProjectSessionManager(ProjectLoader loader)
    {
        _loader = loader;
    }

    /// <summary>
    /// Gets an existing session (refreshing it from disk) or loads the project for the first time.
    /// </summary>
    public async Task<ProjectSession> GetOrLoadProjectAsync(string projectPath, CancellationToken ct = default)
    {
        var normalizedPath = ProjectScope.Normalize(projectPath);

        if (!_sessions.TryGetValue(normalizedPath, out var existing))
        {
            await _loadGate.WaitAsync(ct);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (!_sessions.TryGetValue(normalizedPath, out existing))
                {
                    var session = await _loader.LoadProjectAsync(_workspace, normalizedPath, ct);
                    _sessions[normalizedPath] = session;
                    return session;
                }
            }
            finally
            {
                _loadGate.Release();
            }
        }

        await existing.RefreshFromDiskAsync(ct);
        return existing;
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
