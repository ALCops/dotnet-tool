using ALCops.Engine.Models;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using Xunit;

namespace ALCops.Mcp.Tests.Operations;

/// <summary>The apply_fix operation without a host: what it returns before anything is translated to MCP.</summary>
public sealed class ApplyFixOperationTests : IDisposable
{
    private readonly string _projectPath = TestAnalyzers.CopyFixtureWithAnalyzers("ApplyFixProject", "alcops-applyfix-operation-test");
    private readonly ProjectSessionManager _sessionManager = new(new ProjectLoader());

    private string PagePath => Path.Combine(_projectPath, "MyPage.al");

    public void Dispose()
    {
        _sessionManager.Dispose();
        TestAnalyzers.TryDeleteDirectory(_projectPath);
    }

    private Task<OperationResult<ApplyFixResult>> RunAsync(
        bool dryRun = false, GuardedFileWriter? writer = null, CancellationToken cancellationToken = default) =>
        ApplyFixOperation.RunAsync(
            _sessionManager, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver,
            writer ?? new GuardedFileWriter(), _projectPath, PagePath, "LC0020", 11, 17,
            equivalenceKey: null, analyzers: null, dryRun, cancellationToken);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFix_ReturnsItsChangesAndWritesThemUnlessDryRun(bool dryRun)
    {
        var before = await File.ReadAllTextAsync(PagePath);

        var result = await RunAsync(dryRun);

        Assert.Null(result.Error);
        Assert.Equal((!dryRun, dryRun, "LC0020", PagePath),
            (result.Value!.Applied, result.Value.DryRun, result.Value.DiagnosticId, result.Value.FilePath));
        var change = Assert.Single(result.Value.Changes);
        Assert.Equal(PagePath, change.FilePath);
        Assert.NotEmpty(change.Diff);
        Assert.Equal(dryRun, before == await File.ReadAllTextAsync(PagePath));
    }

    [Fact]
    public async Task AFailedWrite_IsFaultedWithTheKind()
    {
        var writer = new GuardedFileWriter((_, _) => throw new IOException("disk full"));

        var result = await RunAsync(writer: writer);

        Assert.Null(result.Value);
        Assert.Equal(
            ToolError.Faulted(FileWriteConflictKind.WriteFailed,
                $"{PagePath} could not be written (IOException: disk full); the file is unchanged.",
                PagePath, "LC0020", detail: "System.IO.IOException"),
            result.Error);
    }

    /// <summary>The only exception that leaves an operation: a caller that cancelled wants no answer.</summary>
    [Fact]
    public async Task ACancelledCall_Throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(cancellationToken: cancelled.Token));
    }
}
