using ALCops.Engine.Services;
using ALCops.Mcp;
using ALCops.Mcp.Proxy;

// Stdout is the JSON-RPC channel, and code in this process writes to Console.Out: the BC compiler prints
// AL1023 and two stack traces when it cannot read a package. So before anything else, send that to stderr.
StandardOutputGuard.Install();

// Parse our own CLI args (consumed here, not passed to the host builder).
var options = ProxyOptions.Parse(args);

// Resolve BC DevTools before anything else — this registers the assembly resolver that every BC
// type depends on. The DLLs are deliberately not in our output directory, so nothing referencing
// Nav.CodeAnalysis may be JIT'd before this line.
BcToolsLocator toolsLocator;
try
{
    toolsLocator = BcToolsLocator.ResolveAndRegister(options.DevToolsPath);
}
catch (InvalidOperationException ex)
{
    // Nothing works without the toolchain, and a stack trace would only bury the fix.
    Console.Error.WriteLine(ex.Message);
    return 1;
}

// Host setup is in a separate method to ensure the assembly resolver is registered
// before JIT compilation encounters types that reference Nav.CodeAnalysis.
try
{
    await McpHost.RunAsync(args, toolsLocator, options);
}
finally
{
    // The guard holds a line until it is complete; do not lose the last one.
    Console.Out.Flush();
}

return 0;
