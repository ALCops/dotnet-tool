using System.Reflection;

/// <summary>
/// Writes one line to stderr for every assembly the process loads: the prefix <c>ALCOPS-LOADPROBE</c>, the simple
/// name, the version and the path, separated by tabs. The runtime runs it before <c>Main</c> when
/// <c>DOTNET_STARTUP_HOOKS</c> names this DLL, and wants exactly this class name, outside a namespace.
/// <para>When <c>ALCOPS_LOADPROBE_STDOUT</c> is set, it also writes that text to <see cref="Console.Out"/>, without a
/// line end, once the process loads the MCP SDK: after the start of <c>Main</c>, before the server runs.</para>
/// <para>When <c>ALCOPS_LOADPROBE_LOCK_STDERR</c> is set, it also runs <see cref="WriteWhileStderrIsLocked"/> at that
/// moment.</para>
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
        {
            Console.Out.Write(Environment.GetEnvironmentVariable("ALCOPS_LOADPROBE_STDOUT"));
            if (Environment.GetEnvironmentVariable("ALCOPS_LOADPROBE_LOCK_STDERR") is not null)
                WriteWhileStderrIsLocked();
        }

        Console.Error.WriteLine($"ALCOPS-LOADPROBE\t{name.Name}\t{name.Version}\t{Uri.EscapeDataString(assembly.Location)}");
    }

    /// <summary>
    /// Holds the lock of <see cref="Console.Error"/>, as a thread does that is writing a log line. Meanwhile another
    /// thread writes <c>ALCOPS-LOADPROBE-OUT</c> to <see cref="Console.Out"/>, and then this one writes
    /// <c>ALCOPS-LOADPROBE-ERROR</c> to <see cref="Console.Error"/>. The wait has a limit, so a writer that needs the
    /// lock shows as the wrong order on Windows, and as a process that hangs on Linux and macOS.
    /// </summary>
    private static void WriteWhileStderrIsLocked()
    {
        lock (Console.Error)
        {
            var writer = new Thread(() => Console.Out.WriteLine("ALCOPS-LOADPROBE-OUT")) { IsBackground = true };
            writer.Start();
            writer.Join(TimeSpan.FromSeconds(10));
            Console.Error.WriteLine("ALCOPS-LOADPROBE-ERROR");
        }
    }
}
