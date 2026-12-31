using Xunit;

namespace ALCops.Mcp.Tests.Contracts;

/// <summary>
/// The tests that create the native tools, one class at a time. Two threads that create a tool for the same
/// method at the same moment can both publish the services (<c>analyzerResolver</c>, <c>codeFixRunner</c>) as
/// input parameters: Microsoft.Extensions.AI 10.3 looks the excluded parameters up by <c>ParameterInfo</c>
/// reference, and the runtime can hand out two sets of those while its cache is filled. The server creates its
/// tools once, so only the tests can hit it.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ToolContractCollection
{
    public const string Name = "Tool contracts";
}
