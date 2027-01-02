using System.Reflection;
using ALCops.Engine.Services;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests;

/// <summary>
/// The DevTools folder ships older copies of the MCP SDK next to the Nav DLLs, and the tool's own copies must
/// win (D19). They do because <see cref="BcToolsLocator.ResolveAndRegister"/> adds the DevTools folder as a
/// fallback only.
///
/// <para>This runs the built tool as a process, because the output folder of the tests holds the Nav DLLs itself
/// and is not what a user installs (see <see cref="BuiltTool"/>). A startup hook, the project
/// <c>ALCops.Mcp.LoadProbe</c>, reports every assembly the process loads and from where.</para>
/// </summary>
public sealed class OwnAssembliesTests(ITestOutputHelper output)
{
    private const string LoadPrefix = "ALCOPS-LOADPROBE\t";

    // WP10 adds System.CommandLine, which the DevTools folder ships as well.
    private static readonly string[] OwnAssemblies =
        ["ModelContextProtocol.Core", "ModelContextProtocol", "Microsoft.Extensions.AI.Abstractions"];

    private sealed record LoadedAssembly(string Name, Version Version, string Path)
    {
        public string Folder => System.IO.Path.GetDirectoryName(Path)!;

        public override string ToString() => $"{Name} {Version} from {Path}";
    }

    // AlMcpFact: skipped without a real DevTools folder, which is also where almcp is.
    [AlMcpFact]
    public async Task BuiltTool_LoadsItsOwnSdkCopies_NotTheDevToolsCopies()
    {
        var devToolsFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AlMcpFixture.BcToolsPath!));

        // First, because it says so when the build did not copy the tool.
        var loaded = await RunToolAsync(devToolsFolder);
        Assert.Empty(Directory.GetFiles(BuiltTool.Folder, "Microsoft.Dynamics.Nav.*.dll", SearchOption.AllDirectories));

        // The control: the fallback was active, so the DevTools copies were within reach.
        AssertLoadedFrom(devToolsFolder, "Microsoft.Dynamics.Nav.CodeAnalysis", loaded);

        foreach (var name in OwnAssemblies)
        {
            var assembly = AssertLoadedFrom(BuiltTool.Folder, name, loaded);
            Assert.Equal(AssemblyName.GetAssemblyName(Path.Combine(BuiltTool.Folder, name + ".dll")).Version, assembly.Version);

            var devToolsCopy = Path.Combine(devToolsFolder, name + ".dll");
            output.WriteLine($"{assembly}; DevTools copy: " +
                (File.Exists(devToolsCopy) ? AssemblyName.GetAssemblyName(devToolsCopy).Version : "none"));
        }

        // Not one of the tool's own: the runtime's copy, which the BC compiler was built against.
        var runtimeFolder = Assert.Single(loaded, a => a.Name == "System.Private.CoreLib").Folder;
        var json = AssertLoadedFrom(runtimeFolder, "System.Text.Json", loaded,
            "The tool and the BC compiler in its process ran on the runtime's System.Text.Json when this test was " +
            "written. If the package ships its own copy now, that is the decision of issue #107: change it there first.");
        output.WriteLine(json.ToString());
    }

    private static LoadedAssembly AssertLoadedFrom(
        string folder, string name, IReadOnlyList<LoadedAssembly> loaded, string? explanation = null)
    {
        var matches = loaded.Where(a => a.Name == name).ToList();
        Assert.True(matches.Count > 0, $"The tool did not load {name}.");
        Assert.True(
            matches.TrueForAll(a => string.Equals(a.Folder, folder, StringComparison.OrdinalIgnoreCase)),
            $"Expected {name} from {folder}, but the tool loaded {string.Join(" and ", matches)}. {explanation}");
        return matches[0];
    }

    /// <summary>Asks the tool for its tools and returns what it loaded.</summary>
    private static async Task<IReadOnlyList<LoadedAssembly>> RunToolAsync(string devToolsFolder)
    {
        var run = await BuiltTool.RunAsync(devToolsFolder, [("tools/list", new { })],
            new Dictionary<string, string> { ["DOTNET_STARTUP_HOOKS"] = BuiltTool.LoadProbe });
        BuiltTool.AssertOnlyProtocolOnStdout(run);
        Assert.Contains("\"list_rules\"", Assert.Single(run.Answers).GetRawText());

        return [.. run.StandardError.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(LoadPrefix, StringComparison.Ordinal))
            .Select(line => line.Split('\t'))
            .Select(fields => new LoadedAssembly(fields[1], Version.Parse(fields[2]), Uri.UnescapeDataString(fields[3])))];
    }
}
