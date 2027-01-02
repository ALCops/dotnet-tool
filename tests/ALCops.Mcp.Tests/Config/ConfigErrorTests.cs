using ALCops.Engine.Config;
using Xunit;
using static ALCops.Mcp.Tests.Config.ConfigTestFolder;

namespace ALCops.Mcp.Tests.Config;

/// <summary>Configuration that cannot be used is an error that names the option or the file, and the fix (D9).</summary>
public sealed class ConfigErrorTests : IDisposable
{
    private readonly ConfigTestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static ConfigError ErrorOf(ConfigOptions options)
    {
        var exception = Assert.Throws<ConfigException>(() => ConfigSources.Read(options));
        Assert.Equal($"{exception.Error.Message} {exception.Error.Fix}", exception.Message);
        return exception.Error;
    }

    /// <summary>The options with one of the three files.</summary>
    private static ConfigOptions With(string option, string file) => option switch
    {
        "--settingspath" => new() { SettingsPath = file },
        "--workspacefile" => new() { WorkspaceFile = file },
        "--config" => new() { ConfigFile = file },
        _ => throw new ArgumentOutOfRangeException(nameof(option)),
    };

    private ConfigError ErrorOfFile(string option, string json)
    {
        var file = _folder.Write("file.json", json);
        var error = ErrorOf(With(option, file));
        Assert.Equal((option, file), (error.Option, error.File));
        Assert.StartsWith($"{option} {file}: ", error.Message);
        return error with { Message = error.Message[$"{option} {file}: ".Length..] };
    }

    // ---- The options ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("s", null, "--config cannot be combined with --settingspath.")]
    [InlineData(null, "w", "--config cannot be combined with --workspacefile.")]
    [InlineData("s", "w", "--config cannot be combined with --settingspath and --workspacefile.")]
    public void ConfigFile_CannotBeCombinedWithThePointers(string? settings, string? workspace, string message)
    {
        var error = ErrorOf(new ConfigOptions { ConfigFile = "c", SettingsPath = settings, WorkspaceFile = workspace });

        Assert.Equal(
            new ConfigError("--config", null, message, "Pass --config, or the other file options, but not both."), error);
    }

    [Theory]
    [InlineData("--settingspath", "a VS Code settings file")]
    [InlineData("--workspacefile", "a .code-workspace file")]
    [InlineData("--config", "an ALCops configuration file")]
    public void AFileThatDoesNotExist_IsNamed(string option, string kind)
    {
        foreach (var file in new[] { Path.Combine(_folder.Root, "no.json"), Path.Combine(_folder.Root, "no", "no.json") })
        {
            Assert.Equal(
                new ConfigError(
                    option, file, $"{option} {file}: the file does not exist.", $"Pass the path of {kind}, or leave {option} out."),
                ErrorOf(With(option, file)));
        }
    }

    [Theory]
    [InlineData("--settingspath")]
    [InlineData("--workspacefile")]
    [InlineData("--config")]
    public void AnOptionWithoutAPath_IsAnError(string option)
    {
        var error = ErrorOf(With(option, " "));

        Assert.Equal((option, null, $"{option} has no value."), (error.Option, error.File, error.Message));
        Assert.StartsWith("Pass the path of a", error.Fix);
    }

    [Theory]
    [InlineData("--settingspath")]
    [InlineData("--workspacefile")]
    [InlineData("--config")]
    public void AFileThatCannotBeRead_IsNamed(string option)
    {
        var error = ErrorOf(With(option, _folder.Repo));

        Assert.Equal((option, _folder.Repo), (error.Option, error.File));
        Assert.StartsWith($"{option} {_folder.Repo}: the file cannot be read: ", error.Message);
        Assert.Equal("Check that it is a file that this user can read.", error.Fix);
    }

    // ---- JSON ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("--settingspath")]
    [InlineData("--workspacefile")]
    [InlineData("--config")]
    public void InvalidJson_IsAnError(string option)
    {
        foreach (var json in new[] { "", "{ \"version\": 1", "{ version: 1 }" })
        {
            var error = ErrorOfFile(option, json);

            Assert.StartsWith("it is not valid JSON: ", error.Message);
            Assert.Equal(
                option == "--config"
                    ? "Correct the JSON, and keep each key once. Comments and trailing commas are allowed."
                    : "Correct the JSON. Comments and trailing commas are allowed.",
                error.Fix);
        }

        Assert.Equal("it is not a JSON object.", ErrorOfFile(option, "[]").Message);
    }

    [Theory]
    [InlineData("""{ "al.codeAnalyzers": "${CodeCop}" }""", "'al.codeAnalyzers'", "an array of strings")]
    [InlineData("""{ "al.codeAnalyzers": [1] }""", "'al.codeAnalyzers'", "an array of strings")]
    [InlineData("""{ "al.ruleSetPath": ["a"] }""", "'al.ruleSetPath'", "a string")]
    [InlineData("""{ "al.enableExternalRulesets": "yes" }""", "'al.enableExternalRulesets'", "true or false")]
    [InlineData("""{ "al.packageCachePath": 1 }""", "'al.packageCachePath'", "a string or an array of strings")]
    [InlineData("""{ "al.assemblyProbingPaths": {} }""", "'al.assemblyProbingPaths'", "a string or an array of strings")]
    public void ASettingOfAnotherType_IsAnError_InBothVsCodeFiles(string settings, string name, string type)
    {
        Assert.Equal($"{name} is not {type}.", ErrorOfFile("--settingspath", settings).Message);

        var error = ErrorOfFile("--workspacefile", $$"""{ "settings": {{settings}} }""");
        Assert.Equal($"{name} in 'settings' is not {type}.", error.Message);
        Assert.Equal($"Make it {type}.", error.Fix);
    }

    [Theory]
    [InlineData("""{ "settings": [] }""", "'settings' is not an object.")]
    [InlineData("""{ "folders": {} }""", "'folders' is not an array.")]
    [InlineData("""{ "folders": ["App"] }""", "an entry of 'folders' is not an object.")]
    [InlineData("""{ "folders": [{ "path": 1 }] }""", "'path' in 'folders' is not a string.")]
    public void AWorkspaceFileOfAnotherShape_IsAnError(string json, string message) =>
        Assert.Equal(message, ErrorOfFile("--workspacefile", json).Message);

    // ---- The --config file ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{ "projects": {} }""", "'version' is missing.")]
    [InlineData("""{ "version": "1", "projects": {} }""", "'version' is \"1\".")]
    [InlineData("""{ "version": null, "projects": {} }""", "'version' is null.")]
    [InlineData("""{ "version": 1.5, "projects": {} }""", "'version' is 1.5.")]
    // A file of a later version can have any key, so the version is what the error is about.
    [InlineData("""{ "defaults": {}, "version": 2 }""", "'version' is 2.")]
    public void AnotherVersion_IsAnError(string json, string message)
    {
        var error = ErrorOfFile("--config", json);

        Assert.Equal(message, error.Message);
        Assert.Equal("Set \"version\": 1, the version that this tool reads, or update the tool.", error.Fix);
    }

    [Fact]
    public void AnUnknownKey_IsAnError_AtBothLevels()
    {
        var top = ErrorOfFile("--config", """{ "version": 1, "projects": {}, "defaults": {} }""");
        Assert.Equal("'defaults' is not a known key.", top.Message);
        Assert.Equal("Remove it, or correct it to one of: $schema, version, projects.", top.Fix);

        var project = ErrorOfFile("--config", """{ "version": 1, "projects": { "App": { "rulesetPath": "a.json" } } }""");
        Assert.Equal("'rulesetPath' in project 'App' is not a known key.", project.Message);
        Assert.Equal(
            "Remove it, or correct it to one of: "
            + "codeAnalyzers, ruleSetPath, enableExternalRulesets, packageCachePaths, assemblyProbingPaths.",
            project.Fix);
    }

    [Theory]
    [InlineData("\"codeAnalyzers\": \"a\"", "'codeAnalyzers' in project 'App' is not an array of strings.")]
    [InlineData("\"codeAnalyzers\": [null]", "'codeAnalyzers' in project 'App' is not an array of strings.")]
    [InlineData("\"ruleSetPath\": null", "'ruleSetPath' in project 'App' is not a string.")]
    [InlineData("\"enableExternalRulesets\": null", "'enableExternalRulesets' in project 'App' is not true or false.")]
    [InlineData("\"packageCachePaths\": \"a\"", "'packageCachePaths' in project 'App' is not an array of strings.")]
    [InlineData("\"assemblyProbingPaths\": \"a\"", "'assemblyProbingPaths' in project 'App' is not an array of strings.")]
    public void AValueThatTheSchemaRefuses_IsAnError(string setting, string message) =>
        Assert.Equal(
            message, ErrorOfFile("--config", $$"""{ "version": 1, "projects": { "App": { {{setting}} } } }""").Message);

    [Theory]
    [InlineData("""{ "version": 1 }""", "'projects' is missing.")]
    [InlineData("""{ "version": 1, "projects": [] }""", "'projects' is not an object.")]
    [InlineData("""{ "version": 1, "projects": { "App": null } }""", "project 'App' is not an object.")]
    [InlineData("""{ "version": 1, "projects": {}, "$schema": 1 }""", "'$schema' is not a string.")]
    public void AnotherShape_IsAnError(string json, string message) =>
        Assert.Equal(message, ErrorOfFile("--config", json).Message);

    [Theory]
    [InlineData("""{ "version": 1, "projects": {} }""")]
    [InlineData("""{ "version": 1.0, "projects": { "App": {} }, "$schema": "" }""")]
    [InlineData("""{ "version": 1, "projects": { "App": { "codeAnalyzers": [], "ruleSetPath": "", "packageCachePaths": [""] } } }""")]
    public void AFileThatTheSchemaAccepts_IsRead(string json)
    {
        var config = _folder.Resolve(new ConfigOptions { ConfigFile = _folder.Write("file.json", json) });

        Assert.Equal(ConfigSource.Default, config.RulesetPath.Source);
    }

    [Fact]
    public void AProjectWithoutAppJson_IsAnError()
    {
        foreach (var folder in new[] { "Nope", "." })
        {
            var error = ErrorOfFile("--config", $$"""{ "version": 1, "projects": { {{Json(folder)}}: {} } }""");

            Assert.Equal(
                $"project '{folder}' has no app.json in {Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder, _folder.Repo))}.",
                error.Message);
            Assert.Equal(
                "Make the key the folder that holds app.json, absolute or relative to the folder of this file, or remove it.", error.Fix);
        }
    }

    [Fact]
    public void AProjectOrASettingThatIsThereTwice_IsAnError()
    {
        var project = ErrorOfFile("--config", """{ "version": 1, "projects": { "App": {}, "./App/": {} } }""");
        Assert.Equal($"project './App/' is {_folder.Project}, which another key names already.", project.Message);
        Assert.Equal("Keep one key per project.", project.Fix);

        foreach (var projects in new[] { """{ "App": { "ruleSetPath": "a", "ruleSetPath": "b" } }""", """{ "App": {}, "App": {} }""" })
        {
            var error = ErrorOfFile("--config", $$"""{ "version": 1, "projects": {{projects}} }""");
            Assert.StartsWith("it is not valid JSON: ", error.Message);
            Assert.Equal("Correct the JSON, and keep each key once. Comments and trailing commas are allowed.", error.Fix);
        }
    }

    /// <summary>No path can have one, and the path functions throw for it.</summary>
    [Theory]
    [InlineData("--settingspath", """{ "al.ruleSetPath": "a\u0000" }""", "'al.ruleSetPath' has a null character.")]
    [InlineData("--config", """{ "version": 1, "projects": { "a\u0000": {} } }""", "a key of 'projects' has a null character.")]
    public void ANullCharacter_IsAnError(string option, string json, string message) =>
        Assert.Equal(message, ErrorOfFile(option, json).Message);

    /// <summary>Half of a surrogate pair is valid JSON, but no text.</summary>
    [Theory]
    [InlineData("--settingspath", """{ "al.ruleSetPath": "\uD800" }""", "'al.ruleSetPath' is not valid text.")]
    [InlineData("--settingspath", """{ "al.codeAnalyzers": ["a", "\uDC00"] }""", "'al.codeAnalyzers' is not valid text.")]
    [InlineData("--workspacefile", """{ "folders": [{ "path": "\uD800" }] }""", "'path' in 'folders' is not valid text.")]
    [InlineData("--settingspath", """{ "al.ruleSetPath\uD800": 1 }""", "a key is not valid text.")]
    [InlineData("--config", """{ "version": 1, "projects": { "\uD800": {} } }""", "a key is not valid text.")]
    [InlineData(
        "--config",
        """{ "version": 1, "projects": { "App": { "ruleSetPath": "\uD800" } } }""",
        "'ruleSetPath' in project 'App' is not valid text.")]
    public void HalfASurrogatePair_IsAnError(string option, string json, string message)
    {
        var error = ErrorOfFile(option, json);

        Assert.Equal(message, error.Message);
        Assert.Equal("Correct the \\u escape.", error.Fix);
    }
}
