using System.Text.Json;
using ALCops.Engine.Services;

namespace ALCops.Engine.Config;

/// <summary>
/// Reads one of the files that an option can name. What cannot be used is a <see cref="ConfigException"/>, where
/// Microsoft's agentic language server goes on without the setting or the file (D9).
/// </summary>
internal sealed class ConfigFileReader
{
    private const string StringType = "a string";
    private const string BooleanType = "true or false";
    private const string StringsType = "an array of strings";
    private const string StringOrStringsType = "a string or an array of strings";

    private static readonly JsonDocumentOptions VsCodeJson = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>In a settings file the last one wins, as in VS Code.</summary>
    private static readonly JsonDocumentOptions ConfigJson = VsCodeJson with { AllowDuplicateProperties = false };

    private static readonly string[] TopLevelKeys = ["$schema", "version", "projects"];

    private static readonly string[] ProjectKeys =
        ["codeAnalyzers", "ruleSetPath", "enableExternalRulesets", "packageCachePaths", "assemblyProbingPaths"];

    private readonly string _path;
    private readonly ConfigSource _source;

    private ConfigFileReader(string option, string path)
    {
        _path = path;
        _source = new ConfigSource(option, path);
    }

    /// <summary>Any VS Code settings file. Other settings in it are ignored.</summary>
    public static ConfigSettings ReadSettings(string path)
    {
        var (reader, root) = Open(ConfigOptions.SettingsPathOption, path, "a VS Code settings file", VsCodeJson);
        return reader.ReadVsCodeSettings(root, where: "");
    }

    /// <summary>
    /// A <c>.code-workspace</c> file: its folders, absolute and each once, and its inline settings. A folder without a path
    /// is left out: VS Code gives a remote one a <c>uri</c> instead.
    /// </summary>
    public static (IReadOnlyList<string> Folders, ConfigSettings Settings) ReadWorkspace(string path)
    {
        var (reader, root) = Open(ConfigOptions.WorkspaceFileOption, path, "a .code-workspace file", VsCodeJson);

        var settings = reader.Find(root, "settings") is not { } inline ? new ConfigSettings()
            : inline.ValueKind == JsonValueKind.Object ? reader.ReadVsCodeSettings(inline, where: " in 'settings'")
            : throw reader.NotOfType("'settings'", "an object");
        return (reader.ReadFolders(root), settings);
    }

    /// <summary>The <c>--config</c> file (D31): the settings by project folder.</summary>
    public static IReadOnlyDictionary<string, ConfigSettings> ReadConfig(string path)
    {
        var (reader, root) = Open(ConfigOptions.ConfigFileOption, path, "an ALCops configuration file", ConfigJson);

        // First: a file of another version can have other keys.
        reader.CheckVersion(root);
        reader.CheckKeys(root, TopLevelKeys, where: "");
        if (root.TryGetProperty("$schema", out var schema) && schema.ValueKind != JsonValueKind.String)
            throw reader.NotOfType("'$schema'", StringType);
        if (!root.TryGetProperty("projects", out var projects))
            throw reader.Error("'projects' is missing.", "Add \"projects\": {}, with an entry for each project.");
        if (projects.ValueKind != JsonValueKind.Object)
            throw reader.NotOfType("'projects'", "an object");

        var settings = new Dictionary<string, ConfigSettings>(ProjectScope.PathComparer);
        foreach (var project in projects.EnumerateObject())
        {
            var folder = reader.ResolveProjectFolder(project.Name);
            if (!settings.TryAdd(folder, reader.ReadProject(project)))
            {
                throw reader.Error(
                    $"project '{project.Name}' is {folder}, which another key names already.", "Keep one key per project.");
            }
        }

        return settings;
    }

    private static (ConfigFileReader Reader, JsonElement Root) Open(
        string option, string path, string kind, JsonDocumentOptions jsonOptions)
    {
        var passAPath = $"Pass the path of {kind}, or leave {option} out.";
        if (string.IsNullOrWhiteSpace(path))
            throw new ConfigException(new ConfigError(option, null, $"{option} has no value.", passAPath));

        var reader = new ConfigFileReader(option, Path.GetFullPath(path));
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(reader._path), jsonOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? (reader, document.RootElement.Clone())
                : throw reader.Error("it is not a JSON object.", "Put the settings in an object: { ... }.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw reader.Error("the file does not exist.", passAPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw reader.Error($"the file cannot be read: {ex.Message}", "Check that it is a file that this user can read.");
        }
        catch (JsonException ex)
        {
            throw reader.Error(
                $"it is not valid JSON: {ex.Message}",
                jsonOptions.AllowDuplicateProperties
                    ? "Correct the JSON. Comments and trailing commas are allowed."
                    : "Correct the JSON, and keep each key once. Comments and trailing commas are allowed.");
        }
        catch (InvalidOperationException)
        {
            // Looking for a key that is there twice reads every key.
            throw reader.NotText("a key");
        }
    }

    private ConfigSettings ReadVsCodeSettings(JsonElement settings, string where)
    {
        return new ConfigSettings
        {
            CodeAnalyzers = Strings("al.codeAnalyzers", StringsType),
            RulesetPath = Get("al.ruleSetPath", ReadString),
            EnableExternalRulesets = Get("al.enableExternalRulesets", ReadBoolean),
            PackageCachePaths = Strings("al.packageCachePath", StringOrStringsType),
            AssemblyProbingPaths = Strings("al.assemblyProbingPaths", StringOrStringsType),
        };

        ConfigValue<T>? Get<T>(string key, Func<JsonElement, string, ConfigValue<T>?> read) =>
            Find(settings, key) is { } value ? read(value, $"'{key}'{where}") : null;

        ConfigValue<IReadOnlyList<string>>? Strings(string key, string type) =>
            Get(key, (value, name) => ReadStrings(value, name, type));
    }

    /// <summary>Every value has the one type that the schema gives it, so null is an error here.</summary>
    private ConfigSettings ReadProject(JsonProperty project)
    {
        if (project.Value.ValueKind != JsonValueKind.Object)
            throw NotOfType($"project '{project.Name}'", "an object");

        var where = $" in project '{project.Name}'";
        CheckKeys(project.Value, ProjectKeys, where);
        return new ConfigSettings
        {
            CodeAnalyzers = Strings("codeAnalyzers"),
            RulesetPath = Get("ruleSetPath", ReadString),
            EnableExternalRulesets = Get("enableExternalRulesets", ReadBoolean),
            PackageCachePaths = Strings("packageCachePaths"),
            AssemblyProbingPaths = Strings("assemblyProbingPaths"),
        };

        ConfigValue<T>? Get<T>(string key, Func<JsonElement, string, ConfigValue<T>?> read) =>
            project.Value.TryGetProperty(key, out var value) ? read(value, $"'{key}'{where}") : null;

        ConfigValue<IReadOnlyList<string>>? Strings(string key) =>
            Get(key, (value, name) => ReadStrings(value, name, StringsType));
    }

    private List<string> ReadFolders(JsonElement root)
    {
        if (Find(root, "folders") is not { } folders)
            return [];
        if (folders.ValueKind != JsonValueKind.Array)
            throw NotOfType("'folders'", "an array");

        var paths = new List<string>();
        foreach (var folder in folders.EnumerateArray())
        {
            if (folder.ValueKind != JsonValueKind.Object)
                throw NotOfType("an entry of 'folders'", "an object");
            if (Find(folder, "path") is { } path && ReadString(path, "'path' in 'folders'") is { } value)
                paths.Add(ResolveFolder(value.Value));
        }

        return [.. paths.Distinct(ProjectScope.PathComparer)];
    }

    private void CheckVersion(JsonElement root)
    {
        // Not GetInt32: 1.0 is 1 in a JSON schema.
        var problem = !root.TryGetProperty("version", out var version) ? "is missing"
            : version.ValueKind == JsonValueKind.Number && version.TryGetDecimal(out var number) && number == 1 ? null
            : $"is {version.GetRawText()}";
        if (problem is not null)
            throw Error($"'version' {problem}.", "Set \"version\": 1, the version that this tool reads, or update the tool.");
    }

    private void CheckKeys(JsonElement element, string[] known, string where)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!known.Contains(property.Name))
            {
                throw Error(
                    $"'{property.Name}'{where} is not a known key.",
                    $"Remove it, or correct it to one of: {string.Join(", ", known)}.");
            }
        }
    }

    private string ResolveProjectFolder(string key)
    {
        CheckNoNull(key, "a key of 'projects'");
        var folder = ResolveFolder(key);
        return File.Exists(Path.Combine(folder, "app.json"))
            ? folder
            : throw Error(
                $"project '{key}' has no app.json in {folder}.",
                "Make the key the folder that holds app.json, absolute or relative to the folder of this file, or remove it.");
    }

    /// <summary>A relative path is relative to the folder of the file.</summary>
    private string ResolveFolder(string path) =>
        ProjectScope.Normalize(Path.GetFullPath(path, Path.GetDirectoryName(_path)!));

    private ConfigValue<string>? ReadString(JsonElement value, string name) =>
        ConfigSettings.Text(GetString(value, name, StringType), _source);

    private ConfigValue<bool>? ReadBoolean(JsonElement value, string name) =>
        value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? new(value.GetBoolean(), _source)
            : throw NotOfType(name, BooleanType);

    private ConfigValue<IReadOnlyList<string>>? ReadStrings(JsonElement value, string name, string type) =>
        value.ValueKind == JsonValueKind.Array
            ? ConfigSettings.List(value.EnumerateArray().Select(entry => GetString(entry, name, type)), _source)
            : type == StringOrStringsType
                ? ConfigSettings.List([GetString(value, name, type)], _source)
                : throw NotOfType(name, type);

    private string GetString(JsonElement value, string name, string type)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw NotOfType(name, type);

        string text;
        try
        {
            text = value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            throw NotText(name);
        }

        CheckNoNull(text, name);
        return text;
    }

    private void CheckNoNull(string text, string name)
    {
        if (text.Contains('\0', StringComparison.Ordinal))
            throw Error($"{name} has a null character.", "Remove \\u0000 from it.");
    }

    /// <summary>A property that is null counts as not there, as for VS Code.</summary>
    private JsonElement? Find(JsonElement element, string key)
    {
        try
        {
            return element.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
        }
        catch (InvalidOperationException)
        {
            // Another key, which starts like this one and has an escape.
            throw NotText("a key");
        }
    }

    private ConfigException NotOfType(string name, string type) => Error($"{name} is not {type}.", $"Make it {type}.");

    /// <summary>For half a surrogate pair (<c>"\uD800"</c>): the parser accepts it, and only reading the text throws.</summary>
    private ConfigException NotText(string name) => Error($"{name} is not valid text.", "Correct the \\u escape.");

    private ConfigException Error(string message, string fix) =>
        new(new ConfigError(_source.Name, _path, $"{_source}: {message}", fix));
}
