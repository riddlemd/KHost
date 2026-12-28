using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using Microsoft.EntityFrameworkCore;
using KHost.Abstractions.Services;
using KHost.DataAccess.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.DataAccess.Services;

/// <summary>The rules over substituted services; what the initializer does to a real database is in
/// KHost.IntegrationTests (Category=Database).</summary>
public class DatabaseInitializerTests
{
    private readonly IVisualisationPlaylistService _visualizationPlaylistService = Substitute.For<IVisualisationPlaylistService>();
    private readonly IVisualiserPresetService _visualizerPresetService = Substitute.For<IVisualiserPresetService>();

    private DatabaseInitializer CreateSut(IDbContextFactory<DefaultContext>? factory = null)
        => new(
            factory!,
            NullLogger<DatabaseInitializer>.Instance,
            _visualizationPlaylistService,
            _visualizerPresetService);

    [Fact]
    public async Task EnsureShippedVisualizationPlaylistsAsync_DoesNothing_WhenBothRowsAreThere()
    {
        StubPlaylist(ShippedVisualizationPlaylists.BasicId);
        StubPlaylist(ShippedVisualizationPlaylists.AdvancedId);
        var sut = CreateSut();

        await sut.EnsureShippedVisualizationPlaylistsAsync();

        await _visualizationPlaylistService.DidNotReceive().CreateAsync(Arg.Any<VisualisationPlaylist>());
    }

    [Fact]
    public async Task EnsureShippedVisualizationPlaylistsAsync_RecreatesBasicFromTheLiveShapeScenes_WhenItIsGone()
    {
        StubPlaylist(ShippedVisualizationPlaylists.AdvancedId);
        StubLiveAmbientSet();
        var sut = CreateSut();

        await sut.EnsureShippedVisualizationPlaylistsAsync();

        await _visualizationPlaylistService.Received(1).CreateAsync(Arg.Any<VisualisationPlaylist>());
        await _visualizationPlaylistService.Received(1).CreateAsync(
            Arg.Is<VisualisationPlaylist>(p => p.Id == ShippedVisualizationPlaylists.BasicId && p.Name == "Basic Backgrounds"));
        await _visualizationPlaylistService.Received(1).ReplaceEntriesAsync(ShippedVisualizationPlaylists.BasicId,
            Arg.Is<IReadOnlyList<VisualisationEntry>>(entries => entries.Select(e => e.PresetName).SequenceEqual(new[] { "ambient-gradient", "ambient-bokeh" })));
    }

    [Fact]
    public async Task EnsureShippedVisualizationPlaylistsAsync_RecreatesAdvancedFromTheLiveShaderScenes_WhenItIsGone()
    {
        StubPlaylist(ShippedVisualizationPlaylists.BasicId);
        StubLiveAmbientSet();
        var sut = CreateSut();

        await sut.EnsureShippedVisualizationPlaylistsAsync();

        await _visualizationPlaylistService.Received(1).CreateAsync(Arg.Any<VisualisationPlaylist>());
        await _visualizationPlaylistService.Received(1).CreateAsync(
            Arg.Is<VisualisationPlaylist>(p => p.Id == ShippedVisualizationPlaylists.AdvancedId && p.Name == "Advanced Backgrounds"));
        await _visualizationPlaylistService.Received(1).ReplaceEntriesAsync(ShippedVisualizationPlaylists.AdvancedId,
            Arg.Is<IReadOnlyList<VisualisationEntry>>(entries => entries.Select(e => e.PresetName).SequenceEqual(new[] { "ambient-clouds", "ambient-nebula" })
                && entries.All(e => e.PresetSource == VisualiserPresetSource.BuiltIn)));
    }

    /// <summary>The screen draws a field scene by the name the host sends, so the advanced set must
    /// name exactly the scenes the screen draws with a shader.</summary>
    [Fact]
    public void AdvancedScenes_AreTheFieldScenesTheScreenShips()
    {
        var script = File.ReadAllText(Path.Combine(KHost.UnitTests.Domain.Services.Visualizations.VisualizerPresetServiceTests.RepositoryRoot(),
            "src", "KHost.LocalScreen", "screen-ui", "eq-visualizers.js"));
        var fields = script[script.IndexOf("const AMBIENT_FIELDS = {", StringComparison.Ordinal)..];
        fields = fields[..fields.IndexOf("\n};", StringComparison.Ordinal)];
        var names = System.Text.RegularExpressions.Regex.Matches(fields, @"^    '([^']+)':", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value);

        Assert.Equal(names, ShippedVisualizationPlaylists.AdvancedScenes);
    }

    private void StubPlaylist(Guid id)
        => _visualizationPlaylistService.ReadWithEntriesAsync(id).Returns(new VisualisationPlaylist { Id = id, Name = "Kept" });

    private void StubLiveAmbientSet()
    {
        _visualizerPresetService.ReadAll().Returns(
        [
            new VisualiserPreset { Name = "spectrum-bars", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-gradient", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-clouds", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-bokeh", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-nebula", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "retro-static", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "Rovastar - Oozing Resistance", Source = VisualiserPresetSource.Bundled },
        ]);
        _visualizationPlaylistService.CreateAsync(Arg.Any<VisualisationPlaylist>()).Returns(c => c.Arg<VisualisationPlaylist>());
    }
}
