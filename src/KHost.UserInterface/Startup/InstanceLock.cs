using Microsoft.Extensions.Logging.Abstractions;
using Riftway;

namespace KHost.UserInterface.Startup;

/// <summary>Keeps a second launch from running alongside a live host.</summary>
internal static class InstanceLock
{
    private const string InstanceLockFileName = ".instance.lock";

    /// <summary>The exit code of a launch that stopped without starting.</summary>
    internal const int RefusedExitCode = 1;

    internal const string AlreadyRunningMessage = "Only one instance of KHost can run at a time.";

    /// <summary>Holds an exclusive handle on the lock file in <paramref name="folder"/>, or null with
    /// why this launch must stop.</summary>
    /// <remarks>Scoped to the data folder: two hosts on one library would corrupt it.</remarks>
    /// <param name="folder">The data folder.</param>
    /// <param name="refusal">Null when the lock is held; otherwise what to tell the user.</param>
    internal static FileStream? TryAcquire(string folder, out string? refusal)
    {
        var path = Path.Combine(folder, InstanceLockFileName);
        try
        {
            // FileShare.None, and the OS drops the handle even on a kill, so the lock cannot go stale.
            refusal = null;
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (UnauthorizedAccessException)
        {
            // Left by a run under another account (sudo, an elevated prompt): no other KHost holds it.
            refusal = $"KHost cannot open {path}. Delete it, or give this account access to it.";
            return null;
        }
        catch (IOException)
        {
            refusal = AlreadyRunningMessage;
            return null;
        }
    }

    /// <summary>Tells the user why this launch is stopping.</summary>
    /// <remarks>A shell launch has no console to read, so it gets a native dialog instead.</remarks>
    internal static void ReportRefusal(string message, bool headless)
    {
        if (headless)
        {
            Console.Error.WriteLine(message);
            return;
        }

        // A window-less app: the dialog is all this process shows before it exits.
        var app = RiftwayApp.Create("KHost");
        // Not the running window's profile, which that window's Chromium holds locked.
        app.SetPath("userData", Path.Combine(Path.GetTempPath(), "khost-instance-dialog"));
        app.Ready += (_, _) =>
        {
            MacDockIcon.TrySet(NullLogger.Instance);
            Dialog.ShowMessageBoxSync(new MessageBoxOptions
            {
                Type = MessageBoxType.Warning,
                Title = "KHost",
                Message = message,
                Buttons = ["OK"],
            });
            app.Quit();
        };
        app.Run();
    }
}
