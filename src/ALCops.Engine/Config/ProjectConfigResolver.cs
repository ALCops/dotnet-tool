using ALCops.Engine.Services;

namespace ALCops.Engine.Config;

/// <summary>
/// Resolves the effective configuration of a project (D9): every value from the first source that sets it, relative paths
/// against the project folder, and analyzer specs through <see cref="ExternalAnalyzerLoader"/>.
/// </summary>
internal sealed class ProjectConfigResolver(ConfigSources sources, ExternalAnalyzerLoader analyzerLoader)
{
    /// <summary>
    /// Call it when the ALCops analyzers are provisioned (<see cref="AlcopsAnalyzerProvisioner.Ready"/>): before that,
    /// <c>${analyzerFolder}</c> does not lead to them. Any folder will do; that it is a project is for the caller to check.
    /// </summary>
    public ProjectConfig Resolve(string projectPath)
    {
        var project = ProjectScope.Normalize(projectPath);
        var settings = sources.For(project).ToList();

        var ruleset = First(s => s.RulesetPath);
        return new ProjectConfig(
            project,
            First(s => s.CodeAnalyzers) is { } analyzers
                ? new([.. analyzers.Value.Select(ResolveAnalyzer)], analyzers.Source)
                : new([], ConfigSource.Default),
            new(ruleset is null ? null : ResolveRuleset(ruleset.Value), ruleset?.Source ?? ConfigSource.Default),
            First(s => s.EnableExternalRulesets) ?? new(true, ConfigSource.Default),
            ResolvePaths(First(s => s.PackageCachePaths) ?? new([".alpackages"], ConfigSource.Default)),
            ResolvePaths(First(s => s.AssemblyProbingPaths) ?? new([], ConfigSource.Default)));

        ConfigValue<T>? First<T>(Func<ConfigSettings, ConfigValue<T>?> setting) =>
            settings.Select(setting).FirstOrDefault(value => value is not null);

        ConfiguredAnalyzer ResolveAnalyzer(string text)
        {
            var spec = AnalyzerSpec.Parse(text);
            var path = analyzerLoader.ResolveDllPath(spec, project);

            // Not the project for a variable: ALCOPS_ANALYZERS_CACHE can be relative to the working directory.
            return new(text, path is null ? null
                : spec.Kind == AnalyzerSpecKind.DllPath ? Path.GetFullPath(path, project)
                : Path.GetFullPath(path));
        }

        string ResolveRuleset(string path) => RulesetLoader.IsUrl(path) ? path : Path.GetFullPath(path, project);

        ConfigValue<IReadOnlyList<string>> ResolvePaths(ConfigValue<IReadOnlyList<string>> paths) => new(
            [
                .. paths.Value
                    .Select(path => ProjectScope.Normalize(Path.GetFullPath(path, project)))
                    .Distinct(ProjectScope.PathComparer),
            ],
            paths.Source);
    }
}
