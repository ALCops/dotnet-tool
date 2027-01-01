using System.Text.Json;
using ALCops.Mcp.Models;
using ALCops.Mcp.Services;
using ALCops.Mcp.Tools;
using Microsoft.Dynamics.Nav.CodeAnalysis.CodeFixes;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>
/// The fix tools on two .al files whose paths differ only in case, which are two files on Linux (#149). Both have
/// LC0020 at 11:17, but at another offset in the text because their object names differ in length, so an edit
/// computed from the other file's diagnostic ends up in the wrong place.
/// </summary>
public sealed class PathCasingFixTests : IDisposable
{
    private const string Rule = "LC0020";
    private const string Property = "ApplicationArea = All;";

    private readonly string _projectPath = TestAnalyzers.CopyFixtureWithAnalyzers("FixAllProject", "alcops-casing-test");
    private readonly ProjectSessionManager _sessionManager = new(new ProjectLoader());
    private readonly CodeFixRunner _runner = new();
    private readonly ProjectAnalyzerResolver _resolver = TestAnalyzers.CreateAnalyzerResolver().Resolver;

    /// <summary>A file of the fixture, and the one the tests add next to it.</summary>
    private readonly string _upper, _lower;

    public PathCasingFixTests()
    {
        _upper = Path.Combine(_projectPath, "PageA.al");
        _lower = Path.Combine(_projectPath, "pagea.al");
        File.Delete(Path.Combine(_projectPath, "PageB.al"));
    }

    public void Dispose()
    {
        _sessionManager.Dispose();
        TestAnalyzers.TryDeleteDirectory(_projectPath);
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task ApplyFix_EditsOnlyTheNamedFile_AtItsOwnOccurrence()
    {
        AddLowerWithAnOccurrence();
        var session = await _sessionManager.GetOrLoadProjectAsync(_projectPath);
        var analyzers = await _resolver.ResolveAsync(_projectPath, null);

        // Both before the first write: after it, only one of the files has the diagnostic.
        foreach (var path in new[] { _upper, _lower })
        {
            var computed = await _runner.ApplyFixAsync(session, path, Rule, 11, 17, null, analyzers);

            Assert.Equal(FixApplyStatus.Applied, computed.Status);
            var change = Assert.Single(computed.Fix!.Changes);
            Assert.Equal(path, change.FilePath);
            AssertFixed(Read(path), change.ModifiedContent);
        }

        string upperBefore = Read(_upper), lowerBefore = Read(_lower);

        AssertChanged(await ApplyFixAsync(_lower), _lower);
        AssertFixed(lowerBefore, Read(_lower));
        Assert.Equal(upperBefore, Read(_upper));

        AssertChanged(await ApplyFixAsync(_upper), _upper);
        AssertFixed(upperBefore, Read(_upper));
        AssertFixed(lowerBefore, Read(_lower));
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task GetFixes_ADiagnosticOfTheOtherFile_IsNotOneOfThisFile()
    {
        AddLowerWithoutAnOccurrence();
        var session = await _sessionManager.GetOrLoadProjectAsync(_projectPath);
        var analyzers = await _resolver.ResolveAsync(_projectPath, null);

        Assert.Single((await _runner.GetFixesAsync(session, _upper, Rule, 11, 17, analyzers)).Fixes);

        var other = await _runner.GetFixesAsync(session, _lower, Rule, 11, 17, analyzers);
        Assert.Empty(other.Fixes);
        Assert.Equal(FixNotFoundReason.NoDiagnosticAtPosition, other.NotFoundReason);
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task ApplyFixAll_DocumentScope_FixesAndReportsOnlyTheNamedFile()
    {
        AddLowerWithAnOccurrence();
        var session = await _sessionManager.GetOrLoadProjectAsync(_projectPath);
        var analyzers = await _resolver.ResolveAsync(_projectPath, null);

        foreach (var path in new[] { _upper, _lower })
        {
            var computed = await _runner.ApplyFixAllAsync(session, Rule, FixAllScope.Document, path, null, analyzers);

            Assert.Equal(FixAllStatus.Completed, computed.Status);
            Assert.Equal(1, computed.DiagnosticsFound);
            var change = Assert.Single(computed.Changes);
            Assert.Equal(path, change.FilePath);
            AssertFixed(Read(path), change.ModifiedContent);

            // The occurrence in the other file is out of scope, so it is not one that remains.
            Assert.Empty(computed.Unfixed);
        }

        string upperBefore = Read(_upper), lowerBefore = Read(_lower);

        AssertChanged(await ApplyFixAllAsync(new PerDocumentFixProvider(), document: _lower), _lower);
        AssertFixed(lowerBefore, Read(_lower));
        Assert.Equal(upperBefore, Read(_upper));
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task ApplyFixAll_ProjectScope_GivesEachFileItsOwnDiagnostics()
    {
        AddLowerWithAnOccurrence();
        var session = await _sessionManager.GetOrLoadProjectAsync(_projectPath);
        var analyzers = new DecoratedProvider(
            await _resolver.ResolveAsync(_projectPath, null), fixProviders: [new PerDocumentFixProvider()]);

        var computed = await _runner.ApplyFixAllAsync(session, Rule, FixAllScope.Project, null, null, analyzers);

        Assert.Equal(FixAllStatus.Completed, computed.Status);
        Assert.Equal([_upper, _lower], computed.Changes.Select(c => c.FilePath));
        foreach (var path in new[] { _upper, _lower })
        {
            var change = Assert.Single(computed.Changes, c => c.FilePath == path);
            AssertFixed(Read(path), change.ModifiedContent);
            Assert.Equal(new FixAllUnfixedDiagnostic(path, 11, 17), Assert.Single(change.Diagnostics));
        }
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task ApplyFixAll_OneFileStale_ListsOnlyTheWrittenFileInFilesChanged()
    {
        AddLowerWithAnOccurrence();
        await _sessionManager.GetOrLoadProjectAsync(_projectPath);
        var upperBefore = Read(_upper);
        var lowerEdited = MakeLowerStale();

        var root = await ApplyFixAllAsync(new PerDocumentFixProvider());

        AssertChanged(root, _upper);
        Assert.Equal(_lower, Assert.Single(root.GetProperty("conflicts").EnumerateArray()).GetProperty("filePath").GetString());
        Assert.Equal(_lower, Assert.Single(root.GetProperty("unfixedDiagnostics").EnumerateArray()).GetProperty("filePath").GetString());
        AssertFixed(upperBefore, Read(_upper));
        Assert.Equal(lowerEdited, Read(_lower));
    }

    /// <summary>A side edit makes the fix-all all or none, also when its file has the name of one with an occurrence.</summary>
    [CaseSensitivityFact(caseSensitive: true)]
    public async Task ApplyFixAll_SideEditOfTheOtherFileStale_WritesNothing()
    {
        AddLowerWithoutAnOccurrence();
        await _sessionManager.GetOrLoadProjectAsync(_projectPath);
        var upperBefore = Read(_upper);
        var lowerEdited = MakeLowerStale();

        var root = await ApplyFixAllAsync(new TwoDocumentFixProvider(Path.GetFileName(_lower)));

        Assert.False(root.GetProperty("applied").GetBoolean());
        Assert.Empty(root.GetProperty("filesChanged").EnumerateArray());
        Assert.Equal(_lower, Assert.Single(root.GetProperty("conflicts").EnumerateArray()).GetProperty("filePath").GetString());
        Assert.Equal(upperBefore, Read(_upper));
        Assert.Equal(lowerEdited, Read(_lower));
    }

    private void AddLowerWithAnOccurrence() => AddLower(Read(_upper));

    private void AddLowerWithoutAnOccurrence()
    {
        var text = Read(_upper);
        AddLower(text.Remove(text.LastIndexOf(Property, StringComparison.Ordinal), Property.Length));
    }

    private void AddLower(string text) =>
        File.WriteAllText(_lower, text.Replace("page 50100 PageA", "page 50103 PageWithAMuchLongerName", StringComparison.Ordinal));

    /// <summary>
    /// A same-length edit with the old timestamp, which the refresh skips: the fix is computed from the cached
    /// text, and the write refuses the file. Returns the edited text.
    /// </summary>
    private string MakeLowerStale()
    {
        var stamp = File.GetLastWriteTimeUtc(_lower);
        var edited = Read(_lower).Replace("50103", "50109", StringComparison.Ordinal);
        File.WriteAllText(_lower, edited);
        File.SetLastWriteTimeUtc(_lower, stamp);
        return edited;
    }

    private static string Read(string path) => File.ReadAllText(path);

    private async Task<JsonElement> ApplyFixAsync(string path) =>
        ToolResultAssert.Ok(await ApplyFixTool.RunAsync(
            _sessionManager, _runner, async (project, specs, ct) => await _resolver.ResolveAsync(project, specs, ct),
            new GuardedFileWriter(), _projectPath, path, Rule, 11, 17, null, null, dryRun: false, CancellationToken.None));

    private async Task<JsonElement> ApplyFixAllAsync(CodeFixProvider provider, string? document = null) =>
        ToolResultAssert.Ok(await ApplyFixAllTool.RunAsync(
            _sessionManager, _runner, DecoratedProvider.Resolving(_resolver, provider), new GuardedFileWriter(),
            _projectPath, Rule, document is null ? "project" : "document", document, null, null, dryRun: false, CancellationToken.None));

    /// <summary>The answer says that the tool changed <paramref name="path"/> and no other file.</summary>
    private static void AssertChanged(JsonElement root, string path)
    {
        Assert.True(root.GetProperty("applied").GetBoolean());
        Assert.Equal(path, Assert.Single(root.GetProperty("changes").EnumerateArray()).GetProperty("filePath").GetString());
        if (root.TryGetProperty("filesChanged", out var filesChanged))
            Assert.Equal(path, Assert.Single(filesChanged.EnumerateArray()).GetString());
    }

    /// <summary>
    /// <paramref name="actual"/> is <paramref name="original"/> without the property of the field, the last one in
    /// the file. Whitespace does not count: the fixes differ in what they leave of the line.
    /// </summary>
    private static void AssertFixed(string original, string actual)
    {
        var expected = original.Remove(original.LastIndexOf(Property, StringComparison.Ordinal), Property.Length);
        Assert.Equal(WithoutWhitespace(expected), WithoutWhitespace(actual));
    }

    private static string WithoutWhitespace(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
}
