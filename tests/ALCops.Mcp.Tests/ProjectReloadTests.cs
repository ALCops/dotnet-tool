using System.Text.Json;
using System.Text.Json.Nodes;
using ALCops.Engine.Models;
using ALCops.Engine.Services;
using ALCops.Mcp.Tests.Spikes;
using ALCops.Mcp.Tools;
using Microsoft.Dynamics.Nav.CodeAnalysis.Workspaces;
using ModelContextProtocol.Protocol;
using Xunit;
using ProjectLoader = ALCops.Engine.Services.ProjectLoader;

namespace ALCops.Mcp.Tests;

/// <summary>
/// A loaded project follows its app.json, its package cache and its config without a restart (F15, #117), and a
/// project of which none of these changed keeps its state. Two edits of one file in a test have to differ in length: the
/// time stamp alone does not tell writes apart that are some milliseconds apart.
/// </summary>
public sealed class ProjectReloadTests : IDisposable
{
    private const string DependencyId = "00000000-0000-0000-0000-000000000006";
    private const string PropagatorId = "00000000-0000-0000-0000-000000000012";

    /// <summary>Reported in <c>FixAllProject</c> and <c>FixAllRulesetProject</c>, <c>PageA.al</c> line 11 column 17.</summary>
    private const string PageRule = "LC0020";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-reload-test-{Guid.NewGuid():N}");
    private readonly ProjectSessionManager _sessions = new(new ProjectLoader());

    /// <summary>One for all calls of a test, as in the server: it keeps what it read.</summary>
    private readonly ProjectAnalyzerResolver _analyzers = TestAnalyzers.CreateAnalyzerResolver().Resolver;

    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(120));

    public void Dispose()
    {
        _cts.Dispose();
        _sessions.Dispose();
        TestAnalyzers.TryDeleteDirectory(_root);
    }

    // --- app.json --------------------------------------------------------------------------------

    [Fact]
    public async Task SuppressWarningsAddedToAppJson_TheNextCallFindsNothing()
    {
        var project = CopyFixture("FixAllProject", withAnalyzers: true);
        AssertFound(await GetFixesAsync(project));

        TestAnalyzers.SetAppJson(project, "suppressWarnings", $"[\"{PageRule}\"]");

        ToolResultAssert.Error(await GetFixesAsync(project), "NotFound", "NoDiagnosticAtPosition");
    }

    /// <summary>
    /// The project and its documents keep their ids, so a call that is running on the old state still finds its files.
    /// The parse options are new too: the files are parsed again without being read again.
    /// </summary>
    [Fact]
    public async Task AChangedAppJson_ReloadsTheProjectInPlace()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var session = await LoadAsync(project);
        var (id, documents, old) = (session.ProjectId, session.FilePathToDocumentId, session.GetProject());
        Assert.Equal([ImplicitWith, ObsoleteCall], await DiagnosticsAsync(session));

        TestAnalyzers.SetAppJson(project, "preprocessorSymbols", "[\"SPIKE_SYMBOL\"]");
        TestAnalyzers.SetAppJson(project, "name", "\"Renamed\"");

        Assert.Same(session, await LoadAsync(project));
        Assert.Equal(id, session.ProjectId);
        Assert.Equal(documents, session.FilePathToDocumentId);
        Assert.Equal("Renamed", session.GetProject().Name);
        Assert.Equal([session.ProjectId], session.Workspace.CurrentSolution.ProjectIds);
        Assert.Equal(
            [ImplicitWith, new("PreprocessorSymbols.al", 8, 26, "warning", "AL0432"), ObsoleteCall],
            await DiagnosticsAsync(session));
        Assert.Equal("AppJsonOptions", old.Name);
        Assert.Equal(old.DocumentIds.ToHashSet(), session.GetProject().DocumentIds.ToHashSet());
    }

    [Fact]
    public async Task AReload_KeepsTheEditsOfTheAlFilesAndTakesNewOnes()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var session = await LoadAsync(project);
        await File.WriteAllTextAsync(Path.Combine(project, "Features.al"), "codeunit 50105 \"Edited\" { }", _cts.Token);
        await LoadAsync(project);

        TestAnalyzers.SetAppJson(project, "version", "\"2.0.0.0\"");
        File.Delete(Path.Combine(project, "SuppressWarnings.al"));
        await File.WriteAllTextAsync(Path.Combine(project, "Added.al"), "codeunit 50106 \"Added\" { }", _cts.Token);
        await LoadAsync(project);

        Assert.Empty(await DiagnosticsAsync(session));
        Assert.Contains("Edited", await TextAsync(session, "Features.al"), StringComparison.Ordinal);
        Assert.Contains("Added", await TextAsync(session, "Added.al"), StringComparison.Ordinal);
        Assert.Equal(ProjectLoader.EnumerateAlFiles(project).Length, session.GetProject().DocumentIds.Count);
    }

    /// <summary>
    /// Saved halfway: the compiler's reader never returns from such a text. The call fails, as the first load does,
    /// and the next one after the save is complete has the new app.json.
    /// </summary>
    [Fact]
    public async Task ATruncatedAppJson_FailsTheCallAndTheProjectRecovers()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        var appJson = Path.Combine(project, "app.json");
        var original = await File.ReadAllTextAsync(appJson, _cts.Token);
        await File.WriteAllTextAsync(appJson, "{ \"name\": ", _cts.Token);

        for (var call = 0; call < 2; call++)
        {
            var failure = await Assert.ThrowsAsync<JsonException>(
                () => Task.Run(() => LoadAsync(project)).WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Contains(appJson, failure.Message, StringComparison.Ordinal);
        }

        Assert.Same(solution, session.Workspace.CurrentSolution);
        await File.WriteAllTextAsync(
            appJson, original.Replace("\"AppJsonOptions\"", "\"Complete\"", StringComparison.Ordinal), _cts.Token);
        await LoadAsync(project);
        Assert.Equal("Complete", session.GetProject().Name);
    }

    /// <summary>
    /// Locked while an editor saves it. The time stamp does not change when the lock goes, so the change must not count
    /// as seen before the file could be read.
    /// </summary>
    [Fact]
    public async Task ALockedAppJson_IsReadByTheNextCallAfterTheLock()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var session = await LoadAsync(project);
        TestAnalyzers.SetAppJson(project, "name", "\"Renamed\"");

        using (new FileStream(Path.Combine(project, "app.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Same(session, await LoadAsync(project));
        Assert.Equal("AppJsonOptions", session.GetProject().Name);

        await LoadAsync(project);
        Assert.Equal("Renamed", session.GetProject().Name);
    }

    /// <summary>The caller asked for another project, which compiles against what was loaded.</summary>
    [Fact]
    public async Task ATruncatedAppJsonOfADependency_DoesNotFailTheConsumer()
    {
        var dependency = CopyFixture("Dependency");
        var consumer = CopyFixture("DependencyConsumer");
        await LoadAsync(dependency);
        await LoadAsync(consumer);
        await File.WriteAllTextAsync(Path.Combine(dependency, "app.json"), "{ \"name\": ", _cts.Token);

        var session = await Task.Run(() => LoadAsync(consumer)).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(await DiagnosticsAsync(session));
    }

    // --- Directory.App.Props.json ------------------------------------------------------------------

    /// <summary>The compiler fills its variables in app.json. It uses the first one from the project folder upward.</summary>
    [Fact]
    public async Task AChangedPropsFile_AppliesToTheNextCall()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var above = Path.Combine(Path.GetDirectoryName(project)!, PropsFile);
        TestAnalyzers.SetAppJson(project, "version", "\"$(AppVersion)\"");
        await WritePropsAsync(above, "1.0.0.0");
        var session = await LoadAsync(project);
        Assert.Equal("1.0.0.0", VersionOf(session));

        await WritePropsAsync(above, "1.10.0.0");
        await LoadAsync(project);
        Assert.Equal("1.10.0.0", VersionOf(session));

        await WritePropsAsync(Path.Combine(project, PropsFile), "2.0.0.0");
        await LoadAsync(project);
        Assert.Equal("2.0.0.0", VersionOf(session));

        File.Delete(Path.Combine(project, PropsFile));
        await LoadAsync(project);
        Assert.Equal("1.10.0.0", VersionOf(session));
    }

    /// <summary>The compiler reports such a file and goes on without the variables.</summary>
    [Theory]
    [InlineData("{ \"variables\": { \"AppVersion\": ")]
    [InlineData("{ \"variables\": [] }")]
    public async Task AnUnusablePropsFile_FailsTheCallAndTheProjectRecovers(string content)
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var props = Path.Combine(Path.GetDirectoryName(project)!, PropsFile);
        TestAnalyzers.SetAppJson(project, "version", "\"$(AppVersion)\"");
        await WritePropsAsync(props, "1.0.0.0");
        var session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        await File.WriteAllTextAsync(props, content, _cts.Token);

        for (var call = 0; call < 2; call++)
        {
            var failure = await Assert.ThrowsAsync<JsonException>(() => LoadAsync(project));
            Assert.Contains(props, failure.Message, StringComparison.Ordinal);
        }

        Assert.Same(solution, session.Workspace.CurrentSolution);
        await WritePropsAsync(props, "1.10.0.0");
        await LoadAsync(project);
        Assert.Equal("1.10.0.0", VersionOf(session));
    }

    /// <summary>Also when it is a new one, which must not make the one above disappear.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALockedPropsFile_LeavesTheProjectUntilTheLockIsGone(bool isNew)
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var above = Path.Combine(Path.GetDirectoryName(project)!, PropsFile);
        TestAnalyzers.SetAppJson(project, "version", "\"$(AppVersion)\"");
        await WritePropsAsync(above, "1.0.0.0");
        var session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        var changed = isNew ? Path.Combine(project, PropsFile) : above;
        await WritePropsAsync(changed, "1.10.0.0");

        using (Lock(changed))
            Assert.Same(solution, (await LoadAsync(project)).Workspace.CurrentSolution);

        await LoadAsync(project);
        Assert.Equal("1.10.0.0", VersionOf(session));
    }

    /// <summary>
    /// The compiler stops at the first file that exists and goes on without variables when it cannot read it. So do
    /// the calls that follow while the file is locked.
    /// </summary>
    [Fact]
    public async Task APropsFileLockedInTheFirstLoad_IsNotReplacedByTheOneAbove()
    {
        var (project, nearest) = await CopyWithTwoPropsFilesAsync();

        using var locked = Lock(nearest);
        var session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        Assert.Null(session.GetProject().ProjectDefinition!.Version);

        Assert.Same(solution, (await LoadAsync(project)).Workspace.CurrentSolution);
    }

    [Theory]
    [InlineData(false, "2.0.0.0")]
    [InlineData(true, "1.0.0.0")]
    public async Task APropsFileLockedInTheFirstLoad_IsFollowedAfterTheLock(bool isDeleted, string expected)
    {
        var (project, nearest) = await CopyWithTwoPropsFilesAsync();
        ProjectSession session;
        using (Lock(nearest))
            session = await LoadAsync(project);

        if (isDeleted)
            File.Delete(nearest);

        await LoadAsync(project);
        Assert.Equal(expected, VersionOf(session));
    }

    /// <summary>It was not usable in the first load either, so the reload takes nothing away.</summary>
    [Fact]
    public async Task APropsFileLockedInTheFirstLoadAndThenHalfSaved_FailsNothing()
    {
        var (project, nearest) = await CopyWithTwoPropsFilesAsync();
        ProjectSession session;
        using (Lock(nearest))
            session = await LoadAsync(project);

        await File.WriteAllTextAsync(nearest, "{ \"variables\": ", _cts.Token);
        TestAnalyzers.SetAppJson(project, "name", "\"Renamed\"");

        await LoadAsync(project);
        Assert.Equal("Renamed", session.GetProject().Name);
    }

    /// <summary>
    /// The locked file was never read, because the deleted one below it was used, so there is no text to go on with. The
    /// compiler stops at it and goes on without variables. A reload fails instead, as for a half-saved one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APropsFileLockedWhenTheOneBelowIsDeleted_FailsTheCallAndIsNotReplacedByTheOneAbove(bool hasOneAbove)
    {
        var (project, nearest) = await CopyWithTwoPropsFilesAsync();
        var parent = Path.Combine(Path.GetDirectoryName(project)!, PropsFile);
        if (hasOneAbove)
            await WritePropsAsync(Path.Combine(_root, PropsFile), "0.1.0.0");
        var session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        File.Delete(nearest);

        using (Lock(parent))
        {
            for (var call = 0; call < 2; call++)
            {
                var failure = await Assert.ThrowsAsync<JsonException>(() => LoadAsync(project));
                Assert.Equal($"{parent} cannot be used: it cannot be read", failure.Message);
            }
        }

        Assert.Same(solution, session.Workspace.CurrentSolution);
        Assert.Equal("2.0.0.0", VersionOf(session));
    }

    [Fact]
    public async Task APropsFileLockedWhenTheOneBelowIsDeleted_IsUsedByTheNextCallAfterTheLock()
    {
        var (project, nearest) = await CopyWithTwoPropsFilesAsync();
        await WritePropsAsync(Path.Combine(_root, PropsFile), "0.1.0.0");
        var session = await LoadAsync(project);
        File.Delete(nearest);
        using (Lock(Path.Combine(Path.GetDirectoryName(project)!, PropsFile)))
            await Assert.ThrowsAsync<JsonException>(() => LoadAsync(project));

        await LoadAsync(project);
        Assert.Equal("1.0.0.0", VersionOf(session));
    }

    /// <summary>
    /// The project folder had no file in the first load. Its new one takes the place of the one that was used, which is
    /// gone, so there is no text to go on with. The lookup stops there and does not go on to the next one above.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APropsFileMovedDownAndLocked_FailsTheCallAndIsNotReplacedByTheOneAbove(bool hasOneAbove)
    {
        var (project, parent, nearest) = await CopyWithAPropsFileInTheParentAsync();
        if (hasOneAbove)
            await WritePropsAsync(Path.Combine(_root, PropsFile), "0.1.0.0");
        var session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        File.Move(parent, nearest);

        using (Lock(nearest))
        {
            for (var call = 0; call < 2; call++)
            {
                var failure = await Assert.ThrowsAsync<JsonException>(() => LoadAsync(project));
                Assert.Equal($"{nearest} cannot be used: it cannot be read", failure.Message);
            }
        }

        Assert.Same(solution, session.Workspace.CurrentSolution);
        Assert.Equal("1.0.0.0", VersionOf(session));
    }

    [Fact]
    public async Task APropsFileMovedDownAndLocked_IsUsedByTheNextCallAfterTheLock()
    {
        var (project, parent, nearest) = await CopyWithAPropsFileInTheParentAsync();
        await WritePropsAsync(Path.Combine(_root, PropsFile), "0.1.0.0");
        var session = await LoadAsync(project);
        File.Delete(parent);
        await WritePropsAsync(nearest, "2.0.0.0");
        using (Lock(nearest))
            await Assert.ThrowsAsync<JsonException>(() => LoadAsync(project));

        await LoadAsync(project);
        Assert.Equal("2.0.0.0", VersionOf(session));
    }

    /// <summary>
    /// No file was used before, and nothing else changed, so no call fails. The new one above it is not used.
    /// </summary>
    [Fact]
    public async Task APropsFileThatAppearsLockedTogetherWithOneAbove_LeavesTheProjectUntilTheLockIsGone()
    {
        var (project, parent, nearest) = await CopyWithAPropsFileInTheParentAsync();
        File.Delete(parent);
        var session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        await WritePropsAsync(parent, "1.0.0.0");
        await WritePropsAsync(nearest, "2.0.0.0");

        using (Lock(nearest))
        {
            for (var call = 0; call < 2; call++)
                Assert.Same(solution, (await LoadAsync(project)).Workspace.CurrentSolution);
        }

        await LoadAsync(project);
        Assert.Equal("2.0.0.0", VersionOf(session));
    }

    /// <summary>
    /// The file above was locked in the first load, so it was never used and is none to go on with. The lookup stops at the
    /// new locked one, as the compiler's does. No call fails: the project had no variables before either.
    /// </summary>
    [Fact]
    public async Task APropsFileThatAppearsLockedBelowOneLockedInTheFirstLoad_IsNotReplacedByTheOneAbove()
    {
        var (project, parent, nearest) = await CopyWithAPropsFileInTheParentAsync();
        ProjectSession session;
        using (Lock(parent))
            session = await LoadAsync(project);
        var solution = session.Workspace.CurrentSolution;
        await WritePropsAsync(nearest, "2.0.0.0");

        using (Lock(nearest))
        {
            for (var call = 0; call < 2; call++)
                Assert.Same(solution, (await LoadAsync(project)).Workspace.CurrentSolution);
            Assert.Null(session.GetProject().ProjectDefinition!.Version);

            TestAnalyzers.SetAppJson(project, "name", "\"Renamed\"");
            await LoadAsync(project);
            Assert.Equal("Renamed", session.GetProject().Name);
            Assert.Null(session.GetProject().ProjectDefinition!.Version);
        }
    }

    [Fact]
    public async Task APropsFileThatAppearsLockedBelowOneLockedInTheFirstLoad_IsUsedByTheNextCallAfterTheLock()
    {
        var (project, parent, nearest) = await CopyWithAPropsFileInTheParentAsync();
        ProjectSession session;
        using (Lock(parent))
            session = await LoadAsync(project);
        await WritePropsAsync(nearest, "2.0.0.0");
        using (Lock(nearest))
        {
            await LoadAsync(project);
            Assert.Null(session.GetProject().ProjectDefinition!.Version);
        }

        await LoadAsync(project);
        Assert.Equal("2.0.0.0", VersionOf(session));
    }

    /// <summary>No props file was usable since the first load, so the reload takes nothing away.</summary>
    [Fact]
    public async Task APropsFileLockedInTheFirstLoadAndMovedDownLockedAndThenHalfSaved_FailsNothing()
    {
        var (project, parent, nearest) = await CopyWithAPropsFileInTheParentAsync();
        ProjectSession session;
        using (Lock(parent))
            session = await LoadAsync(project);
        File.Move(parent, nearest);
        using (Lock(nearest))
            await LoadAsync(project);

        await File.WriteAllTextAsync(nearest, "{ \"variables\": ", _cts.Token);
        TestAnalyzers.SetAppJson(project, "name", "\"Renamed\"");

        await LoadAsync(project);
        Assert.Equal("Renamed", session.GetProject().Name);
    }

    // --- The references between loaded projects --------------------------------------------------

    /// <summary>
    /// The consumer's app.json does not change. Its references follow the version of the loaded dependency, and the call
    /// is for the consumer alone.
    /// </summary>
    [Fact]
    public async Task AChangedVersionOfALoadedDependency_MovesTheConsumerBetweenSourceAndPackage()
    {
        var dependencyPath = CopyFixture("Dependency");
        var consumerPath = CopyFixture("DependencyConsumer");
        var consumer = await LoadAsync(consumerPath);
        var dependency = await LoadAsync(dependencyPath);
        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));

        TestAnalyzers.SetAppJson(dependencyPath, "version", "\"0.9.0.0\"");
        await LoadAsync(consumerPath);
        AssertReferences(consumer, projects: [], symbols: ["Dependency"]);
        Assert.Contains("AL1021", (await DiagnosticsAsync(consumer)).Select(d => d.Id));

        TestAnalyzers.SetAppJson(dependencyPath, "version", "\"1.10.0.0\"");
        await LoadAsync(consumerPath);
        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));
    }

    /// <summary>The other symbol references keep their place, which decides the order of the lookups.</summary>
    [Fact]
    public async Task AChangedAppIdOfALoadedDependency_GivesTheConsumerItsSymbolReferenceBack()
    {
        var dependencyPath = CopyFixture("Dependency");
        var consumerPath = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumerPath, "dependencies",
            $"[{DependencyOn(DependencyId, "Dependency")}, {DependencyOn(Guid.NewGuid().ToString(), "Missing")}]");
        var dependency = await LoadAsync(dependencyPath);
        var consumer = await LoadAsync(consumerPath);
        AssertReferences(consumer, projects: [dependency], symbols: ["Missing"]);

        TestAnalyzers.SetAppJson(dependencyPath, "id", $"\"{Guid.NewGuid()}\"");
        await LoadAsync(dependencyPath);

        AssertReferences(consumer, projects: [], symbols: ["Dependency", "Missing"]);
    }

    [Fact]
    public async Task ADependencyAddedToAndRemovedFromAppJson_IsConnectedAndDisconnected()
    {
        var dependency = await LoadAsync(CopyFixture("Dependency"));
        var consumerPath = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumerPath, "dependencies", "[]");
        var consumer = await LoadAsync(consumerPath);
        Assert.NotEmpty(await DiagnosticsAsync(consumer));

        TestAnalyzers.SetAppJson(consumerPath, "dependencies", $"[{DependencyOn(DependencyId, "Dependency")}]");
        await LoadAsync(consumerPath);
        AssertReferences(consumer, projects: [dependency], symbols: []);
        Assert.Empty(await DiagnosticsAsync(consumer));

        TestAnalyzers.SetAppJson(consumerPath, "dependencies", "[]");
        await LoadAsync(consumerPath);
        AssertReferences(consumer, projects: [], symbols: []);
        Assert.NotEmpty(await DiagnosticsAsync(consumer));
    }

    /// <summary>A consumer compiles against the reloaded dependency, not against the compilation from before.</summary>
    [Fact]
    public async Task AReloadedDependency_ReachesTheCompilationOfTheConsumer()
    {
        var dependencyPath = CopyFixture("Dependency");
        await File.WriteAllTextAsync(Path.Combine(dependencyPath, "DependencyMgt.al"), """
            codeunit 50200 "Dependency Mgt."
            {
            #if OTHER_NAME
                procedure GetText(): Text[100]
            #else
                procedure GetDescription(): Text[100]
            #endif
                begin
                end;
            }
            """, _cts.Token);
        var consumerPath = CopyFixture("DependencyConsumer");
        await LoadAsync(dependencyPath);
        Assert.Empty(await DiagnosticsAsync(await LoadAsync(consumerPath)));

        TestAnalyzers.SetAppJson(dependencyPath, "preprocessorSymbols", "[\"OTHER_NAME\"]");

        Assert.Equal(
            [new("ConsumerMgt.al", 8, 54, "error", "AL0132")],
            await DiagnosticsAsync(await LoadAsync(consumerPath)));
    }

    // --- Refusals --------------------------------------------------------------------------------

    [Theory]
    [InlineData(ProjectConflictKind.DuplicateAppId)]
    [InlineData(ProjectConflictKind.DependencyCycle)]
    internal async Task AReloadThatConflicts_IsRefusedAndTheProjectStays(ProjectConflictKind kind)
    {
        var dependencyPath = CopyFixture("Dependency");
        var consumer = await LoadAsync(CopyFixture("DependencyConsumer"));
        var dependency = await LoadAsync(dependencyPath);
        var original = await File.ReadAllTextAsync(Path.Combine(dependencyPath, "app.json"), _cts.Token);
        var solution = consumer.Workspace.CurrentSolution;
        var consumerId = consumer.GetProject().ProjectDefinition!.AppId.ToString();
        if (kind == ProjectConflictKind.DuplicateAppId)
            TestAnalyzers.SetAppJson(dependencyPath, "id", $"\"{consumerId}\"");
        else
            TestAnalyzers.SetAppJson(dependencyPath, "dependencies", $"[{DependencyOn(consumerId, "DependencyConsumer")}]");

        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => LoadAsync(dependencyPath));

        Assert.Equal(kind, refused.Kind);
        Assert.Equal(dependencyPath, refused.ProjectPath);
        Assert.Equal([consumer.ProjectPath], refused.LoadedProjectPaths);
        Assert.Contains(Path.Combine(dependencyPath, "app.json"), refused.Message, StringComparison.Ordinal);
        Assert.Same(solution, consumer.Workspace.CurrentSolution);
        Assert.Same(consumer, await LoadAsync(consumer.ProjectPath));
        Assert.Empty(await DiagnosticsAsync(consumer));

        await File.WriteAllTextAsync(Path.Combine(dependencyPath, "app.json"), original, _cts.Token);
        Assert.Same(dependency, await LoadAsync(dependencyPath));
    }

    /// <summary>
    /// Two edits that are only valid together: the dependency turns around. Whichever project is asked for and was
    /// loaded first, the one that lets go has to be reloaded before the other.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADependencyTurnedAround_IsNotACycle(bool dependencyFirst)
    {
        var dependencyPath = CopyFixture("Dependency");
        var consumerPath = CopyFixture("DependencyConsumer");
        await LoadAsync(dependencyFirst ? dependencyPath : consumerPath);
        await LoadAsync(dependencyFirst ? consumerPath : dependencyPath);
        var consumerId = (await LoadAsync(consumerPath)).GetProject().ProjectDefinition!.AppId.ToString();
        TestAnalyzers.SetAppJson(consumerPath, "dependencies", "[]");
        TestAnalyzers.SetAppJson(dependencyPath, "dependencies", $"[{DependencyOn(consumerId, "DependencyConsumer")}]");

        var dependency = await LoadAsync(dependencyPath);

        AssertReferences(dependency, projects: [await LoadAsync(consumerPath)], symbols: []);
    }

    /// <summary>The refusal says to edit one of the two app.json files. That has to work for the loaded project too.</summary>
    [Fact]
    public async Task ARefusedFolder_LoadsAfterAnEditOfTheLoadedProject()
    {
        var loaded = CopyFixture("Dependency");
        var refusedPath = CopyFixture("Dependency");
        var first = await LoadAsync(loaded);
        var refused = await Assert.ThrowsAsync<ProjectConflictException>(() => LoadAsync(refusedPath));
        Assert.Contains(Path.Combine(loaded, "app.json"), refused.Message, StringComparison.Ordinal);

        TestAnalyzers.SetAppJson(loaded, "id", $"\"{Guid.NewGuid()}\"");
        var second = await LoadAsync(refusedPath);

        Assert.Equal([first.ProjectId, second.ProjectId], first.Workspace.CurrentSolution.ProjectIds.OrderBy(id => id == second.ProjectId));
    }

    // --- The config ------------------------------------------------------------------------------

    [Fact]
    public async Task AChangedRuleset_AppliesToTheNextCall()
    {
        var project = CopyFixture("FixAllRulesetProject", withAnalyzers: true);
        ToolResultAssert.Error(await GetFixesAsync(project), "NotFound", "SuppressedByRuleset");
        var ruleset = Path.Combine(project, "custom.ruleset.json");
        var original = await File.ReadAllTextAsync(ruleset, _cts.Token);

        await File.WriteAllTextAsync(
            ruleset, original.Replace("\"None\"", "\"Warning\"", StringComparison.Ordinal), _cts.Token);
        AssertFound(await GetFixesAsync(project));

        await File.WriteAllTextAsync(ruleset, original, _cts.Token);
        ToolResultAssert.Error(await GetFixesAsync(project), "NotFound", "SuppressedByRuleset");
    }

    /// <summary>A file of the conventional name, a setting that names another one, and a ruleset that includes one.</summary>
    [Fact]
    public async Task ANewRuleset_AppliesToTheNextCall()
    {
        const string None = $$"""{ "name": "Test", "rules": [{ "id": "{{PageRule}}", "action": "None" }] }""";
        var project = CopyFixture("FixAllProject", withAnalyzers: true);
        AssertFound(await GetFixesAsync(project));

        await File.WriteAllTextAsync(Path.Combine(project, "app.ruleset.json"), None, _cts.Token);
        ToolResultAssert.Error(await GetFixesAsync(project), "NotFound", "SuppressedByRuleset");

        await File.WriteAllTextAsync(Path.Combine(project, "including.json"),
            """{ "name": "Test", "includedRuleSets": [{ "action": "Default", "path": "./included.json" }] }""", _cts.Token);
        SetSetting(project, "al.ruleSetPath", "./including.json");
        AssertFound(await GetFixesAsync(project));

        await File.WriteAllTextAsync(Path.Combine(project, "included.json"), None, _cts.Token);
        ToolResultAssert.Error(await GetFixesAsync(project), "NotFound", "SuppressedByRuleset");

        await File.WriteAllTextAsync(
            Path.Combine(project, "included.json"), None.Replace("None", "Warning", StringComparison.Ordinal), _cts.Token);
        AssertFound(await GetFixesAsync(project));
    }

    /// <summary>For the same reason as for app.json.</summary>
    [Fact]
    public async Task ALockedRuleset_IsReadByTheNextCallAfterTheLock()
    {
        var loader = new RulesetLoader();
        var ruleset = Path.Combine(CopyFixture("FixAllRulesetProject"), "custom.ruleset.json");

        using (new FileStream(ruleset, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Empty(await loader.LoadAsync(ruleset));

        var rules = await loader.LoadAsync(ruleset);
        Assert.Equal(RuleAction.None, Assert.Single(rules).Value);
        Assert.Same(rules, await loader.LoadAsync(ruleset));
    }

    /// <summary>
    /// A file that is being saved must not switch a rule on that the project has switched off: apply_fix_all would write
    /// the fix. The rules stay as they were until every file can be read again.
    /// </summary>
    [Theory]
    [InlineData("custom.ruleset.json", true)]
    [InlineData("custom.ruleset.json", false)]
    [InlineData("included.json", true)]
    [InlineData("included.json", false)]
    public async Task ARulesetThatCannotBeRead_KeepsTheRulesFromBefore(string file, bool locked)
    {
        static string Rule(string action) => $$"""{ "name": "Test", "rules": [{ "id": "{{PageRule}}", "action": "{{action}}" }] }""";
        var folder = Directory.CreateDirectory(_root).FullName;
        var (ruleset, changed) = (Path.Combine(folder, "custom.ruleset.json"), Path.Combine(folder, file));
        await File.WriteAllTextAsync(ruleset,
            """{ "name": "Test", "includedRuleSets": [{ "action": "Default", "path": "./included.json" }] }""", _cts.Token);
        await File.WriteAllTextAsync(changed, Rule("None"), _cts.Token);
        var loader = new RulesetLoader();
        Assert.Equal(RuleAction.None, (await loader.LoadAsync(ruleset))[PageRule]);

        await File.WriteAllTextAsync(changed, locked ? Rule("Warning") : """{ "name": "Test", "rules": [""", _cts.Token);
        using (locked ? Lock(changed) : null)
        {
            for (var call = 0; call < 2; call++)
                Assert.Equal(RuleAction.None, Assert.Single(await loader.LoadAsync(ruleset)).Value);
        }

        await File.WriteAllTextAsync(changed, Rule("Warning"), _cts.Token);
        Assert.Equal(RuleAction.Warning, Assert.Single(await loader.LoadAsync(ruleset)).Value);
    }

    /// <summary>An external ruleset that does not answer keeps its own rules, and not those of the edited file.</summary>
    [Fact]
    public async Task AnExternalRulesetThatDoesNotAnswer_KeepsItsRulesAndTheEditApplies()
    {
        var url = FreeLocalUrl();
        var ruleset = Path.Combine(Directory.CreateDirectory(_root).FullName, "custom.ruleset.json");
        await File.WriteAllTextAsync(ruleset, IncludingExternal(url, "None"), _cts.Token);
        var loader = new RulesetLoader();
        using (var server = new System.Net.HttpListener())
        {
            server.Prefixes.Add(url);
            server.Start();
            var loading = loader.LoadAsync(ruleset);
            var context = await server.GetContextAsync().WaitAsync(_cts.Token);
            context.Response.Close(
                System.Text.Encoding.UTF8.GetBytes($$"""{ "rules": [{ "id": "{{PageRule}}", "action": "None" }] }"""), willBlock: true);
            Assert.Equal(RuleAction.None, (await loading)[PageRule]);
        }

        await File.WriteAllTextAsync(ruleset, IncludingExternal(url, "Warning"), _cts.Token);

        var rules = await loader.LoadAsync(ruleset);
        Assert.Equal(RuleAction.None, rules[PageRule]);
        Assert.Equal(RuleAction.Warning, rules["LC0001"]);
        Assert.Same(rules, await loader.LoadAsync(ruleset));
    }

    /// <summary>
    /// A URL with a typo, or one that needs a sign-in, never gives rules. That must not keep a rule on that the project
    /// switches off: apply_fix_all would write the fix.
    /// </summary>
    [Fact]
    public async Task AnExternalRulesetThatNeverAnswered_DoesNotKeepAnEditFromApplying()
    {
        var url = FreeLocalUrl();
        var ruleset = Path.Combine(Directory.CreateDirectory(_root).FullName, "custom.ruleset.json");
        var loader = new RulesetLoader();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(url);
        server.Start();

        Assert.Equal(RuleAction.Warning, Assert.Single(await LoadEditedAsync("Warning")).Value);
        var rules = await LoadEditedAsync("None");

        Assert.Equal(RuleAction.None, Assert.Single(rules).Value);
        // Nothing answers a request now: the next call must not ask the URL again.
        Assert.Same(rules, await loader.LoadAsync(ruleset).WaitAsync(TimeSpan.FromSeconds(5), _cts.Token));

        async Task<Dictionary<string, RuleAction>> LoadEditedAsync(string action)
        {
            await File.WriteAllTextAsync(ruleset, IncludingExternal(url, action), _cts.Token);
            var loading = loader.LoadAsync(ruleset);
            var context = await server.GetContextAsync().WaitAsync(_cts.Token);
            context.Response.StatusCode = 404;
            context.Response.Close();
            return await loading;
        }
    }

    /// <summary>
    /// The project was loaded with the package cache that the settings name. Without them it would be reloaded with
    /// <c>.alpackages</c>, and the call would work without the symbols.
    /// </summary>
    [Theory]
    [InlineData("{ \"al.packageCachePath\": ")]
    [InlineData("")]
    [InlineData("[]")]
    public async Task UnusableSettings_FailTheCallAndTheProjectRecovers(string content)
    {
        var (session, settings) = await LoadWithSharedPackageCacheAsync();
        var solution = session.Workspace.CurrentSolution;
        var original = await File.ReadAllTextAsync(settings, _cts.Token);
        await File.WriteAllTextAsync(settings, content, _cts.Token);

        for (var call = 0; call < 2; call++)
        {
            var failure = await Assert.ThrowsAsync<JsonException>(() => LoadAsync(session.ProjectPath));
            Assert.Contains(settings, failure.Message, StringComparison.Ordinal);
        }

        Assert.Same(solution, session.Workspace.CurrentSolution);
        await File.WriteAllTextAsync(settings, original, _cts.Token);
        Assert.Same(solution, (await LoadAsync(session.ProjectPath)).Workspace.CurrentSolution);
    }

    /// <summary>The settings name the package cache and the ruleset. Both are still the ones from before.</summary>
    [Fact]
    public async Task LockedSettings_AreNoChangeOfThePackageCacheOrTheRuleset()
    {
        var (session, settings) = await LoadWithSharedPackageCacheAsync();
        var solution = session.Workspace.CurrentSolution;

        using (Lock(settings))
            Assert.Same(solution, (await LoadAsync(session.ProjectPath)).Workspace.CurrentSolution);
    }

    /// <summary>Then the project was loaded without them, as in VS Code, and nothing gets lost in a reload.</summary>
    [Fact]
    public async Task SettingsThatWereNeverUsable_DoNotKeepTheProjectFromFollowingAppJson()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var settings = Path.Combine(Directory.CreateDirectory(Path.Combine(project, ".vscode")).FullName, "settings.json");
        await File.WriteAllTextAsync(settings, "{ \"al.packageCachePath\": ", _cts.Token);
        var session = await LoadAsync(project);

        TestAnalyzers.SetAppJson(project, "name", "\"Renamed\"");
        await File.WriteAllTextAsync(settings, "{ \"al.packageCachePath\": [", _cts.Token);

        await LoadAsync(project);
        Assert.Equal("Renamed", session.GetProject().Name);
    }

    [AlCompilerFact]
    public async Task AChangedPackageCachePath_IsUsedByTheNextCall()
    {
        var project = CopyFixture("DependencyConsumer");
        var shared = Path.Combine(_root, "shared");
        await BuildPackageAsync(CopyFixture("Dependency"), Path.Combine(shared, "dependency.app"));
        Assert.NotEmpty(await DiagnosticsAsync(await LoadAsync(project)));

        SetSetting(project, "al.packageCachePath", shared);

        Assert.Empty(await DiagnosticsAsync(await LoadAsync(project)));
    }

    [Fact]
    public async Task ChangedAssemblyProbingPaths_AreUsedByTheNextCall()
    {
        var project = CopyFixture("DotNetProject");
        var folder = AlProjectWorkspaceTests.CreateProbingFolder(project);
        Assert.NotEmpty(await DiagnosticsAsync(await LoadAsync(project)));

        SetSetting(project, "al.assemblyProbingPaths", folder);

        Assert.Empty(await DiagnosticsAsync(await LoadAsync(project)));
    }

    // --- Folders that differ only in case (#155) -------------------------------------------------

    private const string FoldersInTwoCasings =
        """
        {
          "al.packageCachePath": ["./packages", "./PACKAGES", "packages"],
          "al.assemblyProbingPaths": ["./probing", "./PROBING", "probing"]
        }
        """;

    [CaseSensitivityFact(caseSensitive: false)]
    public async Task FoldersThatDifferOnlyInCase_AreOneWhereTheFileSystemIgnoresCase()
    {
        var project = CreateProjectWithFoldersInTwoCasings();

        var loaded = (await LoadAsync(project)).GetProject();

        Assert.Equal([Path.Combine(project, "packages")], loaded.PackageCachePaths);
        Assert.Equal([Path.Combine(project, "probing")], loaded.AssemblyProbingPaths);
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task FoldersThatDifferOnlyInCase_AreBothSearchedWhereTheFileSystemIsCaseSensitive()
    {
        var project = CreateProjectWithFoldersInTwoCasings();

        var loaded = (await LoadAsync(project)).GetProject();

        Assert.Equal([Path.Combine(project, "packages"), Path.Combine(project, "PACKAGES")], loaded.PackageCachePaths);
        Assert.Equal([Path.Combine(project, "probing"), Path.Combine(project, "PROBING")], loaded.AssemblyProbingPaths);
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public async Task APackageAddedToACacheThatDiffersOnlyInCase_IsAChangeWhereTheFileSystemIsCaseSensitive()
    {
        var project = CreateProjectWithFoldersInTwoCasings();
        var session = await LoadAsync(project);
        var before = session.Inputs;

        await File.WriteAllTextAsync(Path.Combine(project, "PACKAGES", "some.app"), "", _cts.Token);
        await LoadAsync(project);

        Assert.Equal(["package cache"], session.Inputs.ChangesSince(before));
    }

    private string CreateProjectWithFoldersInTwoCasings()
    {
        var project = CopyFixture("MinimalProject");
        Directory.CreateDirectory(Path.Combine(project, "packages"));
        Directory.CreateDirectory(Path.Combine(project, "PACKAGES"));
        AlProjectWorkspaceTests.WriteSettings(project, FoldersInTwoCasings);
        return project;
    }

    // --- Nothing changed -------------------------------------------------------------------------

    /// <summary>Also when the files were saved again with the same content, as a git checkout does.</summary>
    [AlCompilerFact]
    public async Task AnUnchangedProject_KeepsItsStateWhileAnotherOneReloads()
    {
        var project = CopyFixture("FixAllRulesetProject", withAnalyzers: true);
        await BuildPackageAsync(CopyFixture("Dependency"), Path.Combine(project, ".alpackages", "dependency.app"));
        var other = CopyFixture("MinimalProject");
        var session = await LoadAsync(project);
        await LoadAsync(other);
        var (id, state, compilation) = (session.ProjectId, session.GetProject(), await session.GetCompilationAsync(_cts.Token));

        foreach (var file in new[] { "app.json", "custom.ruleset.json", Path.Combine(".vscode", "settings.json") })
            File.SetLastWriteTimeUtc(Path.Combine(project, file), DateTime.UtcNow.AddMinutes(1));
        await LoadAsync(project);
        Assert.Same(state.Solution, session.GetProject().Solution);

        TestAnalyzers.SetAppJson(other, "version", "\"3.0.0.0\"");
        Assert.Equal(new Version(3, 0, 0, 0), (await LoadAsync(other)).GetProject().ProjectDefinition!.Version);
        await LoadAsync(project);

        Assert.Equal(id, session.ProjectId);
        Assert.Same(compilation, await session.GetCompilationAsync(_cts.Token));
    }

    [Fact]
    public async Task ConcurrentCalls_ReloadTheProjectOnce()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var session = await LoadAsync(project);
        var reloads = 0;
        session.Workspace.WorkspaceChanged += (_, e) =>
        {
            if (e.Kind == WorkspaceChangeKind.ProjectReloaded)
                Interlocked.Increment(ref reloads);
        };
        TestAnalyzers.SetAppJson(project, "name", "\"Renamed\"");

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => LoadAsync(project))));

        Assert.Equal("Renamed", session.GetProject().Name);
        await WaitUntilAsync(() => Volatile.Read(ref reloads) > 0);
        Assert.Equal(1, reloads);
    }

    // --- The package cache (F15, #123) -----------------------------------------------------------
    //
    // A reload makes the compiler's shared loader forget the packages that app.json names, through the public
    // Solution.RemoveSymbolReferences. It cannot make it forget which dependencies a package has: that list is kept per
    // reference, also when it was empty because the package was not there, and only an internal API clears it. So the
    // tests named Today_* assert a gap with al compile, as in AlProjectWorkspaceTests.

    /// <summary>A package without dependencies of its own, which is the case that works in every respect.</summary>
    [AlCompilerFact]
    public async Task APackageAddedToTheCache_ResolvesTheMissingSymbols()
    {
        const string FieldOfTheDependency = "PC0037";
        var project = CopyFixture("DependencyConsumer", withAnalyzers: true);
        var missing = await GetFixesAsync(project, "ConsumerMgt.al", FieldOfTheDependency, 8, 25);
        Assert.StartsWith(
            "AL1021: ",
            ToolResultAssert.Error(missing, "NotFound", "NoDiagnosticAtPosition").GetProperty("detail").GetString(),
            StringComparison.Ordinal);

        await BuildPackageAsync(CopyFixture("Dependency"), Path.Combine(project, ".alpackages", "dependency.app"));

        AssertFound(await GetFixesAsync(project, "ConsumerMgt.al", FieldOfTheDependency, 8, 25));
        var session = await LoadAsync(project);
        Assert.Empty(await DiagnosticsAsync(session));
        Assert.Empty(session.Workspace.GetLoadFailures(session.ProjectId));
    }

    [AlCompilerFact]
    public async Task APackageReplacedByANewerVersion_IsUsed()
    {
        var dependency = CopyFixture("Dependency");
        var project = CopyFixture("DependencyConsumer");
        var package = Path.Combine(project, ".alpackages", "dependency.app");
        await BuildPackageAsync(dependency, package);
        Assert.Empty(await DiagnosticsAsync(await LoadAsync(project)));
        await RenameTheProcedureAsync(dependency);

        await BuildPackageAsync(dependency, package);

        ReportedDiagnostic[] expected = [new("ConsumerMgt.al", 8, 54, "error", "AL0132")];
        Assert.Equal(expected, await CompileAsync(project));
        Assert.Equal(expected, await DiagnosticsAsync(await LoadAsync(project)));
    }

    [AlCompilerFact]
    public async Task ARemovedPackage_IsMissing()
    {
        var project = CopyFixture("DependencyConsumer");
        var package = Path.Combine(project, ".alpackages", "dependency.app");
        await BuildPackageAsync(CopyFixture("Dependency"), package);
        Assert.Empty(await DiagnosticsAsync(await LoadAsync(project)));

        File.Delete(package);

        Assert.Contains("AL1022", (await DiagnosticsAsync(await LoadAsync(project))).Select(d => d.Id));
    }

    /// <summary>
    /// A call that took its snapshot before a reload and compiles it after. The compiler looks up the package cache of
    /// the project as it is in the workspace then, not in the snapshot, so the packages of the old cache do not reach
    /// the shared loader.
    /// </summary>
    [AlCompilerFact]
    public async Task ASnapshotFromBeforeAReload_LoadsNothingFromTheOldPackageCache()
    {
        var dependency = CopyFixture("Dependency");
        var project = CopyFixture("DependencyConsumer");
        var (old, current) = (Path.Combine(_root, "old"), Path.Combine(_root, "current"));
        await BuildPackageAsync(dependency, Path.Combine(current, "dependency.app"));
        await RenameTheProcedureAsync(dependency);
        await BuildPackageAsync(dependency, Path.Combine(old, "dependency.app"));
        SetSetting(project, "al.packageCachePath", old);
        var session = await LoadAsync(project);
        var snapshot = session.GetProject();
        Assert.Equal([old], snapshot.PackageCachePaths);

        SetSetting(project, "al.packageCachePath", current);
        await LoadAsync(project);
        var compilation = await session.Workspace.GetCompilationAsync(snapshot, _cts.Token);

        Assert.Empty(ReportedDiagnostic.From(project, compilation.GetDiagnostics(_cts.Token)));
        Assert.Empty(await DiagnosticsAsync(session));
    }

    /// <summary>Two projects with one package cache, where each asks for another minimum version of the same app.</summary>
    [AlCompilerFact]
    public async Task APackageReplacedInASharedCache_IsUsedByBothProjects()
    {
        var dependency = CopyFixture("Dependency");
        TestAnalyzers.SetAppJson(dependency, "version", "\"1.1.0.0\"");
        var shared = Path.Combine(_root, "shared");
        await BuildPackageAsync(dependency, Path.Combine(shared, "dependency.app"));
        string[] projects = [CopyFixture("DependencyConsumer"), CopyFixture("DependencyConsumer")];
        foreach (var (project, version) in projects.Zip(["1.0.0.0", "1.1.0.0"]))
        {
            TestAnalyzers.SetAppJson(project, "id", $"\"{Guid.NewGuid()}\"");
            TestAnalyzers.SetAppJson(project, "dependencies", $"[{DependencyOn(DependencyId, "Dependency", version)}]");
            SetSetting(project, "al.packageCachePath", shared);
            Assert.Empty(await DiagnosticsAsync(await LoadAsync(project)));
        }

        await RenameTheProcedureAsync(dependency);
        await BuildPackageAsync(dependency, Path.Combine(shared, "dependency.app"));

        foreach (var project in projects)
        {
            Assert.Equal(
                [new("ConsumerMgt.al", 8, 54, "error", "AL0132")],
                await DiagnosticsAsync(await LoadAsync(project)));
        }
    }

    /// <summary>
    /// The consumer's own inputs do not change. What it loads through the project reference does (F13), so a reload
    /// makes the projects that depend on the reloaded one load their references again.
    /// </summary>
    [AlCompilerFact]
    public async Task APackageAddedToTheCacheOfALoadedDependency_ReachesItsConsumer()
    {
        var propagatorPath = CopyFixture("DependencyPropagator");
        var consumerPath = CreatePropagatorConsumer();
        var propagator = await LoadAsync(propagatorPath);
        var consumer = await LoadAsync(consumerPath);
        AssertReferences(consumer, projects: [propagator], symbols: []);
        Assert.NotEmpty(await DiagnosticsAsync(consumer));

        await BuildPackageAsync(CopyFixture("Dependency"), Path.Combine(propagatorPath, ".alpackages", "dependency.app"));

        Assert.Empty(await DiagnosticsAsync(await LoadAsync(consumerPath)));
        Assert.Empty(consumer.Workspace.GetLoadFailures(consumer.ProjectId));
    }

    /// <summary>
    /// The first download of the symbols, with a package that propagates its dependencies: Application does, and Base
    /// Application and System Application arrive that way.
    /// </summary>
    [AlCompilerFact]
    public async Task Today_APackageAddedToTheCache_ComesWithoutTheDependenciesItPropagates()
    {
        var project = CreatePropagatorConsumer();
        Assert.NotEmpty(await DiagnosticsAsync(await LoadAsync(project)));

        await AddPropagatedPackagesAsync(project, CopyFixture("Dependency"));

        Assert.Empty(await CompileAsync(project));
        AssertGap(
            today: PropagatedSymbolsMissing,
            await DiagnosticsAsync(await LoadAsync(project)),
            parity: "no diagnostic, because the package cache is complete now.");
    }

    /// <summary>The package is found, and the one that it brings along is the old one.</summary>
    [AlCompilerFact]
    public async Task Today_AReplacedPackageThatAnotherPackagePropagates_IsNotUsed()
    {
        var dependency = CopyFixture("Dependency");
        var project = CreatePropagatorConsumer();
        await AddPropagatedPackagesAsync(project, dependency);
        Assert.Empty(await DiagnosticsAsync(await LoadAsync(project)));

        await RenameTheProcedureAsync(dependency);
        await BuildPackageAsync(dependency, Path.Combine(project, ".alpackages", "dependency.app"));

        ReportedDiagnostic missingProcedure = new("ConsumerMgt.al", 8, 54, "error", "AL0132");
        Assert.Equal([missingProcedure], await CompileAsync(project));
        AssertGap(
            today: [],
            await DiagnosticsAsync(await LoadAsync(project)),
            parity: $"[{missingProcedure}], because the package that is in the cache now lacks the procedure.");
    }

    // --- The end of the server (#85) -------------------------------------------------------------

    /// <summary>
    /// A refresh that outlives the wait changes a workspace that is still there. Disposing it empties it, and the
    /// refresh then fails on a project that is gone.
    /// </summary>
    [Fact]
    public async Task DisposingTheManagerDuringARefreshThatDoesNotEnd_LeavesTheWorkspace()
    {
        using var sessions = new ProjectSessionManager(new ProjectLoader()) { ShutdownTimeout = TimeSpan.FromMilliseconds(50) };
        var session = await sessions.GetOrLoadProjectAsync(CopyFixture("MinimalProject"), _cts.Token);
        await session.RefreshGate.WaitAsync(_cts.Token);

        sessions.Dispose();

        await session.Workspace.AddDocumentAsync(ProjectLoader.CreateDocumentInfo(
            session.ProjectId, Path.Combine(session.ProjectPath, "Late.al"), ""));
        session.RefreshGate.Release();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.RefreshFromDiskAsync(_cts.Token));
    }

    [Fact]
    public async Task DisposingTheManagerDuringARefresh_WaitsForItAndThenEmptiesTheWorkspace()
    {
        var session = await LoadAsync(CopyFixture("MinimalProject"));
        await session.RefreshGate.WaitAsync(_cts.Token);

        var disposal = Task.Run(_sessions.Dispose);
        await Task.Delay(100, _cts.Token);
        Assert.False(disposal.IsCompleted);
        Assert.NotEmpty(session.Workspace.CurrentSolution.ProjectIds);

        session.RefreshGate.Release();
        await disposal.WaitAsync(_cts.Token);
        Assert.Empty(session.Workspace.CurrentSolution.ProjectIds);
    }

    // --- The log ---------------------------------------------------------------------------------

    [AlMcpFact]
    public async Task BuiltTool_LogsOneLinePerReloadWithTheReasons()
    {
        var project = CopyFixture("FixAllProject", withAnalyzers: true);
        var request = ("tools/call", (object)new
        {
            name = "get_fixes",
            arguments = new
            {
                projectPath = project,
                filePath = Path.Combine(project, "PageA.al"),
                diagnosticId = PageRule,
                line = 11,
                column = 17,
            },
        });

        var run = await BuiltTool.RunAsync(AlMcpFixture.BcToolsPath!, [request, request, request], beforeRequest: number =>
        {
            if (number != 2)
                return;
            TestAnalyzers.SetAppJson(project, "suppressWarnings", $"[\"{PageRule}\"]");
            SetSetting(project, "al.packageCachePath", "./packages");
            Directory.CreateDirectory(Path.Combine(project, "packages"));
            File.WriteAllBytes(Path.Combine(project, "packages", "some.app"), []);
        });

        var line = Assert.Single(
            run.StandardError.Split('\n', StringSplitOptions.TrimEntries),
            line => line.StartsWith("Reloaded ", StringComparison.Ordinal));
        Assert.Equal(
            $"Reloaded {project}: changed app.json, {Path.Combine(".vscode", "settings.json")}, package cache.", line);
    }

    /// <summary>
    /// The failures do not end by themselves, and every call for another project meets them again. What is wrong with a
    /// project that is still refused is not repeated either. It is logged again when the project is reloaded.
    /// </summary>
    [AlMcpFact]
    public async Task BuiltTool_LogsALastingFailureOnce()
    {
        var project = CopyFixture("FixAllProject", withAnalyzers: true);
        var (moved, broken) = (CopyFixture("MinimalProject"), CopyFixture("AppJsonOptionsProject"));
        var settings = Path.Combine(Directory.CreateDirectory(Path.Combine(broken, ".vscode")).FullName, "settings.json");
        await File.WriteAllTextAsync(settings, "{ \"al.packageCachePath\": ", _cts.Token);
        (string, object) Request(string folder, string file) => ("tools/call", new
        {
            name = "get_fixes",
            arguments = new { projectPath = folder, filePath = Path.Combine(folder, file), diagnosticId = PageRule, line = 11, column = 17 },
        });
        var first = Path.GetFileName(ProjectLoader.EnumerateAlFiles(moved)[0]);

        var run = await BuiltTool.RunAsync(
            AlMcpFixture.BcToolsPath!,
            [
                Request(moved, first), Request(broken, "Features.al"),
                Request(project, "PageA.al"), Request(project, "PageA.al"), Request(project, "PageA.al"),
                Request(project, "PageA.al"),
            ],
            beforeRequest: number =>
            {
                if (number == 4)
                {
                    Directory.Delete(moved, recursive: true);
                    TestAnalyzers.SetAppJson(broken, "id", "\"00000000-0000-0000-0000-000000000004\""); // of project
                }
                else if (number == 6)
                {
                    TestAnalyzers.SetAppJson(broken, "id", "\"00000000-0000-0000-0000-000000000099\"");
                }
            });

        var lines = run.StandardError.Split('\n', StringSplitOptions.TrimEntries);
        Assert.Single(lines, line => line.StartsWith($"Warning: could not reload {moved}", StringComparison.Ordinal));
        Assert.Single(lines, line => line.StartsWith($"Warning: could not reload {broken}", StringComparison.Ordinal));
        Assert.Single(lines, $"Reloaded {broken}: changed app.json.");

        // By the load and by the reload that succeeds.
        Assert.Equal(2, lines.Count(line =>
            line.Contains(settings, StringComparison.Ordinal) && line.Contains("al.packageCachePath", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(line =>
            line.StartsWith($"Warning: No package cache found for {broken}", StringComparison.Ordinal)));
    }

    // --- Plumbing --------------------------------------------------------------------------------

    private static readonly ReportedDiagnostic ObsoleteCall = new("SuppressWarnings.al", 7, 26, "warning", "AL0432");
    private static readonly ReportedDiagnostic ImplicitWith = new("Features.al", 7, 9, "warning", "AL0604");

    private static readonly ReportedDiagnostic[] PropagatedSymbolsMissing =
    [
        new("ConsumerMgt.al", 5, 26, "error", "AL0185"),
        new("ConsumerMgt.al", 6, 24, "error", "AL0185"),
        new("ConsumerTableExt.al", 1, 51, "error", "AL0247"),
    ];

    private const string PropsFile = "Directory.App.Props.json";

    private Task WritePropsAsync(string file, string version) =>
        File.WriteAllTextAsync(file, $$"""{ "variables": { "AppVersion": "{{version}}" } }""", _cts.Token);

    /// <summary>A project that takes its version from a props file of its own, 2.0.0.0, with another one above it, 1.0.0.0.</summary>
    private async Task<(string Project, string Nearest)> CopyWithTwoPropsFilesAsync()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var nearest = Path.Combine(project, PropsFile);
        TestAnalyzers.SetAppJson(project, "version", "\"$(AppVersion)\"");
        await WritePropsAsync(Path.Combine(Path.GetDirectoryName(project)!, PropsFile), "1.0.0.0");
        await WritePropsAsync(nearest, "2.0.0.0");
        return (project, nearest);
    }

    /// <summary>A project that takes its version from the props file in the folder above it, 1.0.0.0, and has none of its own.</summary>
    private async Task<(string Project, string Parent, string Nearest)> CopyWithAPropsFileInTheParentAsync()
    {
        var (project, nearest) = await CopyWithTwoPropsFilesAsync();
        File.Delete(nearest);
        return (project, Path.Combine(Path.GetDirectoryName(project)!, PropsFile), nearest);
    }

    private static string VersionOf(ProjectSession session) => session.GetProject().ProjectDefinition!.Version.ToString();

    /// <summary>On a port that was free a moment ago.</summary>
    private static string FreeLocalUrl()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        return $"http://localhost:{((System.Net.IPEndPoint)probe.LocalEndpoint).Port}/";
    }

    /// <summary>A ruleset with one rule of its own that includes one behind <paramref name="url"/>.</summary>
    private static string IncludingExternal(string url, string action) =>
        $$"""
        {
          "includedRuleSets": [{ "action": "Default", "path": "{{url}}external.json" }],
          "rules": [{ "id": "LC0001", "action": "{{action}}" }]
        }
        """;

    private static FileStream Lock(string file) => new(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    /// <summary>A project whose settings name its package cache, with a package in it, and its ruleset.</summary>
    private async Task<(ProjectSession Session, string Settings)> LoadWithSharedPackageCacheAsync()
    {
        var project = CopyFixture("AppJsonOptionsProject");
        var shared = Directory.CreateDirectory(Path.Combine(_root, "shared")).FullName;
        await File.WriteAllTextAsync(Path.Combine(shared, "some.app"), "", _cts.Token);
        await File.WriteAllTextAsync(Path.Combine(project, "named.json"), "{ \"name\": \"Test\" }", _cts.Token);
        SetSetting(project, "al.packageCachePath", shared);
        SetSetting(project, "al.ruleSetPath", "./named.json");
        return (await LoadAsync(project), Path.Combine(project, ".vscode", "settings.json"));
    }

    private Task<ProjectSession> LoadAsync(string project) => _sessions.GetOrLoadProjectAsync(project, _cts.Token);

    private async Task<CallToolResult> GetFixesAsync(
        string project, string file = "PageA.al", string diagnosticId = PageRule, int line = 11, int column = 17) =>
        await GetFixesTool.GetFixes(
            _sessions, new CodeFixRunner(), _analyzers,
            project, Path.Combine(project, file), diagnosticId, line, column, cancellationToken: _cts.Token);

    private static void AssertFound(CallToolResult result) =>
        Assert.NotEmpty(ToolResultAssert.OkAs<GetFixesResult>(result).Fixes);

    private async Task<IReadOnlyList<ReportedDiagnostic>> DiagnosticsAsync(ProjectSession session)
    {
        var compilation = await session.GetCompilationAsync(_cts.Token);
        return ReportedDiagnostic.From(session.ProjectPath, compilation.GetDiagnostics(_cts.Token));
    }

    private async Task<string> TextAsync(ProjectSession session, string file) =>
        (await session.GetDocument(Path.Combine(session.ProjectPath, file))!.GetTextAsync(_cts.Token)).ToString();

    private static void AssertReferences(ProjectSession session, ProjectSession[] projects, string[] symbols)
    {
        Assert.Equal(
            projects.Select(p => p.ProjectId),
            session.GetProject().ProjectReferences.Select(reference => reference.ProjectId));
        Assert.Equal(symbols, session.GetProject().SymbolReferences.Select(reference => reference.Name));
    }

    private static void AssertGap(ReportedDiagnostic[] today, IReadOnlyList<ReportedDiagnostic> tool, string parity) =>
        Assert.True(tool.SequenceEqual(today),
            $"Parity (#123): {parity} If the tool reports that now, the gap is closed: assert it, drop Today_ from the " +
            "name, and check whether \"restart the server\" in ApplyFixAllTool and the readme is still needed.\n" +
            $"The gap:          [{string.Join("; ", today.AsEnumerable())}]\n" +
            $"The tool reports: [{string.Join("; ", tool)}]");

    private string CopyFixture(string name, bool withAnalyzers = false)
    {
        var destination = Path.Combine(_root, Guid.NewGuid().ToString("N"), name);
        TestAnalyzers.CopyDirectory(TestAnalyzers.GetFixturePath(name), destination);
        if (withAnalyzers)
            TestAnalyzers.WriteAnalyzerSettings(destination);
        return destination;
    }

    /// <summary><c>DependencyConsumer</c>, which gets <c>Dependency</c> only through <c>DependencyPropagator</c>.</summary>
    private string CreatePropagatorConsumer()
    {
        var consumer = CopyFixture("DependencyConsumer");
        TestAnalyzers.SetAppJson(consumer, "dependencies", $"[{DependencyOn(PropagatorId, "DependencyPropagator")}]");
        return consumer;
    }

    private async Task AddPropagatedPackagesAsync(string project, string dependency)
    {
        var propagator = CopyFixture("DependencyPropagator");
        await BuildPackageAsync(dependency, Path.Combine(propagator, ".alpackages", "dependency.app"));
        await BuildPackageAsync(dependency, Path.Combine(project, ".alpackages", "dependency.app"));
        await BuildPackageAsync(propagator, Path.Combine(project, ".alpackages", "propagator.app"));
    }

    private async Task RenameTheProcedureAsync(string dependency)
    {
        TestAnalyzers.SetAppJson(dependency, "version", "\"2.0.0.0\"");
        var file = Path.Combine(dependency, "DependencyMgt.al");
        var text = await File.ReadAllTextAsync(file, _cts.Token);
        await File.WriteAllTextAsync(file, text.Replace("GetDescription", "GetText", StringComparison.Ordinal), _cts.Token);
    }

    private async Task BuildPackageAsync(string project, string package)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        Assert.Empty(await AlCompiler.CompileAsync(project, package, ct: _cts.Token));
        Assert.True(File.Exists(package), $"alc did not write {package}.");
    }

    private Task<IReadOnlyList<ReportedDiagnostic>> CompileAsync(string project) =>
        AlCompiler.CompileAsync(project, Path.Combine(_root, "out.app"), ct: _cts.Token);

    private static string DependencyOn(string id, string name, string version = "1.0.0.0") =>
        $$"""{ "id": "{{id}}", "name": "{{name}}", "publisher": "ALCops", "version": "{{version}}" }""";

    private static void SetSetting(string project, string name, string value)
    {
        var file = Path.Combine(project, ".vscode", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var settings = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file))! : new JsonObject();
        settings[name] = value;
        File.WriteAllText(file, settings.ToJsonString());
    }

    private async Task WaitUntilAsync(Func<bool> condition)
    {
        while (!condition())
            await Task.Delay(10, _cts.Token);
    }
}
