using System.ComponentModel;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace ALCops.Mcp.Tests.Parity;

/// <summary>A parity test that needs <c>alc</c> and the symbols of Microsoft's apps.</summary>
[XunitTestCaseDiscoverer($"ALCops.Mcp.Tests.Parity.{nameof(MicrosoftSymbolsFactDiscoverer)}", "ALCops.Mcp.Tests")]
internal sealed class MicrosoftSymbolsFactAttribute : FactAttribute
{
    public MicrosoftSymbolsFactAttribute() => Skip = ParityPrerequisites.AlcSkipReason;
}

internal sealed class MicrosoftSymbolsFactDiscoverer(IMessageSink diagnosticMessageSink) : IXunitTestCaseDiscoverer
{
    public IEnumerable<IXunitTestCase> Discover(
        ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute) =>
        [new MicrosoftSymbolsTestCase(diagnosticMessageSink, testMethod)];
}

/// <summary>
/// Asks for the symbols when the test runs, and then skips it when they are not available. Xunit 2 takes a skip only from
/// the attribute, whose constructor runs at every discovery: a filtered run, <c>dotnet test --list-tests</c> and an IDE
/// that looks for tests would wait for the download as well.
/// </summary>
internal sealed class MicrosoftSymbolsTestCase : XunitTestCase
{
    private readonly Func<Task<string?>> _findSkipReason = ParityPrerequisites.SymbolsSkipReasonAsync;

    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete("Called by the deserializer.")]
    public MicrosoftSymbolsTestCase()
    {
    }

    /// <summary><paramref name="findSkipReason"/> is for the tests of this class.</summary>
    public MicrosoftSymbolsTestCase(
        IMessageSink diagnosticMessageSink, ITestMethod testMethod, Func<Task<string?>>? findSkipReason = null)
        : base(diagnosticMessageSink, TestMethodDisplay.ClassAndMethod, TestMethodDisplayOptions.None, testMethod) =>
        _findSkipReason = findSkipReason ?? _findSkipReason;

    public override async Task<RunSummary> RunAsync(
        IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments,
        ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
    {
        SkipReason ??= await _findSkipReason();
        return await base.RunAsync(
            diagnosticMessageSink, messageBus, constructorArguments, aggregator, cancellationTokenSource);
    }
}
