using Riftway;

namespace KHost.UserInterface.Services;

/// <summary>The OS's own open-file dialog, on the machine KHost runs on, for a full path rather than a copy.</summary>
/// <remarks>For the console window only: a browser tab may be on another machine, and the dialog would open on the
/// host's screen instead. A component asks <see cref="Microsoft.AspNetCore.Components.ComponentBase.RendererInfo"/>
/// (<see cref="ConsoleWindowRenderer"/>) before offering it.</remarks>
public interface INativeFilePicker
{
    /// <summary>The renderer name of the console window's in-process (Blazor Hybrid) components.</summary>
    const string ConsoleWindowRenderer = "WebView";

    /// <summary>Asks for one file.</summary>
    /// <returns>The chosen file's full path; null when the dialog was cancelled.</returns>
    Task<string?> PickFileAsync(OpenDialogOptions options);
}
