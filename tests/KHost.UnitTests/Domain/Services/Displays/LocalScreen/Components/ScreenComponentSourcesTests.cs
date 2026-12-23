using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services.Displays.LocalScreen.Components;
using KHost.Domain.Services.Messaging;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen.Components;

/// <summary>What each component's source answers, and the one gate every source shares.</summary>
public class ScreenComponentSourcesTests
{
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IUpNextService _upNext = Substitute.For<IUpNextService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IQrCodeOfferService _qrCodes = Substitute.For<IQrCodeOfferService>();
    private readonly IMediaService _library = Substitute.For<IMediaService>();
    private readonly IMediaStreamService _streams = Substitute.For<IMediaStreamService>();
    private readonly IServiceProvider _services;

    public ScreenComponentSourcesTests()
    {
        _upNext.ReadAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<UpNextEntry>)[]);
        _streams.BuildImageUrl(Arg.Any<Guid>()).Returns(call => $"http://host/media/image/{call.Arg<Guid>()}");

        _services = new ServiceCollection()
            .AddSingleton(_playback).AddSingleton(_upNext).AddSingleton(_breakMusic).AddSingleton(_qrCodes)
            .AddSingleton(_library).AddSingleton(_streams)
            .BuildServiceProvider();
    }

    // --- one source per component ---

    [Fact]
    public void Create_GivesEveryComponentExactlyOneSource()
    {
        var sources = ScreenComponentSources.Create();

        Assert.Equal(ScreenLayouts.Items, sources.Select(source => source.Item));
        Assert.Equal(sources.Count, sources.Select(source => source.Item).Distinct().Count());
    }

    /// <summary>Every component the layout can place is described once, under a key of its own, and
    /// answered by one source: adding a component and forgetting either half fails here.</summary>
    [Fact]
    public void EveryScreenItem_HasOneDescriptionWithAUniqueKey_AndOneSource()
    {
        var sources = ScreenComponentSources.Create();

        Assert.All(Enum.GetValues<ScreenItem>(), item =>
        {
            Assert.Single(ScreenComponents.All, info => info.Item == item);
            Assert.Single(sources, source => source.Item == item);
        });
        Assert.Equal(ScreenComponents.All.Count, ScreenComponents.All.Select(info => info.Key).Distinct().Count());
        Assert.Equal(Enum.GetValues<ScreenItem>().Length, ScreenComponents.All.Count);
    }

    /// <summary>A cache one source holds belongs to the provider that made it.</summary>
    [Fact]
    public void Create_EachCall_BuildsItsOwnSources()
    {
        Assert.Empty(ScreenComponentSources.Create().Intersect(ScreenComponentSources.Create()));
    }

    // --- the shared gate ---

    [Fact]
    public async Task ReadPlacedAsync_ALayoutLeavingItOff_ReadsNothing()
    {
        _upNext.ReadAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<UpNextEntry>)[new UpNextEntry { Position = 1, Singer = "Marco" }]);

        Assert.Null(await new UpNextSource().ReadPlacedAsync(Context(layout: new ScreenLayout())));
        await _upNext.DidNotReceive().ReadAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    /// <summary>The screen owns the moments: placed at any of them, the content is read and sent.</summary>
    [Fact]
    public async Task ReadPlacedAsync_PlacedAtAMomentNotNow_StillReads()
    {
        _upNext.ReadAsync(1, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<UpNextEntry>)[new UpNextEntry { Position = 1, Singer = "Marco" }]);

        var content = await new UpNextSource().ReadPlacedAsync(Context(
            performing: false, layout: Placed(ScreenItem.UpNext, ScreenMoments.Singing)));

        Assert.IsType<UpNextContent>(content);
    }

    // --- song and singer ---

    [Fact]
    public async Task SongTitle_DuringAPerformance_NamesTheSongAndArtist()
    {
        _playback.CurrentMedia.Returns(new Media { Title = " Neon Harbour ", Artist = "The Static Hours", FilePath = "/song.mp4" });

        var song = Assert.IsType<SongTitleContent>(await new SongTitleSource().ReadAsync(Context(performing: true)));

        Assert.Equal(("Neon Harbour", "The Static Hours"), (song.Title, song.Artist));
    }

    [Fact]
    public async Task SongTitle_NoArtist_NamesTheSongAlone()
    {
        _playback.CurrentMedia.Returns(new Media { Title = "Neon Harbour", Artist = "  ", FilePath = "/song.mp4" });

        var song = Assert.IsType<SongTitleContent>(await new SongTitleSource().ReadAsync(Context(performing: true)));

        Assert.Null(song.Artist);
    }

    /// <summary>An ad is no performance: it names nothing, even with media loaded.</summary>
    [Fact]
    public async Task SongTitle_AnAd_NamesNothing()
    {
        _playback.CurrentMedia.Returns(new Media { Title = "Two-for-one", FilePath = "/ad.mp4" });

        Assert.Null(await new SongTitleSource().ReadAsync(Context(performing: false)));
    }

    [Fact]
    public async Task SongTitle_NoTitle_NamesNothing()
    {
        _playback.CurrentMedia.Returns(new Media { Title = " ", FilePath = "/song.mp4" });

        Assert.Null(await new SongTitleSource().ReadAsync(Context(performing: true)));
    }

    [Fact]
    public async Task SingerName_DuringAPerformance_IsTheNamePlaybackSettled()
    {
        _playback.CurrentSingerName.Returns(" DJ P ");

        var singer = Assert.IsType<SingerNameContent>(await new SingerNameSource().ReadAsync(Context(performing: true)));

        Assert.Equal("DJ P", singer.Name);
    }

    [Theory]
    [InlineData(false, "Jess")]
    [InlineData(true, " ")]
    [InlineData(true, null)]
    public async Task SingerName_NobodyToName_ShowsNothing(bool performing, string? name)
    {
        _playback.CurrentSingerName.Returns(name);

        Assert.Null(await new SingerNameSource().ReadAsync(Context(performing: performing)));
    }

    // --- up next ---

    [Fact]
    public async Task UpNext_NamesTheNextSingerAndTheirSong()
    {
        _upNext.ReadAsync(1, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<UpNextEntry>)
            [new UpNextEntry { Position = 1, Singer = "Marco", Title = "Paper Comets" }]);

        var next = Assert.IsType<UpNextContent>(await new UpNextSource().ReadAsync(Context()));

        Assert.Equal(("Marco", "Paper Comets"), (next.Singer, next.Song));
    }

    [Fact]
    public async Task UpNext_NothingQueued_NamesTheSingerAlone()
    {
        _upNext.ReadAsync(1, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<UpNextEntry>)
            [new UpNextEntry { Position = 1, Singer = "Marco" }]);

        Assert.Null(Assert.IsType<UpNextContent>(await new UpNextSource().ReadAsync(Context())).Song);
    }

    [Fact]
    public async Task UpNext_NobodyWaiting_ShowsNothing()
    {
        Assert.Null(await new UpNextSource().ReadAsync(Context()));
    }

    // --- break music card ---

    [Fact]
    public async Task BreakMusicCard_Playing_NamesTheTrack()
    {
        _breakMusic.State.Returns(BreakMusicState.Playing);
        _breakMusic.CurrentTrack.Returns(new BreakMusicTrack { Title = "Slow Signal", Artist = "Harbour Lights" });

        var card = Assert.IsType<BreakMusicCardContent>(await new BreakMusicCardSource().ReadAsync(Context()));

        Assert.Equal(("Slow Signal", "Harbour Lights"), (card.Title, card.Artist));
    }

    [Theory]
    [InlineData(BreakMusicState.Paused)]
    [InlineData(BreakMusicState.Suspended)]
    public async Task BreakMusicCard_NotPlaying_ShowsNothing(BreakMusicState state)
    {
        _breakMusic.State.Returns(state);
        _breakMusic.CurrentTrack.Returns(new BreakMusicTrack { Title = "Slow Signal" });

        Assert.Null(await new BreakMusicCardSource().ReadAsync(Context()));
    }

    // --- the guest QR code ---

    [Fact]
    public async Task GuestQrCode_NoOffer_ShowsNothing()
    {
        _qrCodes.ReadOfferAsync(Arg.Any<CancellationToken>()).Returns((QrCodeOffer?)null);

        Assert.Null(await new GuestQrCodeSource().ReadAsync(Context()));
    }

    [Fact]
    public async Task GuestQrCode_TheSamePayload_IsEncodedOnce()
    {
        var source = new GuestQrCodeSource();
        _qrCodes.ReadOfferAsync(Arg.Any<CancellationToken>()).Returns(new QrCodeOffer { Payload = "https://k.test/join" });

        var first = Assert.IsType<QrCodeContent>(await source.ReadAsync(Context()));
        var second = Assert.IsType<QrCodeContent>(await source.ReadAsync(Context()));

        // The cached picture itself, not an equal re-encode.
        Assert.Same(first.ImageUrl, second.ImageUrl);
    }

    // --- venue logo ---

    [Fact]
    public async Task VenueLogo_AnImage_IsSentAsAUrlTheScreenCanLoad()
    {
        var id = Guid.NewGuid();
        _library.ReadAsync(id).Returns(new Media { Id = id, Title = "Logo", FilePath = "/logo.png", Format = "PNG" });

        var logo = Assert.IsType<VenueLogoContent>(await new VenueLogoSource().ReadAsync(Context(venueLogoId: id)));

        Assert.Equal($"http://host/media/image/{id}", logo.ImageUrl);
    }

    /// <summary>A logo row pointing at a song would reach the screen as a URL serving nothing.</summary>
    [Fact]
    public async Task VenueLogo_NotAnImage_ShowsNothing()
    {
        var id = Guid.NewGuid();
        _library.ReadAsync(id).Returns(new Media { Id = id, Title = "Song", FilePath = "/song.mp4", Format = "MP4" });

        Assert.Null(await new VenueLogoSource().ReadAsync(Context(venueLogoId: id)));
    }

    [Fact]
    public async Task VenueLogo_NoLogo_ShowsNothing()
    {
        Assert.Null(await new VenueLogoSource().ReadAsync(Context()));
    }

    /// <summary>The placeholder image is the idle card's; the logo is its own setting.</summary>
    [Fact]
    public async Task VenueLogo_OnlyAPlaceholderImage_ShowsNothing()
    {
        var placeholder = Guid.NewGuid();
        _library.ReadAsync(placeholder).Returns(new Media { Id = placeholder, Title = "Card", FilePath = "/card.png", Format = "PNG" });

        Assert.Null(await new VenueLogoSource().ReadAsync(Context(brandingId: placeholder)));
    }

    [Fact]
    public async Task VenueLogo_BesideADifferentPlaceholderImage_IsTheLogo()
    {
        var placeholder = Guid.NewGuid();
        var logoId = Guid.NewGuid();
        _library.ReadAsync(Arg.Any<Guid>()).Returns(call => new Media { Id = call.Arg<Guid>(), Title = "Picture", FilePath = "/p.png", Format = "PNG" });

        var logo = Assert.IsType<VenueLogoContent>(await new VenueLogoSource().ReadAsync(Context(brandingId: placeholder, venueLogoId: logoId)));

        Assert.Equal($"http://host/media/image/{logoId}", logo.ImageUrl);
    }

    // --- host logo ---

    [Fact]
    public async Task HostLogo_AnImage_IsSentAsAUrlTheScreenCanLoad()
    {
        var id = Guid.NewGuid();
        _library.ReadAsync(id).Returns(new Media { Id = id, Title = "KJ Co", FilePath = "/kj.png", Format = "PNG" });

        var logo = Assert.IsType<HostLogoContent>(await new HostLogoSource().ReadAsync(Context(hostLogoId: id)));

        Assert.Equal($"http://host/media/image/{id}", logo.ImageUrl);
    }

    [Fact]
    public async Task HostLogo_NotAnImage_ShowsNothing()
    {
        var id = Guid.NewGuid();
        _library.ReadAsync(id).Returns(new Media { Id = id, Title = "Song", FilePath = "/song.mp4", Format = "MP4" });

        Assert.Null(await new HostLogoSource().ReadAsync(Context(hostLogoId: id)));
    }

    [Fact]
    public async Task HostLogo_NoLogo_ShowsNothing()
    {
        var other = Guid.NewGuid();
        _library.ReadAsync(Arg.Any<Guid>()).Returns(call => new Media { Id = call.Arg<Guid>(), Title = "Picture", FilePath = "/p.png", Format = "PNG" });

        // Neither the venue's logo nor its placeholder image stands in for the host's.
        Assert.Null(await new HostLogoSource().ReadAsync(Context(brandingId: other, venueLogoId: other)));
    }

    /// <summary>Through the shared gate like every component: off in the layout, nothing is read.</summary>
    [Fact]
    public async Task HostLogo_LeftOffInTheLayout_ReadsNothing()
    {
        var id = Guid.NewGuid();
        _library.ReadAsync(id).Returns(new Media { Id = id, Title = "KJ Co", FilePath = "/kj.png", Format = "PNG" });

        Assert.Null(await new HostLogoSource().ReadPlacedAsync(Context(hostLogoId: id)));
        Assert.IsType<HostLogoContent>(await new HostLogoSource().ReadPlacedAsync(Context(hostLogoId: id, layout: Placed(ScreenItem.HostLogo, ScreenMoments.All))));
    }

    // --- lyric bar ---

    /// <summary>Its content rides the song's words, so the component itself never has any.</summary>
    [Fact]
    public async Task LyricProgress_AlwaysShowsNothingOfItsOwn()
    {
        Assert.Null(await new LyricProgressSource().ReadPlacedAsync(Context(performing: true, layout: Placed(ScreenItem.LyricProgress, ScreenMoments.Singing))));
    }

    // --- what each listens to ---

    public static TheoryData<ScreenItem, object, bool> WhatEachSourceHears() => new()
    {
        { ScreenItem.Marquee,        new UpNextChanged(),                   true  },
        { ScreenItem.Marquee,        new PlaybackChanged(),                 false },
        { ScreenItem.UpNext,         new UpNextChanged(),                   true  },
        { ScreenItem.GuestQrCode,    new QrCodeOfferChanged(),              true  },
        { ScreenItem.GuestQrCode,    new PlaybackChanged(),                 true  },
        { ScreenItem.SongTitle,      new PlaybackChanged(),                 true  },
        { ScreenItem.SingerName,     new PlaybackChanged(),                 true  },
        { ScreenItem.BreakMusicCard, new BreakMusicChanged(),               true  },
        { ScreenItem.BreakMusicCard, new BreakMusicTrackChanged("Library"), true  },
        { ScreenItem.BreakMusicCard, new UpNextChanged(),                   false },
        { ScreenItem.VenueLogo,      new PlaybackChanged(),                 false },
        { ScreenItem.HostLogo,       new PlaybackChanged(),                 false },
        { ScreenItem.LyricProgress,  new PlaybackChanged(),                 false },
    };

    [Theory]
    [MemberData(nameof(WhatEachSourceHears))]
    public async Task Watch_CallsBackOnWhatMovesItsContent(ScreenItem item, object message, bool heard)
    {
        var broker = new MessageBroker(NullLogger<MessageBroker>.Instance);
        var source = ScreenComponentSources.Create().Single(s => s.Item == item);
        var changed = 0;

        using (source.Watch(broker, () => changed++))
            await broker.PublishAsync(message);

        Assert.Equal(heard, changed > 0);
    }

    [Fact]
    public async Task Watch_Disposed_CallsBackNoMore()
    {
        var broker = new MessageBroker(NullLogger<MessageBroker>.Instance);
        var changed = 0;

        new GuestQrCodeSource().Watch(broker, () => changed++).Dispose();
        await broker.PublishAsync(new QrCodeOfferChanged());
        await broker.PublishAsync(new PlaybackChanged());

        Assert.Equal(0, changed);
    }

    private ScreenComponentContext Context(bool performing = false, ScreenLayout? layout = null, Guid? brandingId = null,
        Guid? venueLogoId = null, Guid? hostLogoId = null)
    {
        var venue = new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings { BrandingImageMediaId = brandingId, VenueLogoMediaId = venueLogoId, HostLogoMediaId = hostLogoId },
        };
        return new ScreenComponentContext(venue, ScreenLayouts.Normalise(layout ?? new ScreenLayout()), _services, performing);
    }

    private static ScreenLayout Placed(ScreenItem item, ScreenMoments moments)
        => new() { Items = [new() { Item = item, Slot = ScreenSlot.Bottom, Moments = moments }] };
}
