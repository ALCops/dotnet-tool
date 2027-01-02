using System.Collections.Concurrent;
using System.Text.Json;

namespace ALCops.Engine.Services;

internal sealed class RulesetLoader
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly ConcurrentDictionary<(string Path, bool EnableExternal), CachedRuleset> _cache = new(
        EqualityComparer<(string Path, bool EnableExternal)>.Create(
            (x, y) => x.EnableExternal == y.EnableExternal && ProjectScope.PathComparer.Equals(x.Path, y.Path),
            key => HashCode.Combine(ProjectScope.PathComparer.GetHashCode(key.Path), key.EnableExternal)));

    /// <summary>What a URL last answered. It stands in when the URL does not answer, so that local edits still apply then.</summary>
    private readonly ConcurrentDictionary<string, RulesetDocument> _external = new();

    /// <summary>
    /// The merged rules, and the local files that they come from, the included ones too, with the stamp from before the
    /// read. The stamp is null for a file that did not exist or could not be read.
    /// </summary>
    private sealed record CachedRuleset(
        Dictionary<string, RuleAction> Rules, IReadOnlyDictionary<string, FileStamp?> Files)
    {
        public bool IsCurrent => Files.All(file => FileStamp.OfExisting(file.Key) == file.Value);
    }

    /// <summary>
    /// Loads a ruleset and all its included rulesets, returning a merged map of diagnosticId → action.
    /// Later rules override earlier ones. Local rules override included rulesets. Read again when one of its local
    /// files has changed; a ruleset behind a URL only together with those. When a local one cannot be read, for example
    /// because it is being saved, the rules stay as they were: without it, a rule that the project switched off would be on.
    /// A URL that fails holds nothing up: what it last answered is used, and it adds no rules when it never answered.
    /// </summary>
    public async Task<Dictionary<string, RuleAction>> LoadAsync(string rulesetPath, bool enableExternalRulesets = true)
    {
        var fullPath = Path.GetFullPath(rulesetPath);
        if (_cache.TryGetValue((fullPath, enableExternalRulesets), out var cached) && cached.IsCurrent)
            return cached.Rules;

        var result = new Dictionary<string, RuleAction>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, FileStamp?>(ProjectScope.PathComparer);

        // Holds URLs of external rulesets too, and one comparer is enough for both: a URL in two casings is read twice
        // on Linux, and once on Windows and macOS.
        var visited = new HashSet<string>(ProjectScope.PathComparer);
        var complete = await LoadRecursiveAsync(fullPath, result, enableExternalRulesets, visited, files);
        if (!complete && cached is not null)
        {
            Console.Error.WriteLine($"Warning: The rules of {fullPath} stay as they were until all its local rulesets can be read.");
            return cached.Rules;
        }

        _cache[(fullPath, enableExternalRulesets)] = new CachedRuleset(result, files);
        return result;
    }

    /// <summary>Merges the rules of a ruleset and of those it includes into <paramref name="mergedRules"/>.</summary>
    /// <returns>False when a local ruleset could not be read. One that does not exist has no rules.</returns>
    private async Task<bool> LoadRecursiveAsync(
        string pathOrUrl,
        Dictionary<string, RuleAction> mergedRules,
        bool enableExternalRulesets,
        HashSet<string> visited,
        Dictionary<string, FileStamp?> files)
    {
        if (!visited.Add(pathOrUrl))
            return true; // Prevent circular includes

        // Before the read, so that a write in between counts as a change.
        if (!IsUrl(pathOrUrl))
            files[pathOrUrl] = FileStamp.OfExisting(pathOrUrl);

        RulesetDocument? doc;
        try
        {
            doc = await ParseRulesetAsync(pathOrUrl, enableExternalRulesets);
            if (doc is not null && IsUrl(pathOrUrl))
                _external[pathOrUrl] = doc;
        }
        catch (Exception ex)
        {
            if (!IsUrl(pathOrUrl))
            {
                Console.Error.WriteLine($"Warning: Failed to load ruleset {pathOrUrl}: {ex.Message}");

                // A locked file keeps its stamp when it can be read again.
                if (ex is IOException or UnauthorizedAccessException)
                    files[pathOrUrl] = null;
                return false;
            }

            var consequence = _external.TryGetValue(pathOrUrl, out doc) ? "what it last answered is used" : "it adds no rules";
            Console.Error.WriteLine($"Warning: Failed to load ruleset {pathOrUrl}, so {consequence}: {ex.Message}");
        }

        if (doc is null)
            return true;

        var complete = true;

        // Apply generalAction as baseline (if specified)
        // generalAction is handled by callers when checking diagnostics —
        // we store it as a wildcard entry "*"
        if (doc.GeneralAction is not null && TryParseAction(doc.GeneralAction, out var generalAction))
        {
            mergedRules["*"] = generalAction;
        }

        // Process included rulesets first (they can be overridden by local rules)
        if (doc.IncludedRuleSets is not null)
        {
            foreach (var include in doc.IncludedRuleSets)
            {
                if (include.Path is null)
                    continue;

                var isExternal = IsUrl(include.Path);

                if (isExternal && !enableExternalRulesets)
                {
                    Console.Error.WriteLine($"Warning: Skipping external ruleset {include.Path} (enableExternalRulesets is false)");
                    continue;
                }

                // Resolve relative paths against the current ruleset's directory
                var resolvedPath = isExternal
                    ? include.Path
                    : ResolveRelativePath(pathOrUrl, include.Path);

                complete &= await LoadRecursiveAsync(resolvedPath, mergedRules, enableExternalRulesets, visited, files);
            }
        }

        // Apply local rules (override included rulesets)
        if (doc.Rules is not null)
        {
            foreach (var rule in doc.Rules)
            {
                if (rule.Id is not null && rule.Action is not null && TryParseAction(rule.Action, out var action))
                {
                    mergedRules[rule.Id] = action;
                }
            }
        }

        return complete;
    }

    private static async Task<RulesetDocument?> ParseRulesetAsync(string pathOrUrl, bool enableExternalRulesets)
    {
        string json;

        if (IsUrl(pathOrUrl))
        {
            if (!enableExternalRulesets)
                return null;

            json = await HttpClient.GetStringAsync(pathOrUrl);
        }
        else
        {
            if (!File.Exists(pathOrUrl))
                return null;

            json = await File.ReadAllTextAsync(pathOrUrl);
        }

        return JsonSerializer.Deserialize<RulesetDocument>(json, RulesetJsonOptions);
    }

    internal static bool IsUrl(string pathOrUrl) =>
        pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string ResolveRelativePath(string basePath, string relativePath)
    {
        if (IsUrl(basePath))
        {
            // Resolve relative to URL directory
            var baseUri = new Uri(basePath);
            return new Uri(baseUri, relativePath).AbsoluteUri;
        }

        var baseDir = Path.GetDirectoryName(basePath) ?? ".";
        return Path.GetFullPath(Path.Combine(baseDir, relativePath));
    }

    private static bool TryParseAction(string value, out RuleAction action)
    {
        action = value.ToLowerInvariant() switch
        {
            "error" => RuleAction.Error,
            "warning" => RuleAction.Warning,
            "info" => RuleAction.Info,
            "hidden" => RuleAction.Hidden,
            "none" => RuleAction.None,
            "default" => RuleAction.Default,
            _ => RuleAction.Default
        };
        return true;
    }

    private static readonly JsonSerializerOptions RulesetJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private sealed class RulesetDocument
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? GeneralAction { get; set; }
        public List<IncludedRuleSet>? IncludedRuleSets { get; set; }
        public List<RuleEntry>? Rules { get; set; }
    }

    private sealed class IncludedRuleSet
    {
        public string? Action { get; set; }
        public string? Path { get; set; }
    }

    private sealed class RuleEntry
    {
        public string? Id { get; set; }
        public string? Action { get; set; }
        public string? Justification { get; set; }
    }
}

internal enum RuleAction
{
    Default,
    Error,
    Warning,
    Info,
    Hidden,
    None
}
