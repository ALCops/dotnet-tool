using ALCops.Engine.Services;
using Microsoft.Dynamics.Nav.CodeAnalysis.Diagnostics;
using Microsoft.Dynamics.Nav.CodeAnalysis.Text;
using Xunit;
using Xunit.Sdk;

namespace ALCops.Mcp.Tests.Spikes;

/// <summary>
/// The comparison the spike tests rest on: a failed <c>alc</c> run and a difference in count, folder
/// or severity must not pass for agreement.
/// </summary>
public sealed class SpikeComparisonTests
{
    private static readonly string Project = Path.Combine(Path.GetTempPath(), "alcops-parse");

    [Fact]
    public void ParseOutput_FailsWithTheOutput_WhenAlcFailsAfterOnlyWarnings()
    {
        var output = $"{InProject("A.al")}(1,2): warning AL0432: Obsolete.\nUnhandled exception. Boom\n";

        var failure = Assert.ThrowsAny<XunitException>(() => AlCompiler.ParseOutput(Project, exitCode: 1, output));

        Assert.Contains("Unhandled exception. Boom", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseOutput_AcceptsAFailedRun_WhenItReportsAnError()
    {
        var output = $"{InProject("A.al")}(1,2): error AL0118: Missing.\n";

        Assert.Equal([new("A.al", 1, 2, "error", "AL0118")], AlCompiler.ParseOutput(Project, exitCode: 1, output));
    }

    [Fact]
    public void ParseOutput_KeepsTheFolderAndEveryOccurrence()
    {
        var output = string.Join('\n',
            $"{InProject("Src", "B", "Same.al")}(1,2): warning AL0432: Obsolete.",
            $"{InProject("Src", "A", "Same.al")}(1,2): warning AL0432: Obsolete.",
            "warning AL1000: No location.",
            "warning AL1000: No location.");

        Assert.Equal(
            [
                new("", 0, 0, "warning", "AL1000"),
                new("", 0, 0, "warning", "AL1000"),
                new("Src/A/Same.al", 1, 2, "warning", "AL0432"),
                new("Src/B/Same.al", 1, 2, "warning", "AL0432"),
            ],
            AlCompiler.ParseOutput(Project, exitCode: 0, output));
    }

    [Fact]
    public void AssertAgrees_FailsOnADifferenceInCount_WithoutNamingWp04()
    {
        ReportedDiagnostic diagnostic = new("A.al", 1, 2, "warning", "AL0432");

        var failure = Assert.ThrowsAny<XunitException>(() =>
            DependencySymbolsSpikeTests.AssertAgrees([diagnostic, diagnostic], [diagnostic], "in this test"));

        Assert.Contains("The tool and al compile differ in this test.", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Only al compile reports: [A.al(1,2): warning AL0432]", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("WP04", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertAgrees_FailsOnADifferenceInSeverity()
    {
        var compiler = AlCompiler.ParseOutput(Project, exitCode: 1, $"{InProject("A.al")}(1,2): error AL0432: Obsolete.\n");
        ReportedDiagnostic tool = new("A.al", 1, 2, "warning", "AL0432");

        var failure = Assert.ThrowsAny<XunitException>(() =>
            DependencySymbolsSpikeTests.AssertAgrees(compiler, [tool], "in this test"));

        Assert.Contains("Only al compile reports: [A.al(1,2): error AL0432]", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Only the tool reports:   [A.al(1,2): warning AL0432]", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void From_LeavesOutHiddenDiagnostics_WithoutARuleset()
    {
        Assert.Equal([new("", 0, 0, "warning", "XX0002")], ReportedDiagnostic.From(Project, HiddenAndWarning()));
    }

    [Fact]
    public void From_AppliesTheRulesetBeforeItLeavesOutHiddenDiagnostics()
    {
        var ruleActions = new Dictionary<string, RuleAction>
        {
            ["XX0001"] = RuleAction.Warning,
            ["XX0002"] = RuleAction.Hidden,
        };

        Assert.Equal(
            [new("", 0, 0, "warning", "XX0001")], ReportedDiagnostic.From(Project, HiddenAndWarning(), ruleActions));
    }

    /// <summary>XX0001 is hidden and XX0002 is a warning.</summary>
    private static Diagnostic[] HiddenAndWarning() =>
    [
        Create("XX0001", DiagnosticSeverity.Hidden),
        Create("XX0002", DiagnosticSeverity.Warning),
    ];

    private static Diagnostic Create(string id, DiagnosticSeverity severity) =>
        Diagnostic.Create(
            new DiagnosticDescriptor(id, "Title", "Message.", "Test", severity, isEnabledByDefault: true), Location.None);

    private static string InProject(params string[] parts) => Path.Combine([Project, .. parts]);
}
