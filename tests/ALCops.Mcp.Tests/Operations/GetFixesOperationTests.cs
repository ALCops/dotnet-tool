using ALCops.Engine.Models;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using Xunit;

namespace ALCops.Mcp.Tests.Operations;

/// <summary>The get_fixes operation without a host: what it returns before anything is translated to MCP.</summary>
public sealed class GetFixesOperationTests : IDisposable
{
    private readonly string _projectPath = TestAnalyzers.CopyFixtureWithAnalyzers("ApplyFixProject", "alcops-getfixes-operation-test");
    private readonly ProjectSessionManager _sessionManager = new(new ProjectLoader());

    private string PagePath => Path.Combine(_projectPath, "MyPage.al");

    public void Dispose()
    {
        _sessionManager.Dispose();
        TestAnalyzers.TryDeleteDirectory(_projectPath);
    }

    private Task<OperationResult<GetFixesResult>> RunAsync(
        int line, int column, string? projectPath = null, CancellationToken cancellationToken = default) =>
        GetFixesOperation.RunAsync(
            _sessionManager, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver,
            projectPath ?? _projectPath, PagePath, "LC0020", line, column, analyzers: null, cancellationToken);

    [Fact]
    public async Task ADiagnosticWithAFix_ReturnsItsFixes()
    {
        var result = await RunAsync(11, 17);

        Assert.Null(result.Error);
        Assert.Equal(("LC0020", PagePath, 11, 17),
            (result.Value!.DiagnosticId, result.Value.FilePath, result.Value.Line, result.Value.Column));
        Assert.NotEmpty(result.Value.Fixes);
    }

    [Fact]
    public async Task NoDiagnosticAtThePosition_IsNotFoundWithTheReason()
    {
        var result = await RunAsync(1, 1);

        Assert.Null(result.Value);
        // The detail names the dependencies that did not load, which is not what this test is about.
        Assert.Equal(
            ToolError.NotFound(FixNotFoundReason.NoDiagnosticAtPosition,
                $"No LC0020 at {PagePath}:1:1; re-run analyze and use its line/column.", PagePath, "LC0020"),
            result.Error! with { Detail = null });
    }

    [Fact]
    public async Task AFolderWithoutAppJson_IsInvalid()
    {
        var result = await RunAsync(11, 17, projectPath: Path.GetTempPath());

        Assert.Equal(ToolErrorCode.Invalid, result.Error!.Error);
    }

    /// <summary>The only exception that leaves an operation: a caller that cancelled wants no answer.</summary>
    [Fact]
    public async Task ACancelledCall_Throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => RunAsync(11, 17, cancellationToken: cancelled.Token));
    }
}
