using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

// One type per way to reference the MCP SDK, for EngineBoundaryTests.Scan_FindsEveryKindOfReference. The members are
// abstract where only the signature is probed, so that no method body gives the reference away.
namespace ALCops.Mcp.Tests.Architecture.Probes;

internal static class CleanProbe
{
    public static object Create() => new List<string>();
}

internal abstract class BaseTypeProbe : McpServerTool;

internal interface IInterfaceProbe : IMcpServerPrimitive;

internal interface IConstraintProbe<T> where T : McpServerTool;

[McpServerToolType]
internal static class AttributeProbe;

internal static class FieldProbe
{
#pragma warning disable CS0649 // Never assigned: an initializer would put the reference in a method body too.
    public static CallToolResult? Value;
#pragma warning restore CS0649
}

internal interface IPropertyProbe
{
    CallToolResult Value { get; }
}

internal interface IParameterProbe
{
    void Accept(CallToolResult value);
}

internal interface IGenericArgumentProbe
{
    Task<IReadOnlyList<CallToolResult[]>> GetAsync();
}

internal static class MethodBodyProbe
{
    public static object Create() => new CallToolResult();
}

/// <summary>The type is only in the signature of the local: the field belongs to another type.</summary>
internal static class LocalProbe
{
    public static void Run()
    {
        var value = FieldProbe.Value;
        Console.WriteLine(value);
        Console.WriteLine(value);
    }
}

internal static class GenericTypeProbe
{
    public static object Create() => new List<CallToolResult>();
}

internal static class MethodConstraintProbe
{
    public static void Run<T>() where T : McpServerTool
    {
    }
}

internal static class GenericCallProbe
{
    public static object Create() => Array.Empty<CallToolResult>();
}

internal static class CatchProbe
{
    public static bool Succeeds(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (McpException)
        {
            return false;
        }
    }
}

internal static class LambdaProbe
{
    public static Func<object> Create() => () => new CallToolResult();
}

internal static class NestedTypeProbe
{
    internal interface INested
    {
        CallToolResult Value { get; }
    }
}

/// <summary>The extension class is in a Microsoft namespace, but in the SDK's assembly.</summary>
internal static class ForeignNamespaceProbe
{
    public static object Add(IServiceCollection services) => services.AddMcpServer();
}
