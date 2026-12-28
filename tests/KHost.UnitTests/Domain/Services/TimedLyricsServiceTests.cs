using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;

namespace KHost.UnitTests.Domain.Services;

/// <summary>Choosing who answers for a file, and what happens when nobody can.</summary>
public class TimedLyricsServiceTests
{
    private const string SourceFile = "/library/plugin/6229.stems";

    private static TimedLyrics SomeLyrics() => new()
    {
        DurationSeconds = 120,
        Bounds = new LyricBox(0, 0, 640, 360),
    };

    private static ITimedLyricsProvider Provider(bool claims, TimedLyrics? answer = null)
    {
        var provider = Substitute.For<ITimedLyricsProvider>();
        provider.CanProvide(Arg.Any<string>()).Returns(claims);
        provider.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(answer);
        return provider;
    }

    private TimedLyricsService Service(params ITimedLyricsProvider[] providers) => Service(null, providers);

    private TimedLyricsService Service(IVenuesService? venues, params ITimedLyricsProvider[] providers)
        => new(NullLogger<TimedLyricsService>.Instance, providers, Substitute.For<IMessageBroker>(), venues);

    private static IVenuesService VenueWith(Venue.VenueSettings settings)
    {
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = settings });
        return venues;
    }

    private static TimedLyrics OnePageNamingNoColors() => SomeLyrics() with
    {
        Pages = [new LyricPage { ShowFromSeconds = 1, ShowUntilSeconds = 5 }],
    };

    /// <summary>What the timing leaves uncolored takes the venue's theme, in the one place the
    /// screen and the burn-in both read through.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_AVenueWithATheme_ColorsWhatTheTimingLeavesUnset()
    {
        var venues = VenueWith(new Venue.VenueSettings { ThemeHighlightColor = "#ff0000", ThemeTextColor = "#00ff00" });

        var lyrics = await Service(venues, Provider(claims: true, answer: OnePageNamingNoColors())).GetTimedLyricsAsync(SourceFile);

        Assert.Equal((new LyricColor(255, 0, 0), new LyricColor(0, 255, 0)), (lyrics!.Pages[0].Active, lyrics.Pages[0].Inactive));
    }

    /// <summary>Filled ahead of the color-blind adjustment, which then works on the colors the room sees.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_ColorBlindFriendly_SeparatesTheVenuesColors()
    {
        var venues = VenueWith(new Venue.VenueSettings { ThemeHighlightColor = "#808080", ThemeTextColor = "#828282", ColorBlindFriendlyLyrics = true });

        var lyrics = await Service(venues, Provider(claims: true, answer: OnePageNamingNoColors())).GetTimedLyricsAsync(SourceFile);

        Assert.NotNull(lyrics!.Pages[0].Active);
        Assert.NotEqual(new LyricColor(0x82, 0x82, 0x82), lyrics.Pages[0].Inactive);
    }

    [Fact]
    public async Task GetTimedLyricsAsync_NoVenueSelected_LeavesTheTimingsColorsAlone()
    {
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);
        var answer = OnePageNamingNoColors();

        Assert.Same(answer, await Service(venues, Provider(claims: true, answer: answer)).GetTimedLyricsAsync(SourceFile));
    }

    /// <summary>A venue that cannot be read costs the song its venue colors, never its words.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_TheVenueCannotBeRead_ShowsTheWordsAsSupplied()
    {
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().ThrowsAsync(new InvalidOperationException("database gone"));
        var answer = OnePageNamingNoColors();

        Assert.Same(answer, await Service(venues, Provider(claims: true, answer: answer)).GetTimedLyricsAsync(SourceFile));
    }

    /// <summary>One opener, sung after a 2.5s silence, on a page up long enough for a full run.</summary>
    private static TimedLyrics AfterASilence() => SomeLyrics() with
    {
        Pages =
        [
            new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 10, Lines = [new LyricLine { Position = new LyricBox(100, 100, 400, 50), Syllables = [new LyricSyllable(1, 2, "la")] }] },
            new LyricPage { ShowFromSeconds = 2, ShowUntilSeconds = 20, Lines = [new LyricLine { Position = new LyricBox(100, 100, 400, 50), Syllables = [new LyricSyllable(4.5, 5, "la")] }] },
        ],
    };

    [Fact]
    public async Task GetTimedLyricsAsync_AsksTheProviderThatClaimsTheFile()
    {
        var mine = Provider(claims: true, answer: SomeLyrics());
        var other = Provider(claims: false);

        var lyrics = await Service(other, mine).GetTimedLyricsAsync(SourceFile);

        Assert.NotNull(lyrics);
        await mine.Received(1).GetTimedLyricsAsync(SourceFile, Arg.Any<CancellationToken>());
        await other.DidNotReceive().GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>The selected venue's "Enable dynamic lead-ins": a venue that turns it on gets them.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_TheVenuesDynamicLeadInsOn_FillsInLeadInsTheProviderLeftOut()
    {
        var venues = VenueWith(new Venue.VenueSettings { DynamicLeadIns = true });

        var bare = SomeLyrics() with
        {
            Pages =
            [
                new LyricPage
                {
                    ShowFromSeconds = 10,
                    ShowUntilSeconds = 20,
                    Lines = [new LyricLine { Position = new LyricBox(100, 100, 400, 50), Syllables = [new LyricSyllable(15, 16, "la")] }],
                },
            ],
        };

        var lyrics = await Service(venues, Provider(claims: true, answer: bare)).GetTimedLyricsAsync(SourceFile);

        // Both the screen and the burn-in read through here, so this is where they learn of it.
        Assert.NotNull(lyrics!.Pages[0].Lines[0].LeadIn);
    }

    /// <summary>A venue that leaves them off, or none selected, shows the provider's timing as it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetTimedLyricsAsync_NoVenueWithDynamicLeadIns_AddsNone(bool venueSelected)
    {
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(venueSelected ? new Venue { Name = "The Bar" } : null);
        var answer = AfterASilence();

        Assert.Same(answer, await Service(venues, Provider(claims: true, answer: answer)).GetTimedLyricsAsync(SourceFile));
    }

    /// <summary>The offset is the selected venue's: it is that room's screen that runs ahead of or behind
    /// its sound. Both the screen and the burn-in read through here, so one offset moves both.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_AnOffset_MovesTheWordsByIt()
    {
        var venues = VenueWith(new Venue.VenueSettings { LyricsOffsetMilliseconds = -250 });

        var lyrics = await Service(venues, Provider(claims: true, answer: AfterASilence())).GetTimedLyricsAsync(SourceFile);

        var before = AfterASilence();
        Assert.Equal(before.Pages[0].ShowFromSeconds - 0.25, lyrics!.Pages[0].ShowFromSeconds, 9);
        Assert.Equal(
            before.Pages[0].Lines[0].Syllables[0].StartSeconds - 0.25,
            lyrics.Pages[0].Lines[0].Syllables[0].StartSeconds, 9);
    }

    /// <summary>A lead-in the host adds leads into the words where they will be sung, so it moves too.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_AnOffsetWithDynamicLeadIns_MovesTheAddedLeadInWithTheWords()
    {
        var bare = SomeLyrics() with
        {
            Pages =
            [
                new LyricPage
                {
                    ShowFromSeconds = 10,
                    ShowUntilSeconds = 20,
                    Lines = [new LyricLine { Position = new LyricBox(100, 100, 400, 50), Syllables = [new LyricSyllable(15, 16, "la")] }],
                },
            ],
        };
        var unshifted = (await Service(VenueWith(new Venue.VenueSettings { DynamicLeadIns = true }), Provider(claims: true, answer: bare))
            .GetTimedLyricsAsync(SourceFile))!.Pages[0].Lines[0].LeadIn!.StartSeconds;

        var venues = VenueWith(new Venue.VenueSettings { DynamicLeadIns = true, LyricsOffsetMilliseconds = 500 });
        var shifted = await Service(venues, Provider(claims: true, answer: bare)).GetTimedLyricsAsync(SourceFile);

        Assert.Equal(unshifted + 0.5, shifted!.Pages[0].Lines[0].LeadIn!.StartSeconds, 9);
    }

    [Fact]
    public async Task GetTimedLyricsAsync_AnOffsetPastTheMaximum_MovesTheWordsByTheMaximum()
    {
        var venues = VenueWith(new Venue.VenueSettings { LyricsOffsetMilliseconds = 9000 });

        var lyrics = await Service(venues, Provider(claims: true, answer: AfterASilence())).GetTimedLyricsAsync(SourceFile);

        Assert.Equal(AfterASilence().Pages[0].ShowFromSeconds + 2, lyrics!.Pages[0].ShowFromSeconds, 9);
    }

    [Fact]
    public async Task GetTimedLyricsAsync_Off_PassesTheProvidersLyricsThroughUntouched()
    {
        var answer = AfterASilence();

        var lyrics = await Service(Provider(claims: true, answer: answer)).GetTimedLyricsAsync(SourceFile);

        Assert.Same(answer, lyrics);
    }

    /// <summary>The selected venue's "Lead-in after a pause of"; a venue that never chose waits three
    /// seconds, and one past the choices is held to them.</summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(null, false)]
    [InlineData(-4, true)]
    public async Task GetTimedLyricsAsync_TheVenuesPause_DecidesWhichSilencesEarnOne(int? pauseSeconds, bool expected)
    {
        var venues = VenueWith(new Venue.VenueSettings { DynamicLeadIns = true, DynamicLeadInPauseSeconds = pauseSeconds });

        // Two lines on one page, so only the setting's pause can earn the second one a lead-in.
        var answer = SomeLyrics() with
        {
            Pages =
            [
                new LyricPage
                {
                    ShowFromSeconds = 0,
                    ShowUntilSeconds = 20,
                    Lines =
                    [
                        new LyricLine { Position = new LyricBox(100, 100, 400, 50), Syllables = [new LyricSyllable(0.2, 2, "la")] },
                        new LyricLine { Position = new LyricBox(100, 160, 400, 50), Syllables = [new LyricSyllable(4.5, 5, "la")] },
                    ],
                },
            ],
        };

        var lyrics = await Service(venues, Provider(claims: true, answer: answer)).GetTimedLyricsAsync(SourceFile);

        Assert.Equal(expected, lyrics!.Pages[0].Lines[1].LeadIn is not null);
    }

    /// <summary>A duet whose unsung tints a protanope and a deuteranope take for one another.</summary>
    private static TimedLyrics ConfusableDuet() => SomeLyrics() with
    {
        Pages =
        [
            new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 10, Voice = "Kid Rock", Active = new LyricColor(0x0B, 0x96, 0xCA), Inactive = new LyricColor(0xD7, 0xF2, 0xFD) },
            new LyricPage { ShowFromSeconds = 5, ShowUntilSeconds = 15, Voice = "Sherly Crow", Active = new LyricColor(0xF5, 0x2C, 0x77), Inactive = new LyricColor(0xFD, 0xD7, 0xE6) },
        ],
    };

    [Fact]
    public async Task GetTimedLyricsAsync_ColorBlindFriendlyOff_LeavesConfusableColorsAlone()
    {
        var answer = ConfusableDuet();

        var lyrics = await Service(Provider(claims: true, answer: answer)).GetTimedLyricsAsync(SourceFile);

        Assert.Same(answer, lyrics);
    }

    /// <summary>The selected venue's setting: a venue that turns it on gets the moved colors.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_TheVenueIsColorBlindFriendly_SeparatesConfusableColors()
    {
        var venues = VenueWith(new Venue.VenueSettings { ColorBlindFriendlyLyrics = true });

        var lyrics = await Service(venues, Provider(claims: true, answer: ConfusableDuet())).GetTimedLyricsAsync(SourceFile);

        // Both the screen and the burn-in read through here, so both draw the moved colors.
        Assert.Equal(new LyricColor(0xFB, 0xFE, 0xFF), lyrics!.Pages[0].Inactive);
        Assert.Equal(new LyricColor(0xE2, 0xBD, 0xCC), lyrics.Pages[1].Inactive);
    }

    /// <summary>A venue that leaves it off, or none selected, shows the song's own colors.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetTimedLyricsAsync_NoColorBlindVenue_LeavesConfusableColorsAlone(bool venueSelected)
    {
        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(venueSelected ? new Venue { Name = "The Bar" } : null);
        var answer = ConfusableDuet();

        Assert.Same(answer, await Service(venues, Provider(claims: true, answer: answer)).GetTimedLyricsAsync(SourceFile));
    }

    /// <summary>Timing no adjustment can make sense of still reaches the screen, as the provider gave it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task GetTimedLyricsAsync_AnAdjustmentThatThrows_KeepsTheWords(bool colorBlind, bool leadIns)
    {
        var unreadable = SomeLyrics() with { Pages = null! };
        var venues = VenueWith(new Venue.VenueSettings { ColorBlindFriendlyLyrics = colorBlind, DynamicLeadIns = leadIns });

        var lyrics = await Service(venues, Provider(claims: true, answer: unreadable)).GetTimedLyricsAsync(SourceFile);

        Assert.Same(unreadable, lyrics);
    }

    [Fact]
    public async Task GetTimedLyricsAsync_AnswersNull_WhenNobodyClaimsTheFile()
    {
        var lyrics = await Service(Provider(claims: false), Provider(claims: false))
            .GetTimedLyricsAsync("/library/song.mp4");

        // The ordinary case, not a failure: almost nothing carries timing, and those songs play
        // with whatever picture the host already streams.
        Assert.Null(lyrics);
    }

    [Fact]
    public async Task GetTimedLyricsAsync_SkipsAProviderThatThrowsDeciding()
    {
        var broken = Substitute.For<ITimedLyricsProvider>();
        broken.CanProvide(Arg.Any<string>()).Throws(new InvalidOperationException("boom"));
        var mine = Provider(claims: true, answer: SomeLyrics());

        var lyrics = await Service(broken, mine).GetTimedLyricsAsync(SourceFile);

        // One plugin having a bad day must not cost the song its words.
        Assert.NotNull(lyrics);
    }

    [Fact]
    public async Task GetTimedLyricsAsync_AnswersNull_WhenTheOwnerCannotReadItsOwnFile()
    {
        var broken = Substitute.For<ITimedLyricsProvider>();
        broken.CanProvide(Arg.Any<string>()).Returns(true);
        broken.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Throws(new InvalidDataException("not a real file"));
        var later = Provider(claims: true, answer: SomeLyrics());

        var lyrics = await Service(broken, later).GetTimedLyricsAsync(SourceFile);

        // Nobody else can read a container its owner could not, so the search stops rather than
        // handing the file to a provider that would answer about a format it never wrote.
        Assert.Null(lyrics);
        await later.DidNotReceive().GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetTimedLyricsAsync_LetsCancellationThrough()
    {
        var provider = Substitute.For<ITimedLyricsProvider>();
        provider.CanProvide(Arg.Any<string>()).Returns(true);
        provider.GetTimedLyricsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Throws(new OperationCanceledException());

        // A canceled load is not a plugin that failed, and swallowing it would report "no words"
        // for a song that was simply abandoned.
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => Service(provider).GetTimedLyricsAsync(SourceFile));
    }

    // --- announcing a change to the adjustments ---

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);

    private sealed class CompositeLifetime(params IDisposable[] parts) : IDisposable
    {
        public void Dispose() { foreach (var part in parts) part.Dispose(); }
    }

    private (IVenuesService Venues, Func<int> Announced, IDisposable Lifetime) WatchedVenue(int offset, bool colorBlind = false)
        => WatchedVenue(new Venue.VenueSettings { LyricsOffsetMilliseconds = offset, ColorBlindFriendlyLyrics = colorBlind });

    /// <summary>Builds the service over a venue holding <paramref name="settings"/> and counts what it announces.</summary>
    private (IVenuesService Venues, Func<int> Announced, IDisposable Lifetime) WatchedVenue(Venue.VenueSettings settings)
    {
        var venues = Substitute.For<IVenuesService>();
        NowHolds(venues, settings);
        var service = new TimedLyricsService(NullLogger<TimedLyricsService>.Instance, [], _broker, venues);

        var raised = 0;
        var subscription = _broker.Subscribe<TimedLyricsSettingsChanged>(_ => Interlocked.Increment(ref raised));

        return (venues, () => Volatile.Read(ref raised), new CompositeLifetime(service, subscription));
    }

    private static void NowHolds(IVenuesService venues, int offset, string? message = null, bool colorBlind = false)
        => NowHolds(venues, new Venue.VenueSettings { LyricsOffsetMilliseconds = offset, MarqueeMessage = message, ColorBlindFriendlyLyrics = colorBlind });

    private static void NowHolds(IVenuesService venues, Venue.VenueSettings settings)
        => venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = settings });

    /// <summary>Color-blind friendly turned on or off at the venue (Edit Venue, the Now Playing
    /// toggle, or another venue selected): the song already up is told.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSelectedVenuesColorBlindSettingMoved_Announces(bool was)
    {
        var (venues, announced, lifetime) = WatchedVenue(offset: 0, colorBlind: was);
        using var _ = lifetime;

        NowHolds(venues, 0, colorBlind: !was);
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, announced());
    }

    /// <summary>A venue save that leaves it as it was moves no word, so says nothing.</summary>
    [Fact]
    public async Task AVenueSaveThatKeepsTheColorBlindSetting_AnnouncesNothing()
    {
        var (venues, announced, lifetime) = WatchedVenue(offset: 0, colorBlind: true);
        using var _ = lifetime;

        NowHolds(venues, 0, message: "Two for one", colorBlind: true);
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(0, announced());
    }

    /// <summary>The venue's offset moved, by Edit Venue, the Now Playing stepper or another venue
    /// selected: the song already up is told, as for any other adjustment.</summary>
    [Fact]
    public async Task TheSelectedVenuesOffsetMoved_Announces()
    {
        var (venues, announced, lifetime) = WatchedVenue(offset: 0);
        using var _ = lifetime;

        NowHolds(venues, -120);
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, announced());
    }

    /// <summary>Most venue saves move no word: a burned-in song must not be encoded again for a new
    /// marquee message.</summary>
    [Fact]
    public async Task OnlyAnOffsetThatMovesTheWords_Announces()
    {
        var (venues, announced, lifetime) = WatchedVenue(offset: -120);
        using var _ = lifetime;

        NowHolds(venues, -120, message: "Two for one");
        await _broker.PublishAsync(new SelectedVenueChanged());
        // Past the maximum either way is the maximum: the words do not move.
        NowHolds(venues, -2000);
        await _broker.PublishAsync(new SelectedVenueChanged());
        NowHolds(venues, -9000);
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, announced());
    }

    [Fact]
    public async Task AVenueThatCannotBeRead_AnnouncesNothing_AndTheNextMoveStillDoes()
    {
        var (venues, announced, lifetime) = WatchedVenue(offset: 0);
        using var _ = lifetime;

        var locked = true;
        venues.ReadSelectedVenueAsync().Returns(_ => locked
            ? throw new InvalidOperationException("database is locked")
            : Task.FromResult<Venue?>(new Venue { Name = "The Bar", Settings = new Venue.VenueSettings { LyricsOffsetMilliseconds = 50 } }));
        await _broker.PublishAsync(new SelectedVenueChanged());
        Assert.Equal(0, announced());

        locked = false;
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, announced());
    }

    private static TimedLyrics OneLine(params string[] syllables) => SomeLyrics() with
    {
        Pages =
        [
            new LyricPage
            {
                ShowFromSeconds = 0,
                ShowUntilSeconds = 10,
                Lines = [new LyricLine { Syllables = [.. syllables.Select((text, i) => new LyricSyllable(i + 1, i + 2, text))] }],
            },
        ],
    };

    private static string Words(TimedLyrics lyrics) => string.Concat(lyrics.Pages[0].Lines[0].Syllables.Select(s => s.Text));

    /// <summary>With the venue's filter on, its words are replaced where the screen and the burn-in
    /// both read them; a venue with no list of its own uses the built-in one.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_TheWordFilterOn_ReplacesTheVenuesWords()
    {
        var builtIn = await Service(VenueWith(new Venue.VenueSettings { LyricWordFilterEnabled = true }),
            Provider(claims: true, OneLine("my ", "nig", "ga"))).GetTimedLyricsAsync(SourceFile);
        Assert.Equal("my *****", Words(builtIn!));

        var own = await Service(VenueWith(new Venue.VenueSettings
            {
                LyricWordFilterEnabled = true,
                LyricWordReplacements = new LyricWordReplacements { Words = [new LyricWordReplacement { Word = "damn", Replacement = "darn" }] },
            }),
            Provider(claims: true, OneLine("Damn ", "nigga"))).GetTimedLyricsAsync(SourceFile);
        Assert.Equal("Darn nigga", Words(own!));
    }

    /// <summary>Every adjustment the venue makes rebuilds lines; none of them moves where a line sits
    /// in its box, or a centered line would be drawn against its edge on the screen and the burn-in alike.</summary>
    [Fact]
    public async Task GetTimedLyricsAsync_EveryAdjustment_KeepsWhereALineSitsInItsBox()
    {
        var centered = AfterASilence() with
        {
            Pages = [.. AfterASilence().Pages.Select(page => page with
            {
                Lines = [.. page.Lines.Select(line => line with { Alignment = LyricAlignment.Center })],
            })],
        };
        var venues = VenueWith(new Venue.VenueSettings
        {
            LyricsOffsetMilliseconds = 250,
            DynamicLeadIns = true,
            LyricWordFilterEnabled = true,
            ColorBlindFriendlyLyrics = true,
            ThemeHighlightColor = "#808080",
            ThemeTextColor = "#828282",
        });

        var lyrics = await Service(venues, Provider(claims: true, centered)).GetTimedLyricsAsync(SourceFile);

        Assert.NotNull(lyrics!.Pages[1].Lines[0].LeadIn);
        Assert.All(lyrics.Pages.SelectMany(page => page.Lines), line => Assert.Equal(LyricAlignment.Center, line.Alignment));
    }

    [Fact]
    public async Task GetTimedLyricsAsync_TheWordFilterOff_LeavesEveryWord()
    {
        var lyrics = await Service(VenueWith(new Venue.VenueSettings()), Provider(claims: true, OneLine("my ", "nig", "ga")))
            .GetTimedLyricsAsync(SourceFile);

        Assert.Equal("my nigga", Words(lyrics!));
    }

    private static void NowFilters(IVenuesService venues, bool enabled, params string[] words)
        => venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Name = "The Bar",
            Settings = new Venue.VenueSettings
            {
                LyricWordFilterEnabled = enabled,
                LyricWordReplacements = words.Length == 0
                    ? null
                    : new LyricWordReplacements { Words = [.. words.Select(w => new LyricWordReplacement { Word = w })] },
            },
        });

    /// <summary>The filter switched on or off, or its words changed while it is on: the song already up
    /// (burned-in words included) is told.</summary>
    [Fact]
    public async Task TheSelectedVenuesWordFilterMoved_Announces()
    {
        var (venues, announced, lifetime) = WatchedVenue(offset: 0);
        using var _ = lifetime;

        NowFilters(venues, enabled: true);
        await _broker.PublishAsync(new SelectedVenueChanged());
        NowFilters(venues, enabled: true, "damn");
        await _broker.PublishAsync(new SelectedVenueChanged());
        NowFilters(venues, enabled: false, "damn");
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(3, announced());
    }

    /// <summary>A list edited with the filter off changes no word, so a burned-in song is left alone.</summary>
    [Fact]
    public async Task TheWordListEditedWithTheFilterOff_AnnouncesNothing()
    {
        var (venues, announced, lifetime) = WatchedVenue(offset: 0);
        using var _ = lifetime;

        NowFilters(venues, enabled: false, "damn");
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(0, announced());
    }

    /// <summary>Dynamic lead-ins turned on or off at the venue (Edit Venue, a host's own, or another
    /// venue selected): the song already up is told, burned-in words included.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSelectedVenuesDynamicLeadInsMoved_Announces(bool was)
    {
        var (venues, announced, lifetime) = WatchedVenue(new Venue.VenueSettings { DynamicLeadIns = was });
        using var _ = lifetime;

        NowHolds(venues, new Venue.VenueSettings { DynamicLeadIns = !was });
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, announced());
    }

    /// <summary>The pause moved while lead-ins are on changes which lines get one, so the song is told.</summary>
    [Fact]
    public async Task TheSelectedVenuesLeadInPauseMovedWithLeadInsOn_Announces()
    {
        var (venues, announced, lifetime) = WatchedVenue(new Venue.VenueSettings { DynamicLeadIns = true });
        using var _ = lifetime;

        NowHolds(venues, new Venue.VenueSettings { DynamicLeadIns = true, DynamicLeadInPauseSeconds = 5 });
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, announced());
    }

    /// <summary>No word changes: with lead-ins off the pause is never read, and a pause stored as the
    /// default it already followed moves nothing either.</summary>
    [Fact]
    public async Task TheLeadInPauseMovedWithLeadInsOff_OrToWhatItAlreadyWas_AnnouncesNothing()
    {
        var (venues, announced, lifetime) = WatchedVenue(new Venue.VenueSettings { DynamicLeadIns = true });
        using var _ = lifetime;

        NowHolds(venues, new Venue.VenueSettings { DynamicLeadIns = true, DynamicLeadInPauseSeconds = LeadInPause.DefaultSeconds });
        await _broker.PublishAsync(new SelectedVenueChanged());
        Assert.Equal(0, announced());

        // Off now: that moves the words once; the pause moving after it does not.
        NowHolds(venues, new Venue.VenueSettings { DynamicLeadIns = false });
        await _broker.PublishAsync(new SelectedVenueChanged());
        NowHolds(venues, new Venue.VenueSettings { DynamicLeadIns = false, DynamicLeadInPauseSeconds = 5 });
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(1, announced());
    }

    /// <summary>The lead-in grace holds the song back on the screen; it moves no word, so a burned-in
    /// song is not encoded again for it.</summary>
    [Fact]
    public async Task AVenueSaveThatMovesOnlyTheLeadInGrace_AnnouncesNothing()
    {
        var (venues, announced, lifetime) = WatchedVenue(new Venue.VenueSettings());
        using var _ = lifetime;

        NowHolds(venues, new Venue.VenueSettings { LeadInGraceSeconds = 5, ShowLyricsOffsetControl = true });
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(0, announced());
    }
}
