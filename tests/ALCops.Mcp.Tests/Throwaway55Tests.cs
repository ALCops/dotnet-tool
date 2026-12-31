using Xunit;

namespace ALCops.Mcp.Tests;

public class Throwaway55Tests
{
    [Fact]
    public void FailsOnWindowsOnly() => Assert.False(OperatingSystem.IsWindows());
}
