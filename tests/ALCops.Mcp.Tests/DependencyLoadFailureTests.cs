using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ALCops.Engine.Models;
using ALCops.Engine.Services;
using ALCops.Mcp.Tests.Spikes;
using ALCops.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;
using ProjectLoader = ALCops.Engine.Services.ProjectLoader;

namespace ALCops.Mcp.Tests;

/// <summary>
/// A dependency whose package the compiler cannot load (issue #131): the fix tools' <c>NotFound</c> names it in
/// <c>detail</c>, because "nothing found" is then not the same as "nothing to fix", and the log names it once per load.
/// For the same reason every success of <c>apply_fix_all</c> names it in <c>warning</c>, without occurrences
/// (issue #135) and with them (issue #138).
/// </summary>
public sealed class DependencyLoadFailureTests : IDisposable
{
    private const string PackageName = "ALCops_Dependency_1.0.0.0.app";

    /// <summary>PC0037 is reported here, on a field of the dependency, when the dependency loads.</summary>
    private const string UseValidate = "PC0037";

    /// <summary>A rule about pages, which the fixture does not have.</summary>
    private const string NoOccurrences = "LC0020";

    /// <summary>How the warning of <c>apply_fix_all</c> starts, before the line per failure.</summary>
    private const string IncompleteCompilation = "Packages of dependencies could not be loaded";

    private const string IgnoredFilePath = "filePath is ignored when scope='project'; the scope is the whole project.";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-load-failure-test-{Guid.NewGuid():N}");
    private readonly ProjectSessionManager _sessions = new(new ProjectLoader());
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(120));

    public void Dispose()
    {
        _cts.Dispose();
        _sessions.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    // --- The detail of NotFound ------------------------------------------------------------------

    /// <summary>The package is found by its manifest, and its symbols cannot be opened.</summary>
    [AlCompilerFact]
    public async Task GetFixes_DamagedPackage_NamesItInDetail()
    {
        var project = CopyFixture("DependencyConsumer");
        var package = await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));
        await StandardOutputGuardTests.DamageSymbolsAsync(package);

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        var line = Assert.Single(DetailLines(result, "NoDiagnosticAtPosition"));
        Assert.StartsWith("AL1023: ", line, StringComparison.Ordinal);
        Assert.Contains(PackageName, line, StringComparison.Ordinal);
    }

    /// <summary>The control for the test above: the same package intact, and a position without the diagnostic.</summary>
    [AlCompilerFact]
    public async Task GetFixes_IntactPackage_HasNoDetail()
    {
        var project = CopyFixture("DependencyConsumer");
        await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));

        AssertNoDetail(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition");
    }

    /// <summary>
    /// The compiler remembers the manifests of 100 packages. In a larger package cache it reads an invalid file again
    /// for every dependency, and reports it with a dependency that loads.
    /// </summary>
    [AlCompilerFact]
    public async Task GetFixes_InvalidFileOfAnotherAppInALargePackageCache_HasNoDetail()
    {
        var project = CopyFixture("DependencyConsumer");
        var packageCache = await CreateLargePackageCacheWithAnInvalidFileAsync(project);
        await BuildPackageAsync("Dependency", Path.Combine(packageCache, PackageName));

        // The control: the dependency loads, because the rule is found on a field of it.
        ToolResultAssert.Ok(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25));
        AssertNoDetail(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition");
    }

    /// <summary>The counterpart of the test above: the package of the dependency is listed, and only that one.</summary>
    [AlCompilerFact]
    public async Task GetFixes_DamagedPackageInALargePackageCache_NamesOnlyThatPackage()
    {
        var project = CopyFixture("DependencyConsumer");
        var packageCache = await CreateLargePackageCacheWithAnInvalidFileAsync(project);
        await StandardOutputGuardTests.DamageSymbolsAsync(
            await BuildPackageAsync("Dependency", Path.Combine(packageCache, PackageName)));

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        Assert.Contains(PackageName, Assert.Single(DetailLines(result, "NoDiagnosticAtPosition")), StringComparison.Ordinal);
    }

    /// <summary>The package cache changed, so the project is reloaded (F15) and the detail is about what is there now.</summary>
    [AlCompilerFact]
    public async Task GetFixes_DamagedPackageMovedAfterTheLoad_IsNotFoundAnyMore()
    {
        var project = CopyFixture("DependencyConsumer");
        var package = await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));
        await StandardOutputGuardTests.DamageSymbolsAsync(package);
        DetailLines(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25), "NoDiagnosticAtPosition");

        File.Move(package, package + ".moved");

        var after = DetailLines(
            await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25), "NoDiagnosticAtPosition");
        AssertNamesTheDependency(after);

        // An edit gives a new compilation, which reuses what the reload loaded.
        await File.AppendAllTextAsync(Path.Combine(project, "ConsumerMgt.al"), "\n// edited\n", _cts.Token);
        Assert.Equal(after, DetailLines(
            await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25), "NoDiagnosticAtPosition"));
    }

    /// <summary>
    /// The advice of the detail is to restart the server too, because a repair does not always show without it: not when
    /// the package has dependencies that the compiler did not get to know (the <c>Today_*</c> tests in
    /// <see cref="ProjectReloadTests"/>). This package has none.
    /// </summary>
    [AlCompilerFact]
    public async Task GetFixes_DamagedPackageRepairedAfterTheLoad_FindsTheFixWithoutARestart()
    {
        var project = CopyFixture("DependencyConsumer");
        var package = await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));
        var intact = await File.ReadAllBytesAsync(package, _cts.Token);
        await StandardOutputGuardTests.DamageSymbolsAsync(package);
        DetailLines(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25), "NoDiagnosticAtPosition");

        // The same length, so only the time stamp tells them apart.
        await File.WriteAllBytesAsync(package, intact, _cts.Token);

        ToolResultAssert.Ok(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25));
        AssertNoDetail(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition");
    }

    /// <summary>
    /// The compiler cannot be cancelled while it loads the references, and does not load them again for the next call.
    /// It prints when it cannot open the package, and that is the moment of the cancellation here.
    /// </summary>
    [AlCompilerFact]
    public async Task CancelledDuringTheLoadAndPackageMoved_IsStillNamed()
    {
        var project = CopyFixture("DependencyConsumer");
        var package = await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));
        await StandardOutputGuardTests.DamageSymbolsAsync(package);
        var session = await _sessions.GetOrLoadProjectAsync(project, _cts.Token);

        using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
        {
            using var _ = CallbackOnOutput.Install(cancelled.Cancel);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await session.GetCompilationAsync(cancelled.Token));
        }

        File.Move(package, package + ".moved");

        // Not a call of the tool, which would reload the project because its package cache has changed.
        var line = await DependencyLoadFailures.DescribeAsync(session, _cts.Token);
        Assert.StartsWith("AL1023: ", line, StringComparison.Ordinal);
        Assert.Contains(PackageName, line, StringComparison.Ordinal);
    }

    /// <summary>The compiler has the same AL1023 for a folder that it cannot list: the cause of the AL1022.</summary>
    [Fact]
    public async Task GetFixes_UnreadablePackageCache_NamesTheFolderAndTheDependency()
    {
        var project = CopyFixture("DependencyConsumer");
        var packageCache = CreateFolder("denied");
        SetPackageCachePaths(project, packageCache);
        using var _ = DenyListing(packageCache);

        var detail = DetailLines(
            await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25), "NoDiagnosticAtPosition");

        Assert.Contains($" {packageCache} ", Assert.Single(detail, l => l.StartsWith("AL1023: ", StringComparison.Ordinal)), StringComparison.Ordinal);
        AssertNamesTheDependency([.. detail.Where(l => !l.StartsWith("AL1023: ", StringComparison.Ordinal))]);
    }

    /// <summary>The counterpart of the test above: nothing is missing, because the other package cache is complete.</summary>
    [AlCompilerFact]
    public async Task GetFixes_UnreadablePackageCacheNextToACompleteOne_HasNoDetail()
    {
        var project = CopyFixture("DependencyConsumer");
        var packageCache = CreateFolder("denied");
        var complete = CreateFolder("complete");
        await BuildPackageAsync("Dependency", Path.Combine(complete, PackageName));
        SetPackageCachePaths(project, packageCache, complete);
        using var _ = DenyListing(packageCache);

        ToolResultAssert.Ok(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25));
        AssertNoDetail(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition");
    }

    [Fact]
    public async Task GetFixes_EmptyPackageFile_NamesTheDependencyInDetail()
    {
        var project = CreateProjectWithEmptyPackageFile();

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        AssertNamesTheDependency(DetailLines(result, "NoDiagnosticAtPosition"));
    }

    [Fact]
    public async Task ApplyFix_EmptyPackageFile_NamesTheDependencyInDetail()
    {
        var project = CreateProjectWithEmptyPackageFile();
        var file = Path.Combine(project, "ConsumerMgt.al");
        var before = await File.ReadAllTextAsync(file, _cts.Token);

        var result = await ApplyFixTool.ApplyFix(
            _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
            project, file, UseValidate, 8, 25, cancellationToken: _cts.Token);

        AssertNamesTheDependency(DetailLines(result, "NoDiagnosticAtPosition"));
        Assert.Equal(before, await File.ReadAllTextAsync(file, _cts.Token));
    }

    /// <summary>Zero occurrences is a success for <c>apply_fix_all</c>; the one here is on the project's own table.</summary>
    [Fact]
    public async Task ApplyFixAll_EmptyPackageFile_NamesTheDependencyInDetail()
    {
        var project = CreateProjectWithEmptyPackageFile();

        var result = await ApplyFixAllTool.ApplyFixAll(
            _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
            project, UseValidate, equivalenceKey: "no-such-key", cancellationToken: _cts.Token);

        AssertNamesTheDependency(DetailLines(result, "NoFixForEquivalenceKey"));
    }

    // --- The warning of apply_fix_all without occurrences ----------------------------------------

    /// <summary>
    /// The only occurrence is on a field of the dependency, so the compiler misses it without the package's symbols.
    /// Issue #135: the answer said "No occurrences" and nothing else.
    /// </summary>
    [AlCompilerFact]
    public async Task ApplyFixAll_DamagedPackageHidesTheOccurrence_WarnsAboutThePackage()
    {
        var project = CopyFixture("DependencyConsumer");
        KeepOnlyTheAssignmentToTheDependency(project);
        var intact = Path.Combine(CreateFolder("intact"), "DependencyConsumer");
        TestAnalyzers.CopyDirectory(project, intact);
        await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(intact), PackageName));
        await StandardOutputGuardTests.DamageSymbolsAsync(
            await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName)));

        // The control: there is an occurrence, and the intact package shows it. It has a workspace of its own,
        // because the projects in one workspace share the packages that were loaded (#123).
        using var otherSessions = new ProjectSessionManager(new ProjectLoader());
        var found = ToolResultAssert.Ok(await ApplyFixAllAsync(intact, UseValidate, dryRun: true, sessions: otherSessions));
        Assert.Equal(1, found.GetProperty("diagnosticsFound").GetInt32());
        Assert.Equal(JsonValueKind.Null, found.GetProperty("warning").ValueKind);

        var warning = WarningLines(await ApplyFixAllAsync(project, UseValidate));

        Assert.Equal(2, warning.Length);
        Assert.StartsWith(IncompleteCompilation, warning[0], StringComparison.Ordinal);
        Assert.StartsWith("AL1023: ", warning[1], StringComparison.Ordinal);
        Assert.Contains(PackageName, warning[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyFixAll_EmptyPackageFileAndNoOccurrences_WarnsAboutTheDependency(bool dryRun)
    {
        var project = CreateProjectWithEmptyPackageFile();

        var warning = WarningLines(await ApplyFixAllAsync(project, NoOccurrences, dryRun: dryRun));

        Assert.StartsWith(IncompleteCompilation, warning[0], StringComparison.Ordinal);
        AssertNamesTheDependency(warning[1..]);
    }

    [Fact]
    public async Task ApplyFixAll_NoOccurrencesAndIgnoredFilePath_HasBothWarnings()
    {
        var project = CreateProjectWithEmptyPackageFile();

        var warning = WarningLines(await ApplyFixAllAsync(
            project, NoOccurrences, filePath: Path.Combine(project, "ConsumerMgt.al")));

        Assert.Equal(3, warning.Length);
        Assert.Equal(IgnoredFilePath, warning[0]);
        Assert.StartsWith(IncompleteCompilation, warning[1], StringComparison.Ordinal);
        AssertNamesTheDependency(warning[2..]);
    }

    /// <summary>The control for the tests above: nothing is missing, so there is nothing to warn about.</summary>
    [AlCompilerFact]
    public async Task ApplyFixAll_IntactPackageAndNoOccurrences_HasNoWarning()
    {
        var project = CopyFixture("DependencyConsumer");
        await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName));

        Assert.Null(NoOccurrencesWarning(await ApplyFixAllAsync(project, NoOccurrences)));
    }

    // --- The warning of apply_fix_all with occurrences -------------------------------------------

    /// <summary>
    /// One of the two occurrences is on a field of the dependency, so the compiler misses it without the package's
    /// symbols. Issue #138: the answer had the other one and no warning, which reads as "all fixed".
    /// </summary>
    [AlCompilerFact]
    public async Task ApplyFixAll_DamagedPackageHidesOneOfTwoOccurrences_WarnsAboutThePackage()
    {
        var project = CopyFixture("DependencyConsumer");
        var intact = Path.Combine(CreateFolder("intact"), "DependencyConsumer");
        TestAnalyzers.CopyDirectory(project, intact);
        await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(intact), PackageName));
        await StandardOutputGuardTests.DamageSymbolsAsync(
            await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(project), PackageName)));

        // The control, in a workspace of its own (#123): both occurrences, and nothing to warn about.
        using var otherSessions = new ProjectSessionManager(new ProjectLoader());
        Assert.Null(CompletedWarning(
            await ApplyFixAllAsync(intact, UseValidate, sessions: otherSessions), diagnosticsFound: 2));

        var warning = CompletedWarning(await ApplyFixAllAsync(project, UseValidate), diagnosticsFound: 1)?.Split('\n');

        Assert.NotNull(warning);
        Assert.Equal(2, warning.Length);
        Assert.StartsWith(IncompleteCompilation, warning[0], StringComparison.Ordinal);
        Assert.StartsWith("AL1023: ", warning[1], StringComparison.Ordinal);
        Assert.Contains(PackageName, warning[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyFixAll_EmptyPackageFileAndAnOccurrence_WarnsAboutTheDependency(bool dryRun)
    {
        var project = CreateProjectWithEmptyPackageFile();

        var warning = CompletedWarning(
            await ApplyFixAllAsync(project, UseValidate, dryRun: dryRun), diagnosticsFound: 1, dryRun)?.Split('\n');

        Assert.NotNull(warning);
        Assert.StartsWith(IncompleteCompilation, warning[0], StringComparison.Ordinal);
        AssertNamesTheDependency(warning[1..]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyFixAll_OccurrenceAndIgnoredFilePath_HasBothWarnings(bool dryRun)
    {
        var project = CreateProjectWithEmptyPackageFile();

        var warning = CompletedWarning(
            await ApplyFixAllAsync(project, UseValidate, filePath: Path.Combine(project, "ConsumerTable.al"), dryRun: dryRun),
            diagnosticsFound: 1, dryRun)?.Split('\n');

        Assert.NotNull(warning);
        Assert.Equal(3, warning.Length);
        Assert.Equal(IgnoredFilePath, warning[0]);
        Assert.StartsWith(IncompleteCompilation, warning[1], StringComparison.Ordinal);
        AssertNamesTheDependency(warning[2..]);
    }

    // --- The failures of a loaded dependency -----------------------------------------------------

    /// <summary>
    /// The consumer compiles against the source of a loaded project, and so against the packages of that project. Its
    /// own package cache is complete here, and the other project has none. The consumer is called first and accepts an
    /// older version, because the two would share the package otherwise, or the lack of it (#123).
    /// </summary>
    [AlCompilerFact]
    public async Task ALoadedDependencyWithoutPackages_IsNamedInDetailAndWarning()
    {
        var dependency = CopyFixture("DependencyPropagator");
        await File.WriteAllTextAsync(Path.Combine(dependency, "PropagatorMgt.al"), """
            codeunit 50300 "Propagator Mgt."
            {
                procedure Use(DependencyTable: Record "Dependency Table")
                begin
                end;
            }
            """, _cts.Token);
        var consumer = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumer, "dependencies", $"[{DependencyOnFixture(6, "Dependency", "0.9.0.0")}, {DependencyOnFixture(12, "DependencyPropagator")}]");
        await BuildPackageAsync("Dependency", Path.Combine(CreatePackageCache(consumer), PackageName));
        await File.WriteAllTextAsync(Path.Combine(consumer, "Caller.al"), """
            codeunit 50102 Caller
            {
                procedure Call()
                var
                    DependencyTable: Record "Dependency Table";
                    PropagatorMgt: Codeunit "Propagator Mgt.";
                begin
                    PropagatorMgt.Use(DependencyTable);
                end;
            }
            """, _cts.Token);
        var session = await _sessions.GetOrLoadProjectAsync(consumer, _cts.Token);
        await session.GetCompilationAsync(_cts.Token);
        await _sessions.GetOrLoadProjectAsync(dependency, _cts.Token);
        var line = $"AL1021: The package cache path has not been specified. (in DependencyPropagator, {dependency})";

        // The control: the consumer has an error because of it, and no load failure of its own.
        var compilation = await session.GetCompilationAsync(_cts.Token);
        Assert.Equal(["AL0133"], compilation.GetDiagnostics(_cts.Token).Select(d => d.Id));

        Assert.Equal(
            [line], DetailLines(await GetFixesAsync(consumer, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition"));
        Assert.Equal(
            "Packages of dependencies could not be loaded, so the compilation is incomplete and occurrences of " +
            $"{NoOccurrences} can be missing; fix the package cache and restart the server.\n{line}",
            NoOccurrencesWarning(await ApplyFixAllAsync(consumer, NoOccurrences)));

        // The other project has the same failure as its own.
        Assert.Equal(
            ["AL1021: The package cache path has not been specified."],
            DetailLines(await GetFixesAsync(dependency, "PropagatorMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition"));
    }

    /// <summary>The project's own failures come first, and those of a project further down the chain count too.</summary>
    [Fact]
    public async Task AnIndirectDependencyWithoutPackages_IsNamedAfterTheProjectsOwnFailures()
    {
        var bottom = CopyFixture("DependencyPropagator");
        var middle = CopyFixture("InternalsProvider");
        TestAnalyzers.SetAppJson(middle, "dependencies", $"[{DependencyOnFixture(12, "DependencyPropagator")}]");
        var consumer = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumer, "dependencies", $"[{DependencyOnFixture(6, "Dependency")}, {DependencyOnFixture(9, "InternalsProvider")}]");
        CreatePackageCache(consumer);
        foreach (var project in new[] { consumer, bottom, middle })
            await _sessions.GetOrLoadProjectAsync(project, _cts.Token);

        var detail = DetailLines(await GetFixesAsync(consumer, "ConsumerMgt.al", UseValidate, 1, 1), "NoDiagnosticAtPosition");

        AssertNamesTheDependency(detail[..1]);
        Assert.Equal([$"AL1021: The package cache path has not been specified. (in DependencyPropagator, {bottom})"], detail[1..]);
    }

    // --- Which failures are listed ---------------------------------------------------------------

    /// <summary>The compiler reports a missing package cache once per dependency, without naming one.</summary>
    [Fact]
    public async Task Detail_ListsTheSameFailureOnce()
    {
        var project = CopyFixture("DependencyConsumer");
        SetDependencies(project, 3);

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        Assert.StartsWith("AL1021: ", Assert.Single(DetailLines(result, "NoDiagnosticAtPosition")), StringComparison.Ordinal);
    }

    /// <summary>
    /// The compiler reports removed package caches once per dependency too, and names them. With more than one folder
    /// those errors have the same text without being equal.
    /// </summary>
    [Fact]
    public async Task Detail_ListsTheSameFailureOnce_ForRemovedPackageCaches()
    {
        var project = CopyFixture("DependencyConsumer");
        SetDependencies(project, 7);
        var packageCaches = new[] { CreateFolder("first"), CreateFolder("second") };
        SetPackageCachePaths(project, packageCaches);
        _ = await _sessions.GetOrLoadProjectAsync(project, _cts.Token);
        Assert.All(packageCaches, Directory.Delete);

        var result = await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25);

        var line = Assert.Single(DetailLines(result, "NoDiagnosticAtPosition"));
        Assert.StartsWith("AL1045: ", line, StringComparison.Ordinal);
        Assert.All(packageCaches, folder => Assert.Contains(folder, line, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(5, 5, "AL1022: ")]
    [InlineData(7, 6, "(2 more)")]
    public async Task Detail_ListsAtMostFiveFailuresAndCountsTheRest(int dependencies, int lines, string lastLine)
    {
        var project = CopyFixture("DependencyConsumer");
        SetDependencies(project, dependencies);
        CreatePackageCache(project);

        var detail = DetailLines(await GetFixesAsync(project, "ConsumerMgt.al", UseValidate, 8, 25), "NoDiagnosticAtPosition");

        Assert.Equal(lines, detail.Length);
        Assert.All(detail[..5], line => Assert.StartsWith("AL1022: ", line, StringComparison.Ordinal));
        Assert.StartsWith(lastLine, detail[^1], StringComparison.Ordinal);
    }

    /// <summary>A suppressed rule has nothing to fix, whatever the compilation lacks.</summary>
    [Theory]
    [InlineData("FixAllRulesetProject", "PageA.al", 11, "SuppressedByRuleset")]
    [InlineData("PragmaProject", "PageWithPragma.al", 12, "SuppressedByPragma")]
    public async Task SuppressedRule_HasNoDetail(string fixture, string file, int line, string reason)
    {
        var project = CopyFixture(fixture);
        SetDependencies(project, 1);

        AssertNoDetail(await GetFixesAsync(project, file, "LC0020", line, 17), reason);
    }

    /// <summary>The package cache has nothing to do with these answers, and they come before any compilation.</summary>
    [Theory]
    [InlineData("ConsumerMgt.al", "ZZ9999", "NoFixProvider")]
    [InlineData("Nope.al", UseValidate, "FileNotInProject")]
    public async Task ReasonFoundWithoutTheCompilation_HasNoDetail(string file, string diagnosticId, string reason)
    {
        var project = CreateProjectWithEmptyPackageFile();

        AssertNoDetail(await GetFixesAsync(project, file, diagnosticId, 8, 25), reason);
        AssertNoDetail(
            await ApplyFixAllTool.ApplyFixAll(
                _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
                project, diagnosticId, "document", Path.Combine(project, file), cancellationToken: _cts.Token),
            reason);
    }

    /// <summary>
    /// Every reason, including the ones that the real analyzers cannot produce. A new reason fails the first
    /// assertion: decide whether missing symbols can explain it, and add it to one of the lists.
    /// </summary>
    [Fact]
    public async Task Detail_IsOnlyForAReasonThatDependsOnTheSymbols()
    {
        FixNotFoundReason[] withDetail =
        [
            FixNotFoundReason.NoDiagnosticAtPosition, FixNotFoundReason.NoFixForDiagnostic,
            FixNotFoundReason.NoFixForEquivalenceKey, FixNotFoundReason.UnsupportedFix,
        ];
        FixNotFoundReason[] withoutDetail =
        [
            FixNotFoundReason.NoFixProvider, FixNotFoundReason.FileNotInProject, FixNotFoundReason.NoAnalyzerForRule,
            FixNotFoundReason.SuppressedByRuleset, FixNotFoundReason.SuppressedByPragma,
        ];
        Assert.Equal(Enum.GetValues<FixNotFoundReason>(), withDetail.Concat(withoutDetail).Order());
        var session = await _sessions.GetOrLoadProjectAsync(CreateProjectWithEmptyPackageFile(), _cts.Token);

        var described = new List<FixNotFoundReason>();
        foreach (var reason in Enum.GetValues<FixNotFoundReason>())
        {
            if (await DependencyLoadFailures.DescribeAsync(session, reason, _cts.Token) is not null)
                described.Add(reason);
        }

        Assert.Equal(withDetail, described);
    }

    [Fact]
    public async Task ProjectWithoutLoadFailures_HasNoDetail()
    {
        var project = CopyFixture("AppJsonOptionsProject");

        AssertNoDetail(await GetFixesAsync(project, "Features.al", "LC0020", 1, 1), "NoDiagnosticAtPosition");
    }

    // --- The log ---------------------------------------------------------------------------------

    /// <summary>Two calls on the project with the failure and one on a project without, in one run of the tool.</summary>
    [AlMcpFact]
    public async Task BuiltTool_LogsTheFailuresOnceForTheLoad()
    {
        var project = CreateProjectWithEmptyPackageFile();
        var complete = CopyFixture("AppJsonOptionsProject");

        var run = await BuiltTool.RunAsync(AlMcpFixture.BcToolsPath!,
            [Request(project, "ConsumerMgt.al"), Request(project, "ConsumerMgt.al"), Request(complete, "Features.al")]);

        var warning = Assert.Single(
            run.StandardError.Split('\n', StringSplitOptions.TrimEntries),
            line => line.Contains("could not be loaded", StringComparison.Ordinal));
        Assert.StartsWith($"Warning: {Path.Combine(project, "app.json")}: ", warning, StringComparison.Ordinal);
        AssertNamesTheDependency([warning[warning.IndexOf("AL1022", StringComparison.Ordinal)..]]);

        static (string Method, object Params) Request(string project, string file) => ("tools/call", new
        {
            name = "get_fixes",
            arguments = new
            {
                projectPath = project,
                filePath = Path.Combine(project, file),
                diagnosticId = "LC0020",
                line = 1,
                column = 1,
            },
        });
    }

    // --- Plumbing --------------------------------------------------------------------------------

    private static string[] DetailLines(CallToolResult result, string reason)
    {
        var root = ToolResultAssert.Error(result, "NotFound", reason);
        Assert.True(root.TryGetProperty("detail", out var detail), $"No detail: {root}");
        return detail.GetString()!.Split('\n');
    }

    private static void AssertNoDetail(CallToolResult result, string reason) =>
        Assert.False(ToolResultAssert.Error(result, "NotFound", reason).TryGetProperty("detail", out _));

    private static void AssertNamesTheDependency(string[] lines)
    {
        var line = Assert.Single(lines);
        Assert.StartsWith("AL1022: ", line, StringComparison.Ordinal);
        Assert.Contains("'Dependency'", line, StringComparison.Ordinal);
    }

    /// <summary>Asserts that the result is the success for zero occurrences, and returns its <c>warning</c>.</summary>
    private static string? NoOccurrencesWarning(CallToolResult result)
    {
        var root = ToolResultAssert.Ok(result);
        Assert.False(root.GetProperty("applied").GetBoolean());
        Assert.Equal(0, root.GetProperty("diagnosticsFound").GetInt32());
        return root.GetProperty("warning").GetString();
    }

    /// <summary>Asserts that the result is the success for a computed fix-all, and returns its <c>warning</c>.</summary>
    private static string? CompletedWarning(CallToolResult result, int diagnosticsFound, bool dryRun = false)
    {
        var root = ToolResultAssert.Ok(result);
        Assert.Equal(!dryRun, root.GetProperty("applied").GetBoolean());
        Assert.Equal(diagnosticsFound, root.GetProperty("diagnosticsFound").GetInt32());
        Assert.Single(root.GetProperty("filesChanged").EnumerateArray());
        return root.GetProperty("warning").GetString();
    }

    private static string[] WarningLines(CallToolResult result)
    {
        var warning = NoOccurrencesWarning(result);
        Assert.True(warning is not null, $"No warning: {ToolResultAssert.Text(result)}");
        return warning.Split('\n');
    }

    private async Task<CallToolResult> ApplyFixAllAsync(
        string project, string diagnosticId, string? filePath = null, bool dryRun = false,
        ProjectSessionManager? sessions = null) =>
        await ApplyFixAllTool.ApplyFixAll(
            sessions ?? _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver, new GuardedFileWriter(),
            project, diagnosticId, filePath: filePath, dryRun: dryRun, cancellationToken: _cts.Token);

    private async Task<CallToolResult> GetFixesAsync(string project, string file, string diagnosticId, int line, int column) =>
        await GetFixesTool.GetFixes(
            _sessions, new CodeFixRunner(), TestAnalyzers.CreateAnalyzerResolver().Resolver,
            project, Path.Combine(project, file), diagnosticId, line, column, cancellationToken: _cts.Token);

    private async Task<string> BuildPackageAsync(string fixture, string package)
    {
        Assert.Empty(await AlCompiler.CompileAsync(TestAnalyzers.GetFixturePath(fixture), package, ct: _cts.Token));
        return package;
    }

    /// <summary>More packages than the compiler remembers, none of them a dependency, and one file that is no package.</summary>
    private async Task<string> CreateLargePackageCacheWithAnInvalidFileAsync(string project)
    {
        var packageCache = CreatePackageCache(project);
        var other = await BuildPackageAsync("InternalsProvider", Path.Combine(packageCache, "Other_0.app"));
        for (var i = 1; i < 110; i++)
            File.Copy(other, Path.Combine(packageCache, $"Other_{i}.app"));
        await File.WriteAllBytesAsync(Path.Combine(packageCache, "Zz_Unrelated_1.0.0.0.app"), [], _cts.Token);
        return packageCache;
    }

    private string CreateProjectWithEmptyPackageFile()
    {
        var project = CopyFixture("DependencyConsumer");
        File.WriteAllBytes(Path.Combine(CreatePackageCache(project), PackageName), []);
        return project;
    }

    private string CopyFixture(string name)
    {
        var destination = Path.Combine(_root, Guid.NewGuid().ToString("N"), name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), destination);
        TestAnalyzers.WriteAnalyzerSettings(destination);
        return destination;
    }

    private static void KeepOnlyTheAssignmentToTheDependency(string project) =>
        File.WriteAllText(Path.Combine(project, "ConsumerMgt.al"), """
            codeunit 50101 "Consumer Mgt."
            {
                procedure AssignFieldOfDependency()
                var
                    DependencyTable: Record "Dependency Table";
                    DependencyMgt: Codeunit "Dependency Mgt.";
                begin
                    DependencyTable.Description := DependencyMgt.GetDescription();
                end;
            }
            """);

    private static string CreatePackageCache(string project) =>
        Directory.CreateDirectory(Path.Combine(project, ".alpackages")).FullName;

    private string CreateFolder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private static void SetPackageCachePaths(string project, params string[] paths)
    {
        var file = Path.Combine(project, ".vscode", "settings.json");
        var settings = JsonNode.Parse(File.ReadAllText(file))!;
        settings["al.packageCachePath"] = JsonSerializer.SerializeToNode(paths);
        File.WriteAllText(file, settings.ToJsonString());
    }

    /// <summary>Takes away the right to list <paramref name="folder"/> until the result is disposed.</summary>
    private static Undo DenyListing(string folder)
    {
        Undo undo;
        if (OperatingSystem.IsWindows())
        {
            using var user = WindowsIdentity.GetCurrent();
            var deny = new FileSystemAccessRule(user.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var directory = new DirectoryInfo(folder);
            var security = directory.GetAccessControl();
            security.AddAccessRule(deny);
            directory.SetAccessControl(security);
            undo = new Undo(() =>
            {
                if (!OperatingSystem.IsWindows())
                    return;
                security.RemoveAccessRule(deny);
                directory.SetAccessControl(security);
            });
        }
        else
        {
            var mode = File.GetUnixFileMode(folder);
            File.SetUnixFileMode(folder, UnixFileMode.None);
            undo = new Undo(() =>
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(folder, mode);
            });
        }

        // The control, which fails for root on Linux and macOS. The caller has nothing to dispose then.
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(folder));
        }
        catch
        {
            undo.Dispose();
            throw;
        }

        return undo;
    }

    /// <summary>
    /// Runs a callback when something is written to <see cref="Console.Out"/> in the async flow that installed it, and
    /// passes everything on. Other tests run at the same time, and their output must not trigger it.
    /// </summary>
    private sealed class CallbackOnOutput(TextWriter inner) : TextWriter
    {
        private static readonly AsyncLocal<Action?> _callback = new();

        public override Encoding Encoding => inner.Encoding;

        public static Undo Install(Action callback)
        {
            var original = Console.Out;
            _callback.Value = callback;
            Console.SetOut(new CallbackOnOutput(original));
            return new Undo(() =>
            {
                Console.SetOut(original);
                _callback.Value = null;
            });
        }

        public override void Write(char value)
        {
            inner.Write(value);
            _callback.Value?.Invoke();
        }

        public override void Write(char[] buffer, int index, int count)
        {
            inner.Write(buffer, index, count);
            _callback.Value?.Invoke();
        }

        public override void Flush() => inner.Flush();
    }

    private sealed class Undo(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private static string DependencyOnFixture(int id, string name, string version = "1.0.0.0") =>
        $$"""{ "id": "00000000-0000-0000-0000-{{id:D12}}", "name": "{{name}}", "publisher": "ALCops", "version": "{{version}}" }""";

    private static void SetDependencies(string project, int count) =>
        TestAnalyzers.SetAppJson(project, "dependencies", "[" + string.Join(",", Enumerable.Range(1, count).Select(i =>
            $$"""{ "id": "{{Guid.NewGuid()}}", "name": "Missing {{i}}", "publisher": "ALCops", "version": "1.0.0.0" }""")) + "]");
}
