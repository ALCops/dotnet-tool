using System.Collections.Concurrent;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace ALCops.Mcp.Tests.Parity;

/// <summary>The skip that is decided when the test runs, which xunit 2 does not have itself.</summary>
public sealed class MicrosoftSymbolsFactTests
{
    /// <summary>Xunit finds the discoverer by these two strings; the tests below make the test case themselves.</summary>
    [Fact]
    public void TheAttribute_NamesTheDiscoverer()
    {
        var discoverer = Assert.Single(
            typeof(MicrosoftSymbolsFactAttribute).GetCustomAttributesData(),
            data => data.AttributeType == typeof(XunitTestCaseDiscovererAttribute));
        var (type, assembly) = (discoverer.ConstructorArguments[0].Value, discoverer.ConstructorArguments[1].Value);

        Assert.Equal(typeof(MicrosoftSymbolsFactDiscoverer), Type.GetType($"{type}, {assembly}"));
    }

    [Fact]
    public async Task ATestWithoutItsSymbols_IsReportedAsSkipped_AndDoesNotRun()
    {
        var (summary, messages) = await RunAsync("The feed does not answer.");

        Assert.Equal((1, 1, 0), (summary.Total, summary.Skipped, summary.Failed));
        Assert.Equal("The feed does not answer.", Assert.Single(messages.OfType<ITestSkipped>()).Reason);
        Assert.Empty(messages.OfType<ITestClassConstructionStarting>());
    }

    [Fact]
    public async Task ATestWithItsSymbols_Runs()
    {
        var (summary, messages) = await RunAsync(skipReason: null);

        Assert.Equal((1, 0, 0), (summary.Total, summary.Skipped, summary.Failed));
        Assert.Single(messages.OfType<ITestPassed>());
    }

    private static async Task<(RunSummary Summary, IEnumerable<IMessageSinkMessage> Messages)> RunAsync(string? skipReason)
    {
        var asked = 0;
        using var testCase = new MicrosoftSymbolsTestCase(new NullMessageSink(), ProbeMethod(), () =>
        {
            asked++;
            return Task.FromResult(skipReason);
        });
        // What discovery does with a test case.
        Assert.Null(testCase.SkipReason);
        Assert.Equal(0, asked);

        using var bus = new RecordingBus();
        using var cts = new CancellationTokenSource();
        var summary = await testCase.RunAsync(new NullMessageSink(), bus, [], new ExceptionAggregator(), cts);
        Assert.Equal(1, asked);
        return (summary, bus.Messages);
    }

    private static TestMethod ProbeMethod()
    {
        var assembly = new TestAssembly(Reflector.Wrap(typeof(Probe).Assembly));
        var collection = new TestCollection(assembly, collectionDefinition: null, displayName: "probe");
        return new TestMethod(
            new TestClass(collection, Reflector.Wrap(typeof(Probe))),
            Reflector.Wrap(typeof(Probe).GetMethod(nameof(Probe.Passes))!));
    }

#pragma warning disable xUnit1000 // Not public on purpose: only the tests above run it.
    private sealed class Probe
    {
        [Fact]
        public void Passes()
        {
        }
    }
#pragma warning restore xUnit1000

    private sealed class RecordingBus : IMessageBus
    {
        public ConcurrentQueue<IMessageSinkMessage> Messages { get; } = [];

        public bool QueueMessage(IMessageSinkMessage message)
        {
            Messages.Enqueue(message);
            return true;
        }

        public void Dispose()
        {
        }
    }
}
