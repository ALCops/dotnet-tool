using ALCops.Engine.Models;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ALCops.Mcp.Tests.Operations;

/// <summary>The list_rules operation without a host: what it returns before anything is translated to MCP.</summary>
public sealed class ListRulesOperationTests : IDisposable
{
    private readonly string _projectPath = TestAnalyzers.CopyFixtureWithAnalyzers("ApplyFixProject", "alcops-listrules-operation-test");

    public void Dispose() => TestAnalyzers.TryDeleteDirectory(_projectPath);

    private Task<OperationResult<ListRulesResult>> RunAsync(
        string? projectPath = null, string? copFilter = null, bool verbose = false, bool withoutResolver = false)
    {
        var (analyzerResolver, loader) = TestAnalyzers.CreateAnalyzerResolver();
        var workspace = new WorkspaceStartupResolver(
            analyzerResolver, loader, NullLogger<WorkspaceStartupResolver>.Instance, [_projectPath]);
        return ListRulesOperation.RunAsync(
            withoutResolver ? null! : analyzerResolver, workspace, projectPath, copFilter, analyzers: null, verbose,
            CancellationToken.None);
    }

    [Fact]
    public async Task Compact_ReturnsTheRulesOfTheStartupProjectById()
    {
        var result = await RunAsync(copFilter: "alcops.lintercop");

        Assert.Null(result.Error);
        var list = Assert.IsType<CompactRuleList>(result.Value);
        Assert.Null(list.Warnings);
        Assert.Contains(list.Rules, rule => rule.Id == "LC0020");
        Assert.All(list.Rules, rule => Assert.Equal("ALCops.LinterCop", rule.Cop));
        Assert.Equal(list.Rules.Select(rule => rule.Id).Order(), list.Rules.Select(rule => rule.Id));
    }

    [Fact]
    public async Task Verbose_ReturnsTheFullMetadata()
    {
        var result = await RunAsync(verbose: true);

        var list = Assert.IsType<VerboseRuleList>(result.Value);
        var rule = Assert.Single(list.Rules, rule => rule.Id == "LC0020");
        Assert.True(rule.HasCodeFix);
        Assert.Equal("ALCops.LinterCop", rule.CopName);
    }

    [Fact]
    public async Task AnotherProject_IsInvalid()
    {
        var result = await RunAsync(projectPath: Path.Combine(_projectPath, "other"));

        Assert.Null(result.Value);
        Assert.Equal(ToolErrorCode.Invalid, result.Error!.Error);
        Assert.Contains(_projectPath, result.Error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnUnexpectedException_IsFaulted()
    {
        var result = await RunAsync(withoutResolver: true);

        Assert.Equal(ToolErrorCode.Faulted, result.Error!.Error);
        Assert.Equal("System.NullReferenceException", result.Error.Detail);
    }
}
