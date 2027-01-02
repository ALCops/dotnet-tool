using ALCops.Engine.Models;
using ALCops.Engine.Services;
using ALCops.Engine.Services.Operations;
using Xunit;

namespace ALCops.Mcp.Tests.Operations;

/// <summary>
/// The apply_fix_all operation without a host: what it returns before anything is translated to MCP. FixAllProject
/// has LC0020 in PageA.al and PageB.al, and none in PageC.al.
/// </summary>
public sealed class ApplyFixAllOperationTests : IDisposable
{
    private readonly string _projectPath = TestAnalyzers.CopyFixtureWithAnalyzers("FixAllProject", "alcops-applyfixall-operation-test");
    private readonly ProjectSessionManager _sessionManager = new(new ProjectLoader());

    public void Dispose()
    {
        _sessionManager.Dispose();
        TestAnalyzers.TryDeleteDirectory(_projectPath);
    }

    private string PathOf(string name) => Path.Combine(_projectPath, name);

    private Task<OperationResult<ApplyFixAllResult>> RunAsync(
        string scope = "project", string? filePath = null, bool dryRun = false, CancellationToken cancellationToken = default) =>
        ApplyFixAllOperation.RunAsync(
            _sessionManager, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
            _projectPath, "LC0020", scope, filePath, equivalenceKey: null, analyzers: null, dryRun, cancellationToken);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Occurrences_ReturnWhatChangedAndAreFixedUnlessDryRun(bool dryRun)
    {
        string[] changed = [PathOf("PageA.al"), PathOf("PageB.al")];
        var before = changed.Select(File.ReadAllText).ToArray();

        var result = await RunAsync(dryRun: dryRun);

        Assert.Null(result.Error);
        var completed = Assert.IsType<ApplyFixAllCompleted>(result.Value);
        Assert.Equal((!dryRun, dryRun, 2), (completed.Applied, completed.DryRun, completed.DiagnosticsFound));
        Assert.Equal(changed, completed.FilesChanged);
        Assert.Equal(changed, completed.Changes.Select(change => change.FilePath));
        Assert.Empty(completed.Conflicts);
        Assert.Empty(completed.UnfixedDiagnostics);
        Assert.Equal(dryRun, before.SequenceEqual(changed.Select(File.ReadAllText)));
    }

    [Fact]
    public async Task NoOccurrence_IsAResultAndNotAnError()
    {
        var result = await RunAsync("document", PathOf("PageC.al"));

        Assert.Null(result.Error);
        var nothingFound = Assert.IsType<ApplyFixAllNothingFound>(result.Value);
        Assert.Equal("No occurrences of LC0020 were found in the given scope.", nothingFound.Message);
    }

    [Fact]
    public async Task AnUnknownScope_IsInvalid()
    {
        var result = await RunAsync("workspace");

        Assert.Null(result.Value);
        Assert.Equal(ToolError.Invalid("Unknown scope 'workspace'. Use 'project' or 'document'."), result.Error);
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
