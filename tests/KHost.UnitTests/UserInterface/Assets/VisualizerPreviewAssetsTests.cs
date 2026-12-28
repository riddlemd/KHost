using KHost.UnitTests.Domain.Services.Visualizations;

namespace KHost.UnitTests.UserInterface.Assets;

/// <summary>The console's preview runs the screen's own visualizer and words overlay, copied into
/// its static assets by <c>copy:vendors</c>. A copy that drifts previews something the screen does
/// not draw.</summary>
public class VisualizerPreviewAssetsTests
{
    [Theory]
    [InlineData("butterchurn.min.js")]
    [InlineData("visualizer-presets.js")]
    [InlineData("eq-visualizers.js")]
    [InlineData("visualizer.js")]
    [InlineData("lyrics-overlay.js")]
    [InlineData("VISUALIZER-NOTICE.md")]
    public void ThePreviewsCopy_IsTheScreensFile(string file)
    {
        var root = VisualizerPresetServiceTests.RepositoryRoot();
        var screen = File.ReadAllBytes(Path.Combine(root, "src", "KHost.LocalScreen", "screen-ui", file));
        var console = File.ReadAllBytes(Path.Combine(root, "src", "KHost.UserInterface", "wwwroot", "js", "visualizer", file));

        Assert.True(screen.AsSpan().SequenceEqual(console),
            $"wwwroot/js/visualizer/{file} differs from screen-ui/{file}: run `npm run copy:vendors` in src/KHost.UserInterface.");
    }
}
