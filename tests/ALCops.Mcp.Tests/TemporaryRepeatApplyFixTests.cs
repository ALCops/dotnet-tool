using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests;

/// <summary>Temporary, for the evidence on issue #27: reverted before the pull request is merged.</summary>
public sealed class TemporaryRepeatApplyFixTests(ITestOutputHelper output)
{
    [AlMcpFact]
    public async Task Repeat()
    {
        for (var i = 1; i <= 25; i++)
        {
            var fixture = new ApplyFixAlMcpFixture();
            await fixture.InitializeAsync();
            try
            {
                output.WriteLine($"--- iteration {i}");
                using var test = new ApplyFixThenCompileTests(fixture, output);
                await test.ApplyFix_ThenAlCompile_NoLongerReportsFixedDiagnostic();
            }
            finally
            {
                await fixture.DisposeAsync();
            }
        }
    }
}
