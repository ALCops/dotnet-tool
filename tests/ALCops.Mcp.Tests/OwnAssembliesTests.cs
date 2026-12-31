using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ALCops.Mcp.Services;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests;

/// <summary>
/// The DevTools folder ships older copies of the MCP SDK next to the Nav DLLs, and the tool's own copies must
/// win (D19). They do because <see cref="BcToolsLocator.ResolveAndRegister"/> adds the DevTools folder as a
/// fallback only.
///
/// <para>This runs the built tool as a process, because the output folder of the tests holds the Nav DLLs itself
/// and is not what a user installs. The test project copies the tool's output, which the package is made from, to
/// <c>built-tool</c>, so the CI version matrix has it as well. A startup hook, the project
/// <c>ALCops.Mcp.LoadProbe</c>, reports every assembly the process loads and from where.</para>
/// </summary>
public sealed class OwnAssembliesTests(ITestOutputHelper output)
{
    private const string LoadPrefix = "ALCOPS-LOADPROBE\t";

    // WP10 adds System.CommandLine, which the DevTools folder ships as well.
    private static readonly string[] OwnAssemblies =
        ["ModelContextProtocol.Core", "ModelContextProtocol", "Microsoft.Extensions.AI.Abstractions"];

    // A ceiling for a hung process, not an expectation.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    private static readonly string ToolFolder = Path.Combine(AppContext.BaseDirectory, "built-tool");
    private static readonly string LoadProbe = Path.Combine(AppContext.BaseDirectory, "load-probe", "ALCops.Mcp.LoadProbe.dll");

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
        Assert.True(File.Exists(Path.Combine(ToolFolder, "ALCops.Mcp.dll")), $"The build did not copy the tool to {ToolFolder}.");
        Assert.Empty(Directory.GetFiles(ToolFolder, "Microsoft.Dynamics.Nav.*.dll", SearchOption.AllDirectories));

        var loaded = await RunToolAsync(devToolsFolder);

        // The control: the fallback was active, so the DevTools copies were within reach.
        AssertLoadedFrom(devToolsFolder, "Microsoft.Dynamics.Nav.CodeAnalysis", loaded);

        foreach (var name in OwnAssemblies)
        {
            var assembly = AssertLoadedFrom(ToolFolder, name, loaded);
            Assert.Equal(AssemblyName.GetAssemblyName(Path.Combine(ToolFolder, name + ".dll")).Version, assembly.Version);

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

    /// <summary>
    /// Starts the tool, asks it for its tools, ends its input, which is how a stdio client stops it, and returns
    /// what it loaded.
    /// </summary>
    private static async Task<IReadOnlyList<LoadedAssembly>> RunToolAsync(string devToolsFolder)
    {
        var startInfo = new ProcessStartInfo(DotnetHost.Resolve())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = ToolFolder,
        };
        string[] arguments =
        [
            Path.Combine(ToolFolder, "ALCops.Mcp.dll"),
            "--no-proxy", "--alcops-analyzers", "off", "--devtools-path", devToolsFolder,
        ];
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        startInfo.Environment["DOTNET_STARTUP_HOOKS"] = LoadProbe;

        using var cancellation = new CancellationTokenSource(Timeout);
        using var process = Process.Start(startInfo)!;
        var standardError = process.StandardError.ReadToEndAsync(CancellationToken.None);
        string? toolsAnswer = null;
        try
        {
            await ExchangeAsync();
            await process.WaitForExitAsync(cancellation.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException)
        {
            // The tool is gone, hangs, or wrote something other than JSON to stdout. The assertions below fail
            // then, with what it wrote to stderr.
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        await process.WaitForExitAsync(CancellationToken.None);
        var log = await standardError;
        Assert.True(toolsAnswer is not null && process.ExitCode == 0,
            $"The tool did not answer tools/list and stop by itself (exit code {process.ExitCode}). Its stderr:\n{log}");
        Assert.Contains("\"list_rules\"", toolsAnswer);

        return [.. log.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(LoadPrefix, StringComparison.Ordinal))
            .Select(line => line.Split('\t'))
            .Select(fields => new LoadedAssembly(fields[1], Version.Parse(fields[2]), Uri.UnescapeDataString(fields[3])))];

        async Task ExchangeAsync()
        {
            await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"own-assemblies","version":"1.0"}}}""");
            await ReadAnswerAsync(1);
            await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            toolsAnswer = await ReadAnswerAsync(2);
            process.StandardInput.Close();
        }

        async Task SendAsync(string message)
        {
            await process.StandardInput.WriteAsync((message + "\n").AsMemory(), cancellation.Token);
            await process.StandardInput.FlushAsync(cancellation.Token);
        }

        async Task<string> ReadAnswerAsync(int id)
        {
            while (await process.StandardOutput.ReadLineAsync(cancellation.Token) is { } line)
            {
                var message = JsonSerializer.Deserialize<JsonElement>(line);
                if (message.TryGetProperty("id", out var messageId) && messageId.GetInt32() == id)
                    return line; // anything else is a notification
            }

            throw new EndOfStreamException($"The tool closed its output before it answered request {id}.");
        }
    }
}
