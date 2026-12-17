using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.BreakMusic;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.BreakMusic;

// An ad's voiceover loads into the background channel the library bed plays on. Whatever the bed
// does about it, the voiceover must be heard.
public class BreakMusicServiceVoiceoverTests : IDisposable
{
    private readonly IBreakMusicProvider _provider = Substitute.For<IBreakMusicProvider, IPlaysOnTheBackgroundChannel>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly BreakMusicService _service;

    public BreakMusicServiceVoiceoverTests()
    {
        _provider.SourceName.Returns(nameof(LibraryBreakMusicProvider));
        _provider.DisplayName.Returns("Library");
        _provider.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _provider.MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _venues.ReadSelectedVenueAsync().Returns(Task.FromResult<Venue?>(
            new Venue { Name = "Test", Settings = new Venue.VenueSettings { BreakMusicDuringSong = BreakMusicDuringSong.KeepPlayingSilent } }));

        var options = new TestOptionsMonitor<BreakMusicService.ServiceOptions>(new BreakMusicService.ServiceOptions());
        _service = new BreakMusicService(NullLogger<BreakMusicService>.Instance, [_provider], options, _broker, _venues, _flash);
    }

    public void Dispose()
    {
        _service.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>The bed was kept playing silent under the song; the gap's ad has a voiceover, so the
    /// bed is stopped, and that stop fails. The channel is still muted, and the voiceover loads into
    /// it next: its level is put back, or the whole ad plays at nothing.</summary>
    [Fact]
    public async Task ABedMutedForTheSong_WhoseStopFails_DoesNotLeaveTheVoiceoverMuted()
    {
        await _service.InitializeAsync();
        await _service.StartAsync();
        await _service.SuspendAsync();
        await _provider.Received(1).MuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        _provider.StopAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new InvalidOperationException("screen gone"));

        await _service.SuspendForBackgroundAudioAsync();

        await _provider.Received(1).UnmuteAsync(TimeSpan.Zero, Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Stopped, _service.State);   // as before: shown Stopped, the host warned
        _flash.Received(1).Show(Arg.Any<string>(), FlashType.Warning);
    }

    /// <summary>Control: the stop works, which puts the level back itself; nothing is unmuted.</summary>
    [Fact]
    public async Task ABedMutedForTheSong_StoppedForTheVoiceover_IsNotUnmuted()
    {
        await _service.InitializeAsync();
        await _service.StartAsync();
        await _service.SuspendAsync();

        await _service.SuspendForBackgroundAudioAsync();

        await _provider.DidNotReceive().UnmuteAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        Assert.Equal(BreakMusicState.Suspended, _service.State);
    }
}
