using Microsoft.Dynamics.Nav.CodeAnalysis;
using Xunit;

namespace ALCops.Mcp.Tests;

public class ThrowawayProofTests
{
    [Fact]
    public void FailsOnOneStableDevToolsVersionOnly()
    {
        var version = typeof(Compilation).Assembly.GetName().Version!;
        Assert.False(version is { Major: 18, Minor: 1 }, $"Throwaway proof 2 for #82: fails on DevTools {version}.");
    }
}
