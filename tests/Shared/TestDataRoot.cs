using System.Runtime.CompilerServices;
using KHost.Common.Storage;

namespace KHost.Tests.Shared;

internal static class TestDataRoot
{
    private static readonly string Parent = Path.Combine(Path.GetTempPath(), "khost-unit-tests");

    /// <summary>This test run's own folder, deleted when the run ends: put a test's loose files here.</summary>
    internal static readonly string Folder = Path.Combine(Parent, Environment.ProcessId.ToString());

    // Before any test touches AppPaths: on macOS its default is the user's real Application Support folder.
    [ModuleInitializer]
    internal static void Isolate()
    {
        Environment.SetEnvironmentVariable(AppPaths.OverrideVariable, Folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (Directory.Exists(Folder))
                    Directory.Delete(Folder, recursive: true);
                // The shared parent goes too, once no other run is using it.
                if (Directory.Exists(Parent) && !Directory.EnumerateFileSystemEntries(Parent).Any())
                    Directory.Delete(Parent);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}
