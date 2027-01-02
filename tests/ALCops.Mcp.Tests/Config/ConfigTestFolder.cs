using System.Text.Json;
using ALCops.Engine.Config;
using ALCops.Engine.Services;

namespace ALCops.Mcp.Tests.Config;

/// <summary>
/// A temp folder with the AL project <c>repo/App</c>, a DevTools folder with the four Microsoft cops and a folder with
/// provisioned ALCops analyzers. The DLLs are empty: nothing loads them.
/// </summary>
internal sealed class ConfigTestFolder : IDisposable
{
    public static readonly string[] MicrosoftCops = ["CodeCop", "UICop", "PerTenantExtensionCop", "AppSourceCop"];

    public ConfigTestFolder()
    {
        Project = AddProject("App");
        foreach (var cop in MicrosoftCops)
            Write(MicrosoftCop(cop), "");
        Write(ProvisionedCop, "");
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("alcops-config-").FullName;

    public string Repo => Path.Combine(Root, "repo");

    public string Project { get; }

    public string ProvisionedCop => Path.Combine(Root, "provisioned", "ALCops.LinterCop.dll");

    public string MicrosoftCop(string name) => Path.Combine(Root, "devtools", $"Microsoft.Dynamics.Nav.{name}.dll");

    public string AddProject(string name)
    {
        Write(Path.Combine(Repo, name, "app.json"), "{}");
        return Path.Combine(Repo, name);
    }

    /// <summary>Writes a file, by default in <c>repo</c>, and returns its absolute path.</summary>
    public string Write(string path, string text)
    {
        var fullPath = Path.GetFullPath(path, Repo);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, text);
        return fullPath;
    }

    public string WriteSettings(string json) => Write("user/settings.json", json);

    public string WriteWorkspace(string json) => Write("repo.code-workspace", json);

    /// <summary>A <c>--config</c> file, in <c>repo</c>, with one entry for <c>App</c>.</summary>
    public string WriteConfig(string settings) =>
        Write("alcops.json", $$"""{ "version": 1, "projects": { "App": {{settings}} } }""");

    public ProjectConfig Resolve(ConfigOptions options, string? project = null, string? provisionedFolder = null) =>
        new ProjectConfigResolver(
            ConfigSources.Read(options),
            new ExternalAnalyzerLoader(
                new BcToolsLocator(Path.Combine(Root, "devtools")), () => provisionedFolder ?? Path.GetDirectoryName(ProvisionedCop)))
        .Resolve(project ?? Project);

    public void Dispose() => Directory.Delete(Root, recursive: true);

    public static string Json(string value) => JsonSerializer.Serialize(value);
}
