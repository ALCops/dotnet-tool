using ALCops.Engine.Services;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>Which startup project a <c>projectPath</c> of <c>analyze</c> and <c>list_rules</c> names.</summary>
public sealed class ProjectScopeTests
{
    private static readonly string Lower = Path.Combine(Path.GetTempPath(), "alcops-scope-test", "app");
    private static readonly string Upper = Path.Combine(Path.GetTempPath(), "alcops-scope-test", "APP");

    private static string? Resolve(string projectPath, out string? invalidMessage, params string[] startupProjects) =>
        ProjectScope.Resolve(new WorkspaceStartupConfig(startupProjects, [], null), projectPath, out invalidMessage);

    [CaseSensitivityFact(caseSensitive: false)]
    public void Resolve_AnotherCasingIsTheStartupProjectWhereTheFileSystemIgnoresCase()
    {
        Assert.NotNull(Resolve(Upper, out var invalidMessage, Lower));
        Assert.Null(invalidMessage);
    }

    [CaseSensitivityFact(caseSensitive: true)]
    public void Resolve_AnotherCasingIsAnotherProjectWhereTheFileSystemIsCaseSensitive()
    {
        Assert.Null(Resolve(Upper, out var invalidMessage, Lower));
        Assert.Contains("is not one of the AL projects", invalidMessage, StringComparison.Ordinal);

        Assert.Equal(Lower, Resolve(Lower, out _, Lower, Upper));
        Assert.Equal(Upper, Resolve(Upper, out _, Lower, Upper));
    }
}
