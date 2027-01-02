using ALCops.Engine.Services;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>
/// The locator is the server's only remaining runtime dependency discovery, so its probe order and
/// its failure message are load-bearing. These tests use throwaway directories with a stub marker
/// DLL — nothing here needs a real BC install.
///
/// <para>All tests live in one class (xunit parallelises classes, not tests within a class) because
/// several of them mutate the process-wide BCDEVELOPMENTTOOLSPATH.</para>
/// </summary>
public sealed class BcToolsLocatorTests : IDisposable
{
    private const string MarkerDll = "Microsoft.Dynamics.Nav.CodeAnalysis.dll";
    private const string EnvVar = "BCDEVELOPMENTTOOLSPATH";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"alcops-locator-test-{Guid.NewGuid():N}");

    // Under the current directory, so a relative path to it exists without changing the process-wide
    // current directory (the temp folder can be on another drive, where no relative path reaches it).
    private readonly string _relativeRoot = $"alcops-locator-test-{Guid.NewGuid():N}";

    private readonly string? _originalEnv = Environment.GetEnvironmentVariable(EnvVar);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(EnvVar, _originalEnv);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
        if (Directory.Exists(_relativeRoot))
            Directory.Delete(_relativeRoot, recursive: true);
    }

    /// <summary>Creates a directory tree and drops a stub marker DLL in the deepest one.</summary>
    private string CreateToolsDir(params string[] segments)
    {
        var path = Path.Combine([_root, .. segments]);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, MarkerDll), "stub");
        return path;
    }

    /// <summary>The same as <see cref="CreateToolsDir"/>, reachable by a path relative to the current directory.</summary>
    private (string Relative, string Absolute) CreateRelativeToolsDir()
    {
        Directory.CreateDirectory(_relativeRoot);
        File.WriteAllText(Path.Combine(_relativeRoot, MarkerDll), "stub");
        return (_relativeRoot, Path.Combine(Environment.CurrentDirectory, _relativeRoot));
    }

    [Fact]
    public void Resolve_ExplicitPath_AcceptsFlatDirectory()
    {
        var tools = CreateToolsDir("flat");
        Assert.Equal(tools, BcToolsLocator.ResolveToolsDirectory(tools));
    }

    [Fact]
    public void Resolve_ExplicitPath_AcceptsNupkgToolsLayout()
    {
        // The dotnet tool / nupkg layout: <root>/tools/<tfm>/any/
        var tools = CreateToolsDir("pkg", "tools", "net8.0", "any");
        Assert.Equal(tools, BcToolsLocator.ResolveToolsDirectory(Path.Combine(_root, "pkg")));
    }

    [Fact]
    public void Resolve_ExplicitPath_PrefersNet10OverNet8()
    {
        CreateToolsDir("both", "net8.0");
        var net10 = CreateToolsDir("both", "net10.0");

        Assert.Equal(net10, BcToolsLocator.ResolveToolsDirectory(Path.Combine(_root, "both")));
    }

    [Fact]
    public void Resolve_RelativeExplicitPath_GivesTheLocatorAnAbsoluteDirectory()
    {
        // AssemblyLoadContext.LoadFromAssemblyPath, which the assembly resolver calls with a path
        // under ToolsDirectory, throws for a relative path (#78).
        var (relative, absolute) = CreateRelativeToolsDir();
        File.WriteAllText(Path.Combine(absolute, "almcp.dll"), "stub");

        var locator = new BcToolsLocator(BcToolsLocator.ResolveToolsDirectory(relative, null, null));

        Assert.Equal(absolute, locator.ToolsDirectory);
        Assert.Equal(absolute, locator.AnalyzerFolder);
        Assert.Equal(Path.Combine(absolute, "almcp.dll"), locator.AlMcpPath);
    }

    [Fact]
    public void Resolve_RelativeEnvironmentVariable_GivesTheLocatorAnAbsoluteDirectory()
    {
        // The value goes in as an argument: a relative BCDEVELOPMENTTOOLSPATH in the process
        // environment would be visible to the test classes running in parallel.
        var (relative, absolute) = CreateRelativeToolsDir();

        var locator = new BcToolsLocator(BcToolsLocator.ResolveToolsDirectory(null, relative, null));

        Assert.Equal(absolute, locator.ToolsDirectory);
    }

    [Fact]
    public void Resolve_RelativeExplicitPathMissingDirectory_ErrorNamesTheAbsolutePath()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => BcToolsLocator.ResolveToolsDirectory(_relativeRoot, null, null));
        Assert.Contains(Path.Combine(Environment.CurrentDirectory, _relativeRoot), ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Resolve_BlankPath_IsTheNotFoundErrorProgramHandles(string blank)
    {
        // Path.GetFullPath throws ArgumentException for these; Program only catches InvalidOperationException.
        // The tools folder below the current directory is what a blank root would find, as a relative
        // path. Only this class probes relative to the current directory, and its tests run one by one.
        const string tfmFolder = "net10.0";
        Assert.False(Directory.Exists(tfmFolder), "The test owns this folder and deletes it.");
        try
        {
            Directory.CreateDirectory(tfmFolder);
            File.WriteAllText(Path.Combine(tfmFolder, MarkerDll), "stub");

            Assert.Throws<InvalidOperationException>(() => BcToolsLocator.ResolveToolsDirectory(blank, null, null));
            Assert.Throws<InvalidOperationException>(() => BcToolsLocator.ResolveToolsDirectory(null, blank, null));
        }
        finally
        {
            Directory.Delete(tfmFolder, recursive: true);
        }
    }

    [Fact]
    public void Resolve_ExplicitPathWithoutMarkerDll_ThrowsNamingThePath()
    {
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);

        var ex = Assert.Throws<InvalidOperationException>(() => BcToolsLocator.ResolveToolsDirectory(empty));
        Assert.Contains(empty, ex.Message);
    }

    [Fact]
    public void Resolve_ExplicitPathMissingDirectory_ErrorSaysDoesNotExist()
    {
        var missing = Path.Combine(_root, "nonexistent-explicit");

        var ex = Assert.Throws<InvalidOperationException>(
            () => BcToolsLocator.ResolveToolsDirectory(missing, null, null));
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public void Resolve_ExplicitPath_WinsOverEnvironmentVariable()
    {
        var explicitDir = CreateToolsDir("explicit");
        Environment.SetEnvironmentVariable(EnvVar, CreateToolsDir("fromenv"));

        Assert.Equal(explicitDir, BcToolsLocator.ResolveToolsDirectory(explicitDir));
    }

    [Fact]
    public void Resolve_EnvironmentVariable_WinsOverToolStoreAndExtension()
    {
        // Whatever this machine has installed, an explicit env var must take precedence.
        var envDir = CreateToolsDir("env", "net8.0");
        Environment.SetEnvironmentVariable(EnvVar, Path.Combine(_root, "env"));

        Assert.Equal(envDir, BcToolsLocator.ResolveToolsDirectory());
    }

    [Fact]
    public void Resolve_UnusableEnvironmentVariable_FallsThroughInsteadOfThrowing()
    {
        // A stale env var pointing at a directory without the DLLs must not be fatal — the
        // tool store is still worth probing.
        var stale = Path.Combine(_root, "stale");
        Directory.CreateDirectory(stale);
        Environment.SetEnvironmentVariable(EnvVar, stale);

        try
        {
            var resolved = BcToolsLocator.ResolveToolsDirectory();
            Assert.NotEqual(stale, resolved);
            Assert.True(File.Exists(Path.Combine(resolved, MarkerDll)));
        }
        catch (InvalidOperationException ex)
        {
            // No BC toolchain on this machine at all: the error must name the install command.
            Assert.Contains("dotnet tool install -g Microsoft.Dynamics.BusinessCentral.Development.Tools", ex.Message);
        }
    }

    [Fact]
    public void Resolve_EnvPointingAtMissingDirectory_ErrorSaysDoesNotExist()
    {
        var missing = Path.Combine(_root, "nonexistent");
        var noStore = Path.Combine(_root, "no-store");

        var ex = Assert.Throws<InvalidOperationException>(
            () => BcToolsLocator.ResolveToolsDirectory(null, missing, noStore));
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public void Resolve_EnvPointingAtEmptyDirectory_ErrorSaysNoDll()
    {
        var empty = Path.Combine(_root, "emptydir");
        Directory.CreateDirectory(empty);
        var noStore = Path.Combine(_root, "no-store");

        var ex = Assert.Throws<InvalidOperationException>(
            () => BcToolsLocator.ResolveToolsDirectory(null, empty, noStore));
        Assert.Contains("no Microsoft.Dynamics.Nav.CodeAnalysis.dll in the directory", ex.Message);
    }

    [Fact]
    public void Resolve_NothingInstalled_ErrorNamesEveryProbeAndTheInstallCommand()
    {
        var noStore = Path.Combine(_root, "no-store");

        var ex = Assert.Throws<InvalidOperationException>(
            () => BcToolsLocator.ResolveToolsDirectory(explicitPath: null, envPath: null, toolStoreRoot: noStore));
        Assert.Contains("--devtools-path", ex.Message);
        Assert.Contains("BCDEVELOPMENTTOOLSPATH", ex.Message);
        Assert.Contains("dotnet tool store", ex.Message);
        Assert.Contains("dotnet tool install -g Microsoft.Dynamics.BusinessCentral.Development.Tools", ex.Message);
    }

    [Fact]
    public void AnalyzerFolder_PrefersAnalyzersSubfolderWhenPresent()
    {
        var tools = CreateToolsDir("withanalyzers");
        var analyzers = Path.Combine(tools, "Analyzers");
        Directory.CreateDirectory(analyzers);

        Assert.Equal(analyzers, new BcToolsLocator(tools).AnalyzerFolder);
    }

    [Fact]
    public void AnalyzerFolder_FallsBackToFlatToolsDirectory()
    {
        var tools = CreateToolsDir("flatanalyzers");
        Assert.Equal(tools, new BcToolsLocator(tools).AnalyzerFolder);
    }

    [Fact]
    public void AlMcp_PrefersNativeLauncher()
    {
        var tools = CreateToolsDir("native");
        var nativeExe = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
            System.Runtime.InteropServices.OSPlatform.Windows) ? "almcp.exe" : "almcp";
        File.WriteAllText(Path.Combine(tools, nativeExe), "stub");
        File.WriteAllText(Path.Combine(tools, "almcp.dll"), "stub");

        var locator = new BcToolsLocator(tools);

        Assert.True(locator.HasAlMcp);
        Assert.NotNull(locator.AlMcp);
        Assert.Equal(Path.Combine(tools, nativeExe), locator.AlMcp.FileName);
        Assert.Empty(locator.AlMcp.LeadingArgs);
        Assert.Equal("native launcher", locator.AlMcp.Description);
    }

    [Fact]
    public void AlMcp_FallsBackToDotnetWhenOnlyDllShips()
    {
        var tools = CreateToolsDir("dllonly");
        File.WriteAllText(Path.Combine(tools, "almcp.dll"), "stub");

        var locator = new BcToolsLocator(tools);

        Assert.True(locator.HasAlMcp);
        Assert.NotNull(locator.AlMcp);
        Assert.EndsWith("dotnet", Path.GetFileNameWithoutExtension(locator.AlMcp.FileName));
        Assert.Single(locator.AlMcp.LeadingArgs);
        Assert.Equal(Path.Combine(tools, "almcp.dll"), locator.AlMcp.LeadingArgs[0]);
        Assert.Equal("dotnet almcp.dll", locator.AlMcp.Description);
    }

    [Fact]
    public void AlMcp_AbsentWhenNeitherShips()
    {
        var tools = CreateToolsDir("noalmcp");
        var locator = new BcToolsLocator(tools);

        Assert.False(locator.HasAlMcp);
        Assert.Null(locator.AlMcp);
    }

    [Fact]
    public void OrderByDescendingVersion_StableThenPrereleaseNumerically_JunkLast()
    {
        var input = new[] { "17.0.0", "18.0.0-preview.10", "junk", "18.0.0-preview.9", "18.0.0" };

        var result = BcToolsLocator.OrderByDescendingVersion(input, x => x).ToList();

        Assert.Equal(["18.0.0", "18.0.0-preview.10", "18.0.0-preview.9", "17.0.0", "junk"], result);
    }
}
