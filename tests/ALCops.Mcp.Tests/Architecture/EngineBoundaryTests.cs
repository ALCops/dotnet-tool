using System.Reflection;
using ALCops.Engine;
using Xunit;

namespace ALCops.Mcp.Tests.Architecture;

/// <summary>
/// <c>ALCops.Engine</c> has no MCP and no command-line dependency (D2), and its C# API is not a contract (D23). Only
/// the executable, <c>ALCops</c>, knows the protocol.
/// </summary>
public sealed class EngineBoundaryTests
{
    private static readonly Assembly Engine = typeof(JsonDefaults).Assembly;

    private static readonly Assembly Host = typeof(McpHost).Assembly;

    /// <summary>The MCP SDK's assemblies start with the first name. Nothing uses System.CommandLine until WP10.</summary>
    private static readonly string[] HostOnlyAssemblies = ["ModelContextProtocol", "System.CommandLine"];

    [Fact]
    public void Engine_ReferencesNeitherTheMcpSdkNorSystemCommandLine()
    {
        Assert.Equal("ALCops.Engine", Engine.GetName().Name);
        Assert.DoesNotContain(ReferencesOf(Engine), IsHostOnly);
    }

    /// <summary>The control: the same check finds the MCP SDK where it is used.</summary>
    [Fact]
    public void Host_ReferencesTheEngineAndTheMcpSdk()
    {
        Assert.Contains("ALCops.Engine", ReferencesOf(Host));
        Assert.Contains(ReferencesOf(Host), IsHostOnly);
    }

    [Fact]
    public void Engine_HasNoPublicTypes() => Assert.Empty(Engine.GetExportedTypes());

    [Theory]
    [InlineData("ModelContextProtocol", true)]
    [InlineData("ModelContextProtocol.Core", true)]
    [InlineData("System.CommandLine", true)]
    [InlineData("System.CommandLine.Hosting", true)]
    [InlineData("System.Collections", false)]
    [InlineData("Microsoft.Extensions.Hosting", false)]
    public void IsHostOnly_MatchesTheAssemblyAndItsCompanions(string assemblyName, bool expected) =>
        Assert.Equal(expected, IsHostOnly(assemblyName));

    private static IEnumerable<string> ReferencesOf(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(reference => reference.Name!);

    private static bool IsHostOnly(string assemblyName) => HostOnlyAssemblies.Any(
        name => assemblyName == name || assemblyName.StartsWith(name + ".", StringComparison.Ordinal));
}
