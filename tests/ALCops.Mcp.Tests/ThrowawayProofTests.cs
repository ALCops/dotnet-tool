using Microsoft.Dynamics.Nav.CodeAnalysis;
using Xunit;

namespace ALCops.Mcp.Tests;

public class ThrowawayProofTests
{
    [Fact]
    public void FailsOnADevToolsPrereleaseOnly()
    {
        var version = typeof(Compilation).Assembly.GetName().Version!;
        Assert.False(version.Major >= 30, $"Throwaway proof 1 for #82: fails on DevTools {version}.");
    }
}
