using System.Runtime.CompilerServices;
using DiffEngine;

namespace ALCops.Mcp.Tests;

/// <summary>
/// The Verify settings every snapshot test shares, set once per test run. How to accept a changed
/// snapshot is in <c>tests/README.md</c>.
/// </summary>
internal static class VerifySetup
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // A failing test reports both texts in its message; it never opens a diff tool on the desktop.
        DiffRunner.Disabled = true;

        // A snapshot lives next to its test. The CI version matrix runs the prebuilt test folder without the
        // sources, so there the copy in the output folder is compared (same relative path, see the csproj).
        Verifier.DerivePathInfo((sourceFile, projectDirectory, type, method) =>
        {
            var directory = Path.GetDirectoryName(sourceFile)!;
            if (!Directory.Exists(directory))
            {
                directory = Path.Combine(AppContext.BaseDirectory, Path.GetRelativePath(projectDirectory, directory));
            }

            return new PathInfo(directory, type.Name, method.Name);
        });
    }
}
