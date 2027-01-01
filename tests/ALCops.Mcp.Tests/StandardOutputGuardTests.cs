using ALCops.Mcp.Tests.Spikes;
using Xunit;

namespace ALCops.Mcp.Tests;

/// <summary>
/// Stdout is the JSON-RPC channel of the server, and the BC compiler writes to <see cref="Console.Out"/>: its
/// package reader prints <c>AL1023</c> with two stack traces when it cannot read a package (issue #124).
/// </summary>
public sealed class StandardOutputGuardTests
{
    /// <summary>
    /// The compiler finds the package by its manifest and then cannot open the symbols, because the header of that
    /// one ZIP entry is damaged. A package that is empty, truncated or locked, or has no or unreadable symbols, does
    /// not make it print.
    /// </summary>
    [AlCompilerFact]
    public async Task BuiltTool_PackageWithDamagedSymbols_KeepsTheCompilersOutputOffStdout()
    {
        var project = TestAnalyzers.CopyFixtureWithAnalyzers("DependencyConsumer", "alcops-stdout-test");
        try
        {
            var package = Path.Combine(project, ".alpackages", "ALCops_Dependency_1.0.0.0.app");
            Directory.CreateDirectory(Path.GetDirectoryName(package)!);
            Assert.Empty(await AlCompiler.CompileAsync(TestAnalyzers.GetFixturePath("Dependency"), package));
            await DamageSymbolsAsync(package);

            var run = await BuiltTool.RunAsync(AlMcpFixture.BcToolsPath!,
            [
                ("tools/call", new
                {
                    name = "get_fixes",
                    arguments = new
                    {
                        projectPath = project,
                        filePath = Path.Combine(project, "ConsumerMgt.al"),
                        diagnosticId = "LC0020",
                        line = 1,
                        column = 1,
                    },
                }),
            ]);

            BuiltTool.AssertOnlyProtocolOnStdout(run);

            // The control: the compiler did print, and what it printed is in the log.
            Assert.Contains(StandardOutputGuard.Prefix + "AL1023 Exception: ", run.StandardError, StringComparison.Ordinal);
            Assert.Contains(StandardOutputGuard.Prefix + "AL1023 Stack: ", run.StandardError, StringComparison.Ordinal);
        }
        finally
        {
            TestAnalyzers.TryDeleteDirectory(project);
        }
    }

    [AlMcpFact]
    public async Task BuiltTool_UnfinishedLine_IsInTheLogAfterANormalStop()
    {
        var run = await BuiltTool.RunAsync(AlMcpFixture.BcToolsPath!, [], new Dictionary<string, string>
        {
            ["DOTNET_STARTUP_HOOKS"] = BuiltTool.LoadProbe,
            ["ALCOPS_LOADPROBE_STDOUT"] = "unfinished",
        });

        BuiltTool.AssertOnlyProtocolOnStdout(run);
        Assert.Contains(StandardOutputGuard.Prefix + "unfinished", run.StandardError, StringComparison.Ordinal);
    }

    /// <summary>
    /// On Linux and macOS every write to stderr takes the lock of <see cref="Console.Out"/>, also one that already
    /// holds the lock of <see cref="Console.Error"/>. So a write to <see cref="Console.Out"/> that waits for the lock
    /// of <see cref="Console.Error"/> is a deadlock there. The order of the lines shows that wait on Windows too.
    /// </summary>
    [AlMcpFact]
    public async Task BuiltTool_LineWhileAnotherThreadHoldsStderr_DoesNotWaitForIt()
    {
        var run = await BuiltTool.RunAsync(AlMcpFixture.BcToolsPath!, [], new Dictionary<string, string>
        {
            ["DOTNET_STARTUP_HOOKS"] = BuiltTool.LoadProbe,
            ["ALCOPS_LOADPROBE_LOCK_STDERR"] = "1",
        });

        BuiltTool.AssertOnlyProtocolOnStdout(run);
        var written = run.StandardError.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.EndsWith("ALCOPS-LOADPROBE-OUT", StringComparison.Ordinal)
                || line.EndsWith("ALCOPS-LOADPROBE-ERROR", StringComparison.Ordinal));
        Assert.Equal([StandardOutputGuard.Prefix + "ALCOPS-LOADPROBE-OUT", "ALCOPS-LOADPROBE-ERROR"], written);
    }

    [Fact]
    public void Write_PutsThePrefixBeforeEveryLine()
    {
        using var stderr = new StringWriter { NewLine = "\n" };
        using var guard = new StandardOutputGuard(stderr);

        guard.Write("one");
        guard.Write(' ');
        guard.WriteLine("line");
        guard.WriteLine("two\nlines");
        guard.Write("{0}\r\n", "Windows");
        guard.WriteLine();

        Assert.Equal("stdout> one line\nstdout> two\nstdout> lines\nstdout> Windows\nstdout> \n", stderr.ToString());
    }

    /// <summary>Otherwise a log line of another thread could end up in the middle of it.</summary>
    [Fact]
    public void Write_HoldsAnUnfinishedLineUntilFlush()
    {
        using var stderr = new StringWriter { NewLine = "\n" };
        using var guard = new StandardOutputGuard(stderr);

        guard.Write("unfinished");
        Assert.Empty(stderr.ToString());

        guard.Flush();
        guard.Flush();
        Assert.Equal("stdout> unfinished\n", stderr.ToString());
    }

    [Fact]
    public void Write_TargetIsClosed_DoesNotThrow()
    {
        using var stderr = new StreamWriter(new ClosedStream()) { AutoFlush = true };
        using var guard = new StandardOutputGuard(stderr);

        guard.WriteLine("line");
        guard.Write("unfinished");
        guard.Flush();
    }

    /// <summary>
    /// Clears the signature of the local header of <c>SymbolReference.json</c>, which is 30 bytes before the name.
    /// The first occurrence of the name is that header, the second one the ZIP's directory, which stays intact.
    /// </summary>
    internal static async Task DamageSymbolsAsync(string package)
    {
        var bytes = await File.ReadAllBytesAsync(package);
        var signature = bytes.AsMemory(bytes.AsSpan().IndexOf("SymbolReference.json"u8) - 30, 4);
        Assert.True(signature.Span.SequenceEqual("PK\u0003\u0004"u8), $"{package} is not laid out as expected.");
        signature.Span.Clear();
        await File.WriteAllBytesAsync(package, bytes);
    }

    private sealed class ClosedStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("closed");

        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("closed");
    }
}
