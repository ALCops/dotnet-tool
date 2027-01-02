using System.Text.Json;
using Xunit;

namespace ALCops.Mcp.Tests.Contracts;

/// <summary>
/// Pins the published JSON schema of the <c>--config</c> file, version 1 (D31). The test project copies the file that
/// the package ships to its output. No JSON schema validator is referenced, so these tests look at the schema itself;
/// that documents are accepted and refused as it says is tested with the reader, in <c>ConfigErrorTests</c>.
/// </summary>
public sealed class ConfigSchemaTests
{
    private static readonly string SchemaFile = Path.Combine(AppContext.BaseDirectory, "schemas", "alcops-config.v1.json");

    /// <summary>A change here is a contract change: see <c>tests/README.md</c>.</summary>
    [Fact]
    public async Task ConfigSchemaV1() => await Verify(await File.ReadAllTextAsync(SchemaFile));

    /// <summary><c>{ "version": 1, "projects": {} }</c> is the smallest document.</summary>
    [Fact]
    public async Task TheTopLevel_NeedsAVersionAndProjects_AndTakesOnlySchemaNextToThem()
    {
        var schema = await ReadSchemaAsync();

        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Equal(["projects", "version"], Names(schema.GetProperty("required")));
        Assert.Equal(["$schema", "projects", "version"], PropertyNames(schema));
        AssertRefusesUnknownKeys(schema);
        Assert.Equal(1, schema.GetProperty("properties").GetProperty("version").GetProperty("const").GetInt32());
    }

    [Fact]
    public async Task AProject_TakesOnlyTheFiveSettings_AndNeedsNone()
    {
        var project = ProjectSchema(await ReadSchemaAsync());

        Assert.Equal("object", project.GetProperty("type").GetString());
        Assert.False(project.TryGetProperty("required", out _), "Every setting of a project is optional.");
        Assert.Equal(
            ["assemblyProbingPaths", "codeAnalyzers", "enableExternalRulesets", "packageCachePaths", "ruleSetPath"],
            PropertyNames(project));
        AssertRefusesUnknownKeys(project);
    }

    [Theory]
    [InlineData("codeAnalyzers", "array")]
    [InlineData("ruleSetPath", "string")]
    [InlineData("enableExternalRulesets", "boolean")]
    [InlineData("packageCachePaths", "array")]
    [InlineData("assemblyProbingPaths", "array")]
    public async Task ASetting_HasOneType(string name, string type)
    {
        var setting = ProjectSchema(await ReadSchemaAsync()).GetProperty("properties").GetProperty(name);

        Assert.Equal(type, setting.GetProperty("type").GetString());
        if (type == "array")
            Assert.Equal("string", setting.GetProperty("items").GetProperty("type").GetString());
    }

    private static async Task<JsonElement> ReadSchemaAsync() =>
        JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(SchemaFile));

    /// <summary>The schema of every value in <c>projects</c>, whatever its key.</summary>
    private static JsonElement ProjectSchema(JsonElement schema) =>
        schema.GetProperty("properties").GetProperty("projects").GetProperty("additionalProperties");

    private static void AssertRefusesUnknownKeys(JsonElement schema) =>
        Assert.Equal(JsonValueKind.False, schema.GetProperty("additionalProperties").ValueKind);

    private static IEnumerable<string> PropertyNames(JsonElement schema) =>
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);

    private static IEnumerable<string> Names(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal);
}
