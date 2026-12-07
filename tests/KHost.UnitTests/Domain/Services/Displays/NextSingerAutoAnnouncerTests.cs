using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Displays;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services.Displays;

/// <summary>Edit Venue → "Up next" card → "Put who is up on the screens by itself": 5 seconds after a
/// singer's song ends, or after the ads that follow it, the card goes up as if the host pressed the button.</summary>
public class NextSingerAutoAnnouncerTests : IDisposable
{
    private static readonly TimeSpan Wait = NextSingerAutoAnnouncer.Wait;

    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly INextSingerCardService _card = Substitute.For<INextSingerCardService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new();
    private readonly Performance _song = new() { SingerId = Guid.NewGuid(), MediaId = Guid.NewGuid() };
    private NextSingerAutoAnnouncer? _announcer;

    public NextSingerAutoAnnouncerTests()
    {
        TurnedOn(true);
        _card.AnnounceAsync(Arg.Any<CancellationToken>()).Returns(true);
    }

    public void Dispose() => _announcer?.Dispose();

    private NextSingerAutoAnnouncer Announcer()
        => _announcer ??= new NextSingerAutoAnnouncer(
            NullLogger<NextSingerAutoAnnouncer>.Instance, _broker, _venues, _card,
            new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), _time);

    private void TurnedOn(bool on)
        => _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { AutoAnnounceNextSinger = on },
        });

    private async Task Now(Performance? performance, bool ad = false)
    {
        Announcer();
        _playback.CurrentPerformance.Returns(performance);
        _playback.IsPlayingAd.Returns(ad);
        await _broker.PublishAsync(new PlaybackChanged());
    }

    private async Task Pass(TimeSpan time)
    {
        _time.Advance(time);
        await Announcer().SettledAsync();
    }

    private async Task SongEnded()
    {
        await Now(_song);
        await Now(null);
    }

    private void Announced(int times) => _card.Received(times).AnnounceAsync(Arg.Any<CancellationToken>());

    [Fact]
    public void Setting_IsOffByDefault() => Assert.False(new Venue.VenueSettings().AutoAnnounceNextSinger);

    [Fact]
    public async Task FiveSecondsAfterASongEnds_TheCardGoesUp()
    {
        await SongEnded();

        await Pass(Wait - TimeSpan.FromMilliseconds(100));
        Announced(0);

        await Pass(TimeSpan.FromMilliseconds(100));
        Announced(1);
    }

    [Fact]
    public async Task OnlyOnce_PerSong()
    {
        await SongEnded();
        await Pass(Wait);
        await Pass(Wait * 10);
        await Now(null);
        await Pass(Wait * 2);

        Announced(1);
    }

    [Fact]
    public async Task WithTheSettingOff_NothingGoesUp()
    {
        TurnedOn(false);

        await SongEnded();
        await Pass(Wait * 2);

        Announced(0);
    }

    [Fact]
    public async Task AnAdAfterTheSong_IsWaitedFor_ThenFiveSecondsMore()
    {
        await SongEnded();
        await Now(null, ad: true);

        await Pass(Wait * 6);
        Announced(0);

        await Now(null, ad: false);
        await Pass(Wait - TimeSpan.FromMilliseconds(100));
        Announced(0);
        await Pass(TimeSpan.FromMilliseconds(100));
        Announced(1);
    }

    [Fact]
    public async Task TheNextSongStartedWithinFiveSeconds_PutsNothingUp()
    {
        await SongEnded();
        await Pass(TimeSpan.FromSeconds(2));
        await Now(new Performance { SingerId = Guid.NewGuid(), MediaId = Guid.NewGuid() });

        await Pass(Wait * 2);

        Announced(0);
    }

    [Fact]
    public async Task ACardTheHostAlreadyPutUp_IsLeftAlone()
    {
        _card.IsAnnounced.Returns(true);

        await SongEnded();
        await Pass(Wait * 2);

        Announced(0);
    }

    /// <summary>Only the end of a singer's song arms it: an ad ending on its own, or the console just
    /// opening between songs, puts nothing up.</summary>
    [Fact]
    public async Task WithoutASongEnding_NothingGoesUp()
    {
        await Now(null, ad: true);
        await Now(null);
        await Pass(Wait * 2);

        Announced(0);
    }

    [Fact]
    public async Task APauseOrSeekDuringASong_PutsNothingUp()
    {
        await Now(_song);
        await Now(_song);
        await Pass(Wait * 2);

        Announced(0);
    }

    [Fact]
    public async Task TheSettingIsReadWhenTheWaitIsUp()
    {
        TurnedOn(false);
        await SongEnded();
        TurnedOn(true);

        await Pass(Wait);

        Announced(1);
    }
}
