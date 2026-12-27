using System.Diagnostics;

namespace KHost.UserInterface.Startup;

/// <summary>Starts KHost again once this run has finished: Restart in "Close KHost?".</summary>
internal static class AppRestart
{
    /// <summary>Launches this same executable with this run's arguments.</summary>
    /// <remarks>Called after the window, the host and the instance lock are all gone, so the new launch
    /// starts clean. A launch that fails leaves KHost closed, which is what Close would have done.</remarks>
    internal static void Relaunch(IReadOnlyList<string> args)
    {
        if (Environment.ProcessPath is not { Length: > 0 } executable)
        {
            Console.Error.WriteLine("KHost could not restart: the path to its executable is unknown.");
            return;
        }

        try
        {
            Process.Start(StartInfo(executable, args, AppContext.BaseDirectory))?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Console.Error.WriteLine($"KHost could not restart: {ex.Message}");
        }
    }

    internal static ProcessStartInfo StartInfo(string executable, IReadOnlyList<string> args, string workingDirectory)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }
}
