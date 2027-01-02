namespace ALCops.Engine.Services;

/// <summary>Why a project cannot be loaded next to the projects that are loaded already.</summary>
internal enum ProjectConflictKind
{
    /// <summary>A loaded project in another folder has the same app ID.</summary>
    DuplicateAppId,

    /// <summary>The project depends on a loaded project that depends on it.</summary>
    DependencyCycle,
}

/// <summary>
/// A project is refused because of the loaded projects. It is thrown before the project enters the
/// workspace, so the loaded projects are as they were. An exception, because every other reason why a load
/// fails is one too; the type and <see cref="Kind"/> let an operation answer it in its own way.
/// </summary>
internal sealed class ProjectConflictException(
    ProjectConflictKind kind, string projectPath, IReadOnlyList<string> loadedProjectPaths, string message)
    : InvalidOperationException(message)
{
    public ProjectConflictKind Kind { get; } = kind;

    /// <summary>The folder of the refused project.</summary>
    public string ProjectPath { get; } = projectPath;

    /// <summary>
    /// The folders of the loaded projects it conflicts with: the one with the same app ID, or those on the
    /// cycle in the order of the dependencies, starting with the one the refused project depends on.
    /// </summary>
    public IReadOnlyList<string> LoadedProjectPaths { get; } = loadedProjectPaths;
}
