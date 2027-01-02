using ALCops.Engine.Services;
using Microsoft.Extensions.Logging;

namespace ALCops.Engine.Config;

/// <summary>
/// An analyzer spec as written, for example <c>${CodeCop}</c>, and the absolute path of the DLL that it stands for. The
/// path is null when a variable leads to no DLL. A path that was written out is not checked: the file need not exist.
/// </summary>
internal sealed record ConfiguredAnalyzer(string Spec, string? DllPath);

/// <summary>
/// The effective configuration of one project, every value with where it comes from (D9). Paths are absolute; the ruleset
/// can be a URL, and is null when there is none. The package cache is <c>.alpackages</c> in the project folder when nothing
/// sets it, as for the AL hosts.
/// </summary>
internal sealed record ProjectConfig(
    string ProjectPath,
    ConfigValue<IReadOnlyList<ConfiguredAnalyzer>> Analyzers,
    ConfigValue<string?> RulesetPath,
    ConfigValue<bool> EnableExternalRulesets,
    ConfigValue<IReadOnlyList<string>> PackageCachePaths,
    ConfigValue<IReadOnlyList<string>> AssemblyProbingPaths)
{
    /// <summary>
    /// Logs the configuration in one line, every value with its source. An analyzer or a ruleset that is not there is marked.
    /// </summary>
    public void LogTo(ILogger logger) => logger.LogInformation(
        "Configuration of {Project}: analyzers {Analyzers}; ruleset {Ruleset}; external rulesets {ExternalRulesets}; "
        + "package cache paths {PackageCachePaths}; assembly probing paths {AssemblyProbingPaths}",
        ProjectPath,
        Describe(Analyzers, analyzers => List(analyzers.Select(Describe))),
        Describe(RulesetPath, path => path is null ? "none" : RulesetLoader.IsUrl(path) ? path : MarkMissing(path)),
        Describe(EnableExternalRulesets, enabled => enabled ? "on" : "off"),
        Describe(PackageCachePaths, List),
        Describe(AssemblyProbingPaths, List));

    private static string Describe<T>(ConfigValue<T> value, Func<T, string> describe) =>
        $"{describe(value.Value)} [{value.Source}]";

    private static string Describe(ConfiguredAnalyzer analyzer) =>
        analyzer.DllPath is { } path ? $"{analyzer.Spec} -> {MarkMissing(path)}" : $"{analyzer.Spec} (not found)";

    private static string List(IEnumerable<string> values) => string.Join(", ", values) is { Length: > 0 } list ? list : "none";

    private static string MarkMissing(string path) => File.Exists(path) ? path : $"{path} (not found)";
}
