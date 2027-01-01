using System.Diagnostics;
using ALCops.Mcp.Tests.Spikes;
using Xunit;
using Xunit.Abstractions;

namespace ALCops.Mcp.Tests;

/// <summary>
/// One test run uses one DevTools version: <c>alc</c> and almcp come from the folder that has the compiler in the test
/// output. Otherwise the parity tests compare two versions.
/// </summary>
public sealed class DevToolsFolderTests : IDisposable
{
    private const string Compiler = "Microsoft.Dynamics.Nav.CodeAnalysis.dll";

    // Two assemblies with different file versions stand in for the compiler of two DevTools versions.
    private static readonly string OneVersion = typeof(FactAttribute).Assembly.Location;
    private static readonly string OtherVersion = typeof(object).Assembly.Location;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-devtools-folder-{Guid.NewGuid():N}");
    private readonly ITestOutputHelper _output;

    public DevToolsFolderTests(ITestOutputHelper output)
    {
        _output = output;
        Assert.NotEqual(
            FileVersionInfo.GetVersionInfo(OneVersion).FileVersion, FileVersionInfo.GetVersionInfo(OtherVersion).FileVersion);
    }

    public void Dispose() => TestAnalyzers.TryDeleteDirectory(_root);

    [AlCompilerFact]
    public void AlcAndAlMcp_HaveTheVersionOfTheCompilerInTheTestOutput()
    {
        var folder = AlMcpFixture.BcToolsPath!;
        var version = AlMcpFixture.CompilerVersion(folder);
        _output.WriteLine($"alc and almcp: {version}, from {folder}");

        Assert.NotNull(version);
        Assert.Equal(AlMcpFixture.CompilerVersion(AppContext.BaseDirectory), version);
    }

    [Fact]
    public void TheFolderOfTheBuild_WinsWhenItHasTheCompilerInTheTestOutput()
    {
        var output = CreateFolder("output", OneVersion);
        var built = CreatePackage("1.0.0", OneVersion);
        var found = CreatePackage("2.0.0-beta", OneVersion);

        Assert.Equal(built, AlMcpFixture.ChooseBcToolsPath(built, () => found, output));
    }

    [Fact]
    public void WhenTheFolderOfTheBuildMatches_NoOtherIsLookedFor()
    {
        var output = CreateFolder("output", OneVersion);
        var built = CreatePackage("1.0.0", OneVersion);
        var searches = 0;

        AlMcpFixture.ChooseBcToolsPath(built, () => { searches++; return null; }, output);

        // The search logs the folder it finds, which this run would not use.
        Assert.Equal(0, searches);
    }

    [Fact]
    public void AfterAHotSwap_TheFolderWithTheSwappedCompilerWins()
    {
        var output = CreateFolder("output", OtherVersion);
        var built = CreatePackage("1.0.0", OneVersion);
        var found = CreatePackage("2.0.0-beta", OtherVersion);

        Assert.Equal(found, AlMcpFixture.ChooseBcToolsPath(built, () => found, output));
    }

    [Fact]
    public void WithoutTheFolderOfTheBuild_TheFoundFolderIsUsed()
    {
        var output = CreateFolder("output", OneVersion);
        var found = CreatePackage("2.0.0-beta", OtherVersion);

        Assert.Equal(found, AlMcpFixture.ChooseBcToolsPath(Path.Combine(_root, "1.0.0"), () => found, output));
    }

    [Fact]
    public void WithoutAMatch_TheFolderOfTheBuildIsUsed()
    {
        var output = CreateFolder("output", OtherVersion);
        var built = CreatePackage("1.0.0", OneVersion);
        var found = CreatePackage("2.0.0-beta", OneVersion);

        Assert.Equal(built, AlMcpFixture.ChooseBcToolsPath(built, () => found, output));
    }

    [Fact]
    public void WithoutAnyFolder_ThereIsNone() =>
        Assert.Null(AlMcpFixture.ChooseBcToolsPath(built: null, () => null, CreateFolder("output", OneVersion)));

    private string CreatePackage(string version, string compiler) =>
        CreateFolder(Path.Combine(version, "tools", "net10.0", "any"), compiler);

    private string CreateFolder(string name, string compiler)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        File.Copy(compiler, Path.Combine(folder, Compiler));
        return folder;
    }
}
