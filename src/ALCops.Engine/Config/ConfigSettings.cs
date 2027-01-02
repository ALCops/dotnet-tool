namespace ALCops.Engine.Config;

/// <summary>
/// The five settings of D9 as one source wrote them, paths and analyzer specs included. Null is a setting that the source
/// does not set, and so is an empty list or a blank string, as for Microsoft's agentic language server.
/// </summary>
internal sealed record ConfigSettings
{
    public ConfigValue<IReadOnlyList<string>>? CodeAnalyzers { get; init; }

    public ConfigValue<string>? RulesetPath { get; init; }

    public ConfigValue<bool>? EnableExternalRulesets { get; init; }

    public ConfigValue<IReadOnlyList<string>>? PackageCachePaths { get; init; }

    public ConfigValue<IReadOnlyList<string>>? AssemblyProbingPaths { get; init; }

    public static ConfigSettings FromFlags(ConfigOptions options) => new()
    {
        CodeAnalyzers = List(options.CodeAnalyzers, new(ConfigOptions.CodeAnalyzersOption)),
        RulesetPath = Text(options.Ruleset, new(ConfigOptions.RulesetOption)),
        PackageCachePaths = List(options.PackageCachePath, new(ConfigOptions.PackageCachePathOption)),
        AssemblyProbingPaths = List(options.AssemblyProbingPaths, new(ConfigOptions.AssemblyProbingPathsOption)),
    };

    public static ConfigValue<IReadOnlyList<string>>? List(IEnumerable<string>? values, ConfigSource source)
    {
        string[] set = [.. (values ?? []).Where(value => !string.IsNullOrWhiteSpace(value))];
        return set.Length == 0 ? null : new(set, source);
    }

    public static ConfigValue<string>? Text(string? value, ConfigSource source) =>
        string.IsNullOrWhiteSpace(value) ? null : new(value, source);
}
