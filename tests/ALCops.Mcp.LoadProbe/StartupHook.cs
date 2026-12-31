using System.Reflection;

/// <summary>
/// Writes one line to stderr for every assembly the process loads: the prefix <c>ALCOPS-LOADPROBE</c>, the simple
/// name, the version and the path, separated by tabs. The runtime runs it before <c>Main</c> when
/// <c>DOTNET_STARTUP_HOOKS</c> names this DLL, and wants exactly this class name, outside a namespace.
/// <para>When <c>ALCOPS_LOADPROBE_STDOUT</c> is set, it also writes that text to <see cref="Console.Out"/>, without a
/// line end, once the process loads the MCP SDK: after the start of <c>Main</c>, before the server runs.</para>
/// </summary>
internal static class StartupHook
{
    public static void Initialize()
    {
        // Subscribed first: an assembly loaded in between is reported twice instead of not at all.
        AppDomain.CurrentDomain.AssemblyLoad += (_, args) => Report(args.LoadedAssembly);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            Report(assembly);
    }

    private static void Report(Assembly assembly)
    {
        // An assembly without a file, such as a generated one, has nothing to report.
        if (assembly.IsDynamic || assembly.Location.Length == 0)
            return;

        // The path is escaped to ASCII, so it does not depend on the encoding of the console.
        var name = assembly.GetName();
        if (name.Name == "ModelContextProtocol")
            Console.Out.Write(Environment.GetEnvironmentVariable("ALCOPS_LOADPROBE_STDOUT"));
        Console.Error.WriteLine($"ALCOPS-LOADPROBE\t{name.Name}\t{name.Version}\t{Uri.EscapeDataString(assembly.Location)}");
    }
}
