namespace ALCops.Engine.Config;

/// <summary>
/// What the host was told about the configuration, as written: nothing is read, split or resolved yet. Null is an option
/// that was not given. The option names are those of Microsoft's <c>al</c> (D27). <c>al</c> has no option for external
/// rulesets, so there is none here either.
/// </summary>
internal sealed record ConfigOptions
{
    public const string CodeAnalyzersOption = "--codeanalyzers";
    public const string RulesetOption = "--ruleset";
    public const string PackageCachePathOption = "--packagecachepath";
    public const string AssemblyProbingPathsOption = "--assemblyprobingpaths";
    public const string SettingsPathOption = "--settingspath";
    public const string WorkspaceFileOption = "--workspacefile";
    public const string ConfigFileOption = "--config";

    public IReadOnlyList<string>? CodeAnalyzers { get; init; }

    public string? Ruleset { get; init; }

    public IReadOnlyList<string>? PackageCachePath { get; init; }

    public IReadOnlyList<string>? AssemblyProbingPaths { get; init; }

    /// <summary>Any VS Code settings file. A relative path is relative to the working directory, as for the two below.</summary>
    public string? SettingsPath { get; init; }

    /// <summary>A <c>.code-workspace</c> file.</summary>
    public string? WorkspaceFile { get; init; }

    /// <summary>A file in the format of D31.</summary>
    public string? ConfigFile { get; init; }
}
