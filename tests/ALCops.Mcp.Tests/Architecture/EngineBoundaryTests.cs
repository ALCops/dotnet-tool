using ALCops.Mcp.Services;
using Xunit;

namespace ALCops.Mcp.Tests.Architecture;

/// <summary>
/// The engine-to-be (<c>ALCops.Mcp.Services</c> and <c>ALCops.Mcp.Models</c>) references neither the MCP SDK nor
/// System.CommandLine; only the hosts (<c>ALCops.Mcp.Tools</c>, <see cref="McpHost"/> and <c>Program</c>) may (D2).
/// WP05 empties <see cref="KnownViolations"/> when it moves the code. Once the engine is a project of its own, this
/// test tightens to that project's references: the MCP SDK and System.CommandLine are not among them at all.
/// </summary>
public sealed class EngineBoundaryTests
{
    private static readonly string[] EngineNamespaces = ["ALCops.Mcp.Services", "ALCops.Mcp.Models"];

    /// <summary>The MCP SDK's assemblies start with the first name. Nothing uses System.CommandLine until WP10.</summary>
    private static readonly string[] HostOnlyAssemblies = ["ModelContextProtocol", "System.CommandLine"];

    /// <summary>The violations that existed when this test was added, with the reason for each. Never add one.</summary>
    private static readonly Dictionary<string, string> KnownViolations = new()
    {
        ["ALCops.Mcp.Services.McpHost"] =
            "Is a host, only its namespace says Services. WP05 puts it in the host project.",
        ["ALCops.Mcp.Services.AlMcpProxy"] =
            "Is the MCP client of the almcp child process. WP05 leaves it with the host, WP08 removes it.",
        ["ALCops.Mcp.Services.CompileDiagnosticsParser"] =
            "Only Parse(CallToolResult) references the SDK. WP05 moves that overload to the host, WP07 removes the " +
            "almcp parsing, the rest stays in the engine.",
        ["ALCops.Mcp.Services.ToolErrors"] =
            "Builds the CallToolResult of a failed call. WP05 moves it to the host, where it translates engine errors.",
        ["ALCops.Mcp.Services.ToolResults"] =
            "Builds the CallToolResult of a successful call. WP05 moves it to the host.",
    };

    [Fact]
    public void EngineTypes_DoNotReferenceTheMcpSdkOrSystemCommandLine()
    {
        var violations = Scan(typeof(McpHost).Assembly.Location, EngineNamespaces);

        var added = violations.Where(v => !KnownViolations.ContainsKey(v.Key)).ToList();
        Assert.True(added.Count == 0,
            "Services and Models are the engine: only a host (Tools, McpHost, Program) may use these types." + Describe(added));

        var solved = KnownViolations.Keys.Where(name => !violations.ContainsKey(name)).ToList();
        Assert.True(solved.Count == 0,
            $"No longer a violation, remove it from {nameof(KnownViolations)}: {string.Join(", ", solved)}");
    }

    /// <summary>Every type in <see cref="Probes"/> but the clean one references the MCP SDK, each in its own way.</summary>
    [Fact]
    public void Scan_FindsEveryKindOfReference()
    {
        var probes = typeof(Probes.CleanProbe).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(Probes.CleanProbe).Namespace && !type.IsNested)
            .Select(type => type.FullName!)
            .Except([typeof(Probes.CleanProbe).FullName!])
            .Order(StringComparer.Ordinal);

        var violations = Scan(typeof(Probes.CleanProbe).Assembly.Location, [typeof(Probes.CleanProbe).Namespace!]);

        Assert.Equal(probes, violations.Keys);
    }

    [Theory]
    [InlineData("ModelContextProtocol", true)]
    [InlineData("ModelContextProtocol.Core", true)]
    [InlineData("System.CommandLine", true)]
    [InlineData("System.CommandLine.Hosting", true)]
    [InlineData("System.Collections", false)]
    [InlineData("Microsoft.Extensions.Hosting", false)]
    public void IsHostOnly_MatchesTheAssemblyAndItsCompanions(string assemblyName, bool expected) =>
        Assert.Equal(expected, IsHostOnly(assemblyName));

    private static SortedDictionary<string, SortedSet<string>> Scan(string assemblyPath, string[] namespaces) =>
        TypeReferenceScanner.Scan(assemblyPath, name => IsSameOrBelow(name, namespaces), IsHostOnly);

    private static bool IsHostOnly(string assemblyName) => IsSameOrBelow(assemblyName, HostOnlyAssemblies);

    private static bool IsSameOrBelow(string name, string[] roots) =>
        roots.Any(root => name == root || name.StartsWith(root + ".", StringComparison.Ordinal));

    private static string Describe(IEnumerable<KeyValuePair<string, SortedSet<string>>> violations) =>
        string.Concat(violations.Select(v => $"{Environment.NewLine}  {v.Key} -> {string.Join(", ", v.Value)}"));
}
