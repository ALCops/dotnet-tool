using Xunit;

namespace ALCops.Mcp.Tests.Architecture;

/// <summary>
/// The engine-to-be (<c>ALCops.Mcp.Services</c> and <c>ALCops.Mcp.Models</c>) references neither the MCP SDK nor
/// System.CommandLine; only the host (<c>ALCops.Mcp</c> itself, with <see cref="McpHost"/> and <c>Program</c>,
/// <c>ALCops.Mcp.Tools</c> and <c>ALCops.Mcp.Proxy</c>) may (D2). Once the engine is a project of its own, this test
/// tightens to that project's references: the MCP SDK and System.CommandLine are not among them at all.
/// </summary>
public sealed class EngineBoundaryTests
{
    private static readonly string[] EngineNamespaces = ["ALCops.Mcp.Services", "ALCops.Mcp.Models"];

    /// <summary>The MCP SDK's assemblies start with the first name. Nothing uses System.CommandLine until WP10.</summary>
    private static readonly string[] HostOnlyAssemblies = ["ModelContextProtocol", "System.CommandLine"];

    /// <summary>Violations by type name, with the reason for each. WP05 emptied it. Never add one.</summary>
    private static readonly Dictionary<string, string> KnownViolations = new();

    [Fact]
    public void EngineTypes_DoNotReferenceTheMcpSdkOrSystemCommandLine()
    {
        var violations = Scan(typeof(McpHost).Assembly.Location, EngineNamespaces);

        var added = violations.Where(v => !KnownViolations.ContainsKey(v.Key)).ToList();
        Assert.True(added.Count == 0,
            "Services and Models are the engine: only the host (Tools, Proxy, McpHost, Program) may use these types." + Describe(added));

        var solved = KnownViolations.Keys.Where(name => !violations.ContainsKey(name)).ToList();
        Assert.True(solved.Count == 0,
            $"No longer a violation, remove it from {nameof(KnownViolations)}: {string.Join(", ", solved)}");
    }

    /// <summary>Without violations, a scan that looks in the wrong place passes too. This fails for it.</summary>
    [Fact]
    public void Scan_ReadsTheServerAssemblyAndTheEngineNamespacesExist()
    {
        var assembly = typeof(McpHost).Assembly;

        Assert.All(EngineNamespaces, engine => Assert.Contains(assembly.GetTypes(), type => type.Namespace == engine));

        Assert.Contains(typeof(McpHost).FullName, Scan(assembly.Location, ["ALCops.Mcp"]).Keys);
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
