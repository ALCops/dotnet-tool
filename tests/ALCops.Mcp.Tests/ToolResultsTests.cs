using ALCops.Mcp.Models;
using ALCops.Mcp.Services.Operations;
using ALCops.Mcp.Tools;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>
/// The exact JSON of every result model: keys, their order and the nulls that are written. The models are what an
/// operation returns, so a change to one is a change to what a client gets.
/// </summary>
public sealed class ToolResultsTests
{
    private static string Json<T>(OperationResult<T> result)
        where T : class
    {
        var translated = ToolResults.From(result);
        Assert.Null(translated.IsError);
        return ToolResultAssert.Text(translated);
    }

    [Fact]
    public void From_AnError_IsTheEnvelopeWithIsError()
    {
        var translated = ToolResults.From<GetFixesResult>(ToolError.Invalid("bad"));

        Assert.True(translated.IsError);
        Assert.Equal("""{"error":"Invalid","message":"bad"}""", ToolResultAssert.Text(translated));
    }

    [Fact]
    public void ListRules_Compact() =>
        Assert.Equal(
            """{"rules":[{"id":"LC0001","title":"T","cop":"LinterCop"}],"warnings":null}""",
            Json<ListRulesResult>(new CompactRuleList([new RuleSummary("LC0001", "T", "LinterCop")], null)));

    [Fact]
    public void ListRules_Verbose() =>
        Assert.Equal(
            """{"rules":[{"id":"LC0001","title":"T","description":"D","severity":"Warning","category":"C","copName":"LinterCop","hasCodeFix":true,"helpUri":null}],"warnings":["w"]}""",
            Json<ListRulesResult>(new VerboseRuleList(
                [new RuleInfo("LC0001", "T", "D", "Warning", "C", "LinterCop", true, null)], ["w"])));

    [Fact]
    public void GetFixes() =>
        Assert.Equal(
            """{"diagnosticId":"LC0020","filePath":"a.al","line":3,"column":5,"fixes":[{"equivalenceKey":"k","title":"T","providerName":"P"}]}""",
            Json<GetFixesResult>(new GetFixesResult("LC0020", "a.al", 3, 5, [new CodeFixInfo("k", "T", "P")])));

    [Fact]
    public void ApplyFix() =>
        Assert.Equal(
            """{"applied":true,"dryRun":false,"diagnosticId":"LC0020","fixTitle":"T","equivalenceKey":"k","filePath":"a.al","changes":[{"filePath":"b.al","diff":"d","truncated":false}]}""",
            Json<ApplyFixResult>(new ApplyFixResult(
                true, false, "LC0020", "T", "k", "a.al", [new FileChangeReport("b.al", "d", false)])));
}
