using Riftway;

namespace KHost.UserInterface.Services;

public sealed class NativeFilePicker : INativeFilePicker
{
    public async Task<string?> PickFileAsync(OpenDialogOptions options)
    {
        // The window the click came from is the focused one; owned by it, the dialog stays on top of it.
        var result = await Dialog.ShowOpenDialogAsync(BrowserWindow.GetFocusedWindow(), options);
        return result.Canceled || result.FilePaths.Count == 0 ? null : result.FilePaths[0];
    }
}
