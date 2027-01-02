using ALCops.Engine.Services;
using Xunit;

namespace ALCops.Mcp.Tests;

public sealed class RulesetLoaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("alcops-ruleset-test-").FullName;

    public void Dispose() => TestAnalyzers.TryDeleteDirectory(_root);

    private string Write(string name, string json)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, json);
        return path;
    }

    private static string Rule(string id, string action) =>
        $$"""{ "rules": [ { "id": "{{id}}", "action": "{{action}}" } ] }""";

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task RulesetsThatDifferOnlyInCase_AreTwoCacheEntriesWhereTheFileSystemIsCaseSensitive()
    {
        string lower = Write("my.ruleset.json", Rule("LC0001", "None")), upper = Write("MY.ruleset.json", Rule("LC0001", "Error"));
        var loader = new RulesetLoader();

        Assert.Equal(RuleAction.None, (await loader.LoadAsync(lower))["LC0001"]);
        Assert.Equal(RuleAction.Error, (await loader.LoadAsync(upper))["LC0001"]);
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task IncludedRulesetsThatDifferOnlyInCase_AreNotACycleWhereTheFileSystemIsCaseSensitive()
    {
        Write("my.ruleset.json", Rule("LC0001", "None"));
        Write("MY.ruleset.json", Rule("LC0002", "Error"));
        var main = Write("main.ruleset.json",
            """{ "includedRuleSets": [ { "action": "Default", "path": "./my.ruleset.json" }, { "action": "Default", "path": "./MY.ruleset.json" } ] }""");

        var rules = await new RulesetLoader().LoadAsync(main);

        Assert.Equal(RuleAction.None, rules["LC0001"]);
        Assert.Equal(RuleAction.Error, rules["LC0002"]);
    }

    [Fact]
    public async Task RulesetsThatIncludeEachOther_AreEachReadOnce()
    {
        Write("other.ruleset.json",
            """{ "includedRuleSets": [ { "action": "Default", "path": "./main.ruleset.json" } ], "rules": [ { "id": "LC0002", "action": "Error" } ] }""");
        var main = Write("main.ruleset.json",
            """{ "includedRuleSets": [ { "action": "Default", "path": "./other.ruleset.json" } ], "rules": [ { "id": "LC0001", "action": "None" } ] }""");

        var rules = await new RulesetLoader().LoadAsync(main);

        Assert.Equal(RuleAction.None, rules["LC0001"]);
        Assert.Equal(RuleAction.Error, rules["LC0002"]);
    }
}
