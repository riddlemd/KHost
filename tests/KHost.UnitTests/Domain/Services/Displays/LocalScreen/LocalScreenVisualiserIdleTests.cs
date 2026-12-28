using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Visualisations;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

/// <summary>How <see cref="LocalScreenVisualiser"/> picks the idle screen's entry: never a video nor a
/// preset that is gone, the same one for the whole idle stretch, the next one after a song or an ad.</summary>
public class LocalScreenVisualiserIdleTests
{
    private static readonly Guid PlaylistId = Guid.NewGuid();

    private readonly IVisualisationPlaylistRepository _playlists = Substitute.For<IVisualisationPlaylistRepository>();
    private readonly IVisualiserPresetService _presets = Substitute.For<IVisualiserPresetService>();
    private readonly IOptionsMonitor<HlsMediaStreamService.ServiceOptions> _streamOptions = Substitute.For<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>();
    private readonly ISongLevelsService _levels = Substitute.For<ISongLevelsService>();
    private readonly Venue.VenueSettings _settings = new() { IdleScreen = IdleScreen.Visualization, IdleVisualisationPlaylistId = PlaylistId };
    private readonly List<IScreenCommand> _sent = [];
    private readonly VisualisationPlaylist _playlist = new()
    {
        Id = PlaylistId,
        Name = "Lobby",
        Entries =
        [
            new() { PresetName = "Idle A" },
            new() { PresetName = "Idle B" },
            new() { PresetName = "Idle C" },
        ],
    };
    private readonly LocalScreenVisualiser _visualiser;

    public LocalScreenVisualiserIdleTests()
    {
        _playlists.ReadWithEntriesAsync(PlaylistId).Returns(_ => _playlist);
        _playlists.ReadAsync(PlaylistId).Returns(_ => _playlist);
        _presets.ReadAll().Returns([]);
        _streamOptions.CurrentValue.Returns(new HlsMediaStreamService.ServiceOptions { BaseAddress = "http://host:5251/" });

        var services = new ServiceCollection()
            .AddSingleton(_levels)
            .AddSingleton<IVisualisationPlaylistService>(new VisualisationPlaylistService(
                NullLogger<VisualisationPlaylistService>.Instance, _playlists, new MessageBroker(NullLogger<MessageBroker>.Instance), new Random(1)))
            .AddSingleton(_presets)
            .AddSingleton(_streamOptions)
            .BuildServiceProvider();

        _visualiser = new LocalScreenVisualiser(
            NullLogger.Instance, services,
            command => { _sent.Add(command); return Task.FromResult(true); },
            _ => null,
            () => Task.FromResult<Venue.VenueSettings?>(_settings));
    }

    private Task<bool> SendIdleAsync() => _visualiser.SendIdleAsync(() => Task.FromResult<Venue.VenueSettings?>(_settings));

    private SetVisualiserCommand Last() => _sent.OfType<SetVisualiserCommand>().Last();

    [Fact]
    public async Task SendIdleAsync_AVideoEntry_IsPassedOver()
    {
        _playlist.Entries[0].PresetSource = VisualiserPresetSource.Video;
        _playlist.Entries[0].VideoMediaId = Guid.NewGuid();

        Assert.True(await SendIdleAsync());

        Assert.Equal("Idle B", Last().PresetName);
        Assert.Null(Last().VideoUrl);
    }

    [Fact]
    public async Task SendIdleAsync_AnImportedPresetThatIsGone_IsPassedOver()
    {
        _playlist.Entries[0].PresetSource = VisualiserPresetSource.Imported;

        Assert.True(await SendIdleAsync());

        Assert.Equal("Idle B", Last().PresetName);
    }

    [Fact]
    public async Task SendIdleAsync_NothingDrawable_SendsTheVisualiserOff_AndAnswersFalse()
    {
        foreach (var entry in _playlist.Entries)
        {
            entry.PresetSource = VisualiserPresetSource.Video;
            entry.VideoMediaId = Guid.NewGuid();
        }

        Assert.False(await SendIdleAsync());

        Assert.False(Last().Enabled);
    }

    [Theory]
    [InlineData(IdleScreen.PlaceholderImage)]
    [InlineData(IdleScreen.Blank)]
    public async Task SendIdleAsync_AnotherChoiceThanVisualization_SendsTheVisualiserOff_AndAnswersFalse(IdleScreen choice)
    {
        _settings.IdleScreen = choice;

        Assert.False(await SendIdleAsync());

        Assert.False(Assert.Single(_sent.OfType<SetVisualiserCommand>()).Enabled);
    }

    [Fact]
    public async Task SendIdleAsync_Again_KeepsTheSameEntry()
    {
        await SendIdleAsync();

        await SendIdleAsync();

        Assert.Equal(["Idle A", "Idle A"], _sent.OfType<SetVisualiserCommand>().Select(c => c.PresetName));
    }

    [Fact]
    public async Task SendIdleAsync_AfterLeaveIdle_TakesTheNextEntry()
    {
        await SendIdleAsync();

        _visualiser.LeaveIdle();
        await SendIdleAsync();

        Assert.Equal("Idle B", Last().PresetName);
    }

    [Fact]
    public async Task SendIdleAsync_TheKeptEntryRemoved_TakesTheNextEntry()
    {
        await SendIdleAsync();

        _playlist.Entries.RemoveAt(0);
        await SendIdleAsync();

        Assert.Equal("Idle B", Last().PresetName);
    }

    [Fact]
    public async Task SendIdleAsync_DropsTheLastSongsLevels()
    {
        await SendIdleAsync();

        _levels.Received(1).Clear();
    }
}
