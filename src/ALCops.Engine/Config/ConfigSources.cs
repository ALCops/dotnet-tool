using ALCops.Engine.Services;

namespace ALCops.Engine.Config;

/// <summary>
/// The configuration sources after reading the files that the options name (D9). Nothing else is read from disk: not the
/// <c>.vscode/settings.json</c> of a project either.
/// </summary>
internal sealed class ConfigSources
{
    private readonly ConfigSettings _flags;
    private readonly ConfigSettings? _settingsFile;
    private readonly ConfigSettings? _workspaceFile;
    private readonly IReadOnlyDictionary<string, ConfigSettings>? _projects;

    private ConfigSources(ConfigOptions options)
    {
        _flags = ConfigSettings.FromFlags(options);
        if (options.SettingsPath is { } settingsPath)
            _settingsFile = ConfigFileReader.ReadSettings(settingsPath);
        if (options.WorkspaceFile is { } workspaceFile)
            (WorkspaceFolders, _workspaceFile) = ConfigFileReader.ReadWorkspace(workspaceFile);
        if (options.ConfigFile is { } configFile)
            _projects = ConfigFileReader.ReadConfig(configFile);
    }

    /// <summary>
    /// The folders of the workspace file, absolute and each once, in its order. Empty without one. They need not exist or
    /// hold an app.json.
    /// </summary>
    public IReadOnlyList<string> WorkspaceFolders { get; } = [];

    /// <summary>Reads the files that the options name.</summary>
    /// <exception cref="ConfigException">A file or the combination of options cannot be used.</exception>
    public static ConfigSources Read(ConfigOptions options)
    {
        string[] pointers =
        [
            .. new[]
            {
                options.SettingsPath is null ? null : ConfigOptions.SettingsPathOption,
                options.WorkspaceFile is null ? null : ConfigOptions.WorkspaceFileOption,
            }.OfType<string>(),
        ];
        if (options.ConfigFile is not null && pointers.Length > 0)
        {
            throw new ConfigException(new ConfigError(
                ConfigOptions.ConfigFileOption,
                File: null,
                $"{ConfigOptions.ConfigFileOption} cannot be combined with {string.Join(" and ", pointers)}.",
                $"Pass {ConfigOptions.ConfigFileOption}, or the other file options, but not both."));
        }

        return new ConfigSources(options);
    }

    /// <summary>What applies to a project, the source that wins first.</summary>
    public IEnumerable<ConfigSettings> For(string projectPath) =>
        new[] { _flags, _projects?.GetValueOrDefault(ProjectScope.Normalize(projectPath)), _settingsFile, _workspaceFile }
            .OfType<ConfigSettings>();
}
