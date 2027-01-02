using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace ALCops.Engine.Services;

/// <summary>
/// Owns the one <see cref="AlProjectWorkspace"/> and hands out a <see cref="ProjectSession"/> per project in it.
/// </summary>
internal sealed class ProjectSessionManager : IDisposable
{
    private readonly ProjectLoader _loader;
    private readonly AlProjectWorkspace _workspace = new();
    private readonly ConcurrentDictionary<string, ProjectSession> _sessions = new(ProjectScope.PathComparer);

    /// <summary>
    /// One first load or reload at a time, up to and including the synchronization of the project references. In a
    /// shared workspace, two first calls for the same project would leave it in there twice. Never
    /// disposed: it holds no wait handle, and a load may still be in it.
    /// </summary>
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    /// <summary>Why the last reload of a project failed, as it was logged. Read and written inside the load gate.</summary>
    private Dictionary<ProjectSession, string> _reloadFailures = [];

    private volatile bool _disposed;

    /// <summary>How long <see cref="Dispose"/> waits for the loads and refreshes that are still running, together.</summary>
    internal TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public ProjectSessionManager(ProjectLoader loader)
    {
        _loader = loader;
    }

    /// <summary>
    /// Gets an existing session (refreshing it from disk) or loads the project for the first time. After a
    /// load, every loaded project references the loaded projects it depends on. Those are refreshed as
    /// well, because the project compiles against their source. First, every loaded project of which the app.json, the
    /// package cache or the config changed is reloaded: that can change what the asked project depends on, and
    /// whether it can be loaded next to the others.
    /// </summary>
    /// <exception cref="ProjectConflictException">
    /// The project cannot be loaded, or reloaded, next to the loaded ones.
    /// </exception>
    public async Task<ProjectSession> GetOrLoadProjectAsync(string projectPath, CancellationToken ct = default)
    {
        var normalizedPath = ProjectScope.Normalize(projectPath);
        var justLoaded = false;

        await ReloadChangedProjectsAsync(normalizedPath, ct);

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

    /// <summary>
    /// Reloads what has to be. Only a failure for <paramref name="askedPath"/> is the caller's; another project stays
    /// as it was loaded until its files are right. A failure is logged when it is new: a folder that was moved away fails
    /// in every call.
    /// </summary>
    private async Task ReloadChangedProjectsAsync(string askedPath, CancellationToken ct)
    {
        if (!await AnyInputsDifferAsync(ct))
            return;

        var failures = new List<(ProjectSession Session, Exception Error)>();
        await _loadGate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // Again as long as that helps: a project can be in the way of another one until it is reloaded itself, for
            // example when a dependency between the two has turned around.
            var pending = _sessions.Values.ToList();
            bool reloaded;
            do
            {
                reloaded = false;
                failures.Clear();
                foreach (var session in pending)
                {
                    try
                    {
                        reloaded |= await _loader.ReloadIfChangedAsync(session, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        failures.Add((session, ex));
                    }
                }

                pending = [.. failures.Select(failure => failure.Session)];
            }
            while (reloaded && pending.Count > 0);

            var logged = _reloadFailures;
            _reloadFailures = failures.ToDictionary(
                failure => failure.Session, failure => $"{failure.Error.GetType().Name}: {failure.Error.Message}");
            foreach (var (session, reason) in _reloadFailures.Except(logged))
                Console.Error.WriteLine($"Warning: could not reload {session.ProjectPath}, which stays as it was loaded ({reason}).");
        }
        finally
        {
            _loadGate.Release();
        }

        if (failures.FirstOrDefault(failure => ProjectScope.PathComparer.Equals(failure.Session.ProjectPath, askedPath)).Error is { } error)
            ExceptionDispatchInfo.Throw(error);
    }

    private async Task<bool> AnyInputsDifferAsync(CancellationToken ct)
    {
        foreach (var session in _sessions.Values)
        {
            var inputs = session.Inputs;
            if (await ProjectInputs.ReadAsync(session.ProjectPath, inputs, ct) != inputs)
                return true;
        }

        return false;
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

    /// <summary>
    /// Refuses further loads and refreshes, waits for the running ones, and disposes the workspace. That empties it, and
    /// a load or refresh that is still running after <see cref="ShutdownTimeout"/> would fail on that. So the
    /// workspace then stays as it is: it holds nothing that outlives the process.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var elapsed = Stopwatch.StartNew();
        var idle = _loadGate.Wait(ShutdownTimeout);
        if (idle)
            _loadGate.Release();

        // Every session, also after a timeout: it has to refuse further refreshes.
        foreach (var session in _sessions.Values)
            idle &= session.Stop(Remaining());
        _sessions.Clear();

        if (idle)
            _workspace.Dispose();

        TimeSpan Remaining() => elapsed.Elapsed < ShutdownTimeout ? ShutdownTimeout - elapsed.Elapsed : TimeSpan.Zero;
    }
}
