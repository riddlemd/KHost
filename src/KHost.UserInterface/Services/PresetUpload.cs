using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Visualizations;

namespace KHost.UserInterface.Services;

/// <summary>Takes a browser-uploaded visualizer preset: opening the upload and saving it fail for
/// different reasons, and each gets its own message.</summary>
internal static class PresetUpload
{
    /// <param name="open">Opens the upload; its <see cref="IOException"/> is the browser's refusal
    /// of a file over the limit.</param>
    public static async Task<VisualiserPresetImport> ImportAsync(IVisualiserPresetService presets, string fileName, Func<Stream> open)
    {
        Stream stream;
        try
        {
            stream = open();
        }
        catch (IOException)
        {
            return new VisualiserPresetImport { Error = $"That file is over {VisualizerPresetService.MaxBytes / 1024} KB, far larger than any preset." };
        }

        await using (stream)
            return await presets.ImportAsync(fileName, stream);
    }
}
