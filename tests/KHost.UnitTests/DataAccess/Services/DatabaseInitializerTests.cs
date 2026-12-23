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
    private readonly IVisualisationPlaylistService _visualisationPlaylistService = Substitute.For<IVisualisationPlaylistService>();
    private readonly IVisualiserPresetService _visualiserPresetService = Substitute.For<IVisualiserPresetService>();

    private DatabaseInitializer CreateSut(IDbContextFactory<DefaultContext>? factory = null)
        => new(
            factory!,
            NullLogger<DatabaseInitializer>.Instance,
            _visualisationPlaylistService,
            _visualiserPresetService);

    [Fact]
    public async Task EnsureShippedVisualisationPlaylistsAsync_DoesNothing_WhenBothRowsAreThere()
    {
        StubPlaylist(ShippedVisualisationPlaylists.BasicId);
        StubPlaylist(ShippedVisualisationPlaylists.AdvancedId);
        var sut = CreateSut();

        await sut.EnsureShippedVisualisationPlaylistsAsync();

        await _visualisationPlaylistService.DidNotReceive().CreateAsync(Arg.Any<VisualisationPlaylist>());
    }

    [Fact]
    public async Task EnsureShippedVisualisationPlaylistsAsync_RecreatesBasicFromTheLiveShapeScenes_WhenItIsGone()
    {
        StubPlaylist(ShippedVisualisationPlaylists.AdvancedId);
        StubLiveAmbientSet();
        var sut = CreateSut();

        await sut.EnsureShippedVisualisationPlaylistsAsync();

        await _visualisationPlaylistService.Received(1).CreateAsync(Arg.Any<VisualisationPlaylist>());
        await _visualisationPlaylistService.Received(1).CreateAsync(
            Arg.Is<VisualisationPlaylist>(p => p.Id == ShippedVisualisationPlaylists.BasicId && p.Name == "Basic Backgrounds"));
        await _visualisationPlaylistService.Received(1).ReplaceEntriesAsync(ShippedVisualisationPlaylists.BasicId,
            Arg.Is<IReadOnlyList<VisualisationEntry>>(entries => entries.Select(e => e.PresetName).SequenceEqual(new[] { "ambient-gradient", "ambient-bokeh" })));
    }

    [Fact]
    public async Task EnsureShippedVisualisationPlaylistsAsync_RecreatesAdvancedFromTheLiveShaderScenes_WhenItIsGone()
    {
        StubPlaylist(ShippedVisualisationPlaylists.BasicId);
        StubLiveAmbientSet();
        var sut = CreateSut();

        await sut.EnsureShippedVisualisationPlaylistsAsync();

        await _visualisationPlaylistService.Received(1).CreateAsync(Arg.Any<VisualisationPlaylist>());
        await _visualisationPlaylistService.Received(1).CreateAsync(
            Arg.Is<VisualisationPlaylist>(p => p.Id == ShippedVisualisationPlaylists.AdvancedId && p.Name == "Advanced Backgrounds"));
        await _visualisationPlaylistService.Received(1).ReplaceEntriesAsync(ShippedVisualisationPlaylists.AdvancedId,
            Arg.Is<IReadOnlyList<VisualisationEntry>>(entries => entries.Select(e => e.PresetName).SequenceEqual(new[] { "ambient-clouds", "ambient-nebula" })
                && entries.All(e => e.PresetSource == VisualiserPresetSource.BuiltIn)));
    }

    /// <summary>The screen draws a field scene by the name the host sends, so the advanced set must
    /// name exactly the scenes the screen draws with a shader.</summary>
    [Fact]
    public void AdvancedScenes_AreTheFieldScenesTheScreenShips()
    {
        var script = File.ReadAllText(Path.Combine(KHost.UnitTests.Domain.Services.Visualisations.VisualiserPresetServiceTests.RepositoryRoot(),
            "src", "KHost.LocalScreen", "screen-ui", "eq-visualisers.js"));
        var fields = script[script.IndexOf("const AMBIENT_FIELDS = {", StringComparison.Ordinal)..];
        fields = fields[..fields.IndexOf("\n};", StringComparison.Ordinal)];
        var names = System.Text.RegularExpressions.Regex.Matches(fields, @"^    '([^']+)':", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value);

        Assert.Equal(names, ShippedVisualisationPlaylists.AdvancedScenes);
    }

    private void StubPlaylist(Guid id)
        => _visualisationPlaylistService.ReadWithEntriesAsync(id).Returns(new VisualisationPlaylist { Id = id, Name = "Kept" });

    private void StubLiveAmbientSet()
    {
        _visualiserPresetService.ReadAll().Returns(
        [
            new VisualiserPreset { Name = "spectrum-bars", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-gradient", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-clouds", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-bokeh", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "ambient-nebula", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "retro-static", Source = VisualiserPresetSource.BuiltIn },
            new VisualiserPreset { Name = "Rovastar - Oozing Resistance", Source = VisualiserPresetSource.Bundled },
        ]);
        _visualisationPlaylistService.CreateAsync(Arg.Any<VisualisationPlaylist>()).Returns(c => c.Arg<VisualisationPlaylist>());
    }
}
