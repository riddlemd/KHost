using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays.LocalScreen.Components;
using KHost.Domain.Services.Hosts;
using KHost.IPC.SignalR.Contracts;
using KHost.UnitTests.UserInterface;
using KHost.Abstractions.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen.Components;

/// <summary>What the local screen's marquee says, composed by its source from the venue and who is next.</summary>
public class MarqueeSourceTests
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly Dictionary<Guid, Media> _songs = [];
    private readonly IHostsService _hosts = Substitute.For<IHostsService>();

    // Through the real up-next list, which is where the singers the band names come from, and the
    // one gate the provider applies (a layout leaving it off).
    private async Task<MarqueeContent?> ReadAsync()
    {
        var venue = await _venues.ReadSelectedVenueAsync();
        var upNext = new UpNextService(
            NullLogger<UpNextService>.Instance, Substitute.For<IMessageBroker>(), _venues, _queue, _performances, _media,
            new ServiceCollection().AddSingleton(_playback).BuildServiceProvider(), TimeProvider.System);
        var services = new ServiceCollection().AddSingleton<IUpNextService>(upNext).AddSingleton(_queue).AddSingleton(_performances).AddSingleton(_hosts).BuildServiceProvider();

        var context = new ScreenComponentContext(
            venue, ScreenLayouts.Resolve(venue?.Settings), services, _playback.CurrentPerformance is not null);

        return (MarqueeContent?)await new MarqueeSource().ReadPlacedAsync(context);
    }

    /// <summary>The band as drawn, for a venue that shows one.</summary>
    private async Task<MarqueeContent> BuildAsync()
        => Assert.IsType<MarqueeContent>(await ReadAsync());

    public MarqueeSourceTests()
    {
        // NSubstitute hands back a task wrapping null otherwise, and the composition .Where()s it.
        _performances.ReadQueuedAsync().Returns([]);
        _media.ReadsMany(_songs.GetValueOrDefault);
    }

    /// <summary>A venue that left the marquee's colors to its theme gets them from the theme.</summary>
    [Fact]
    public async Task ReadAsync_ColorsLeftUnset_ComeFromTheVenuesTheme()
    {
        Arrange(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            ThemePrimaryColor = "#111111",
            ThemeHighlightColor = "#222222",
            ThemeTextColor = "#333333",
            ThemeShadowColor = "#444444",
        });

        var command = await BuildAsync();

        Assert.Equal(("#444444", "#333333", "#111111", "#222222", "#111111"),
            (command.BackgroundColor, command.TextColor, command.SingerColor, command.SongColor, command.DividerColor));
    }

    /// <summary>The venue's own marquee color wins over its theme.</summary>
    [Fact]
    public async Task ReadAsync_AnOwnColor_WinsOverTheTheme()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, ThemePrimaryColor = "#222222", MarqueeSingerColor = "#abcdef" });

        Assert.Equal("#abcdef", (await BuildAsync()).SingerColor);
    }

    /// <summary>The message names whoever is hosting tonight.</summary>
    [Fact]
    public async Task ReadAsync_MessageNamesThePickedHost()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeMessage = "Your host: {host-name}" });
        _hosts.Selected.Returns(new HostSelection(Guid.NewGuid(), "Mike", []));

        Assert.Equal("Your host: Mike", (await BuildAsync()).Message);
    }

    [Fact]
    public async Task ReadAsync_NoHostPicked_MessageLeavesTheNameOut()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeMessage = "Your host: {host-name}" });
        _hosts.Selected.Returns((HostSelection?)null);

        Assert.Equal("Your host:", (await BuildAsync()).Message);
    }

    [Fact]
    public async Task ReadAsync_NoVenueSelected_ShowsNothing()
    {
        _venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        Assert.Null(await ReadAsync());
    }

    [Fact]
    public async Task ReadAsync_VenueHasMarqueeOff_ShowsNothing()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = false, MarqueeMessage = "Ignored" });

        Assert.Null(await ReadAsync());
    }

    [Fact]
    public async Task ReadAsync_LayoutLeavesItOff_ShowsNothingWhateverTheOlderSetting()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, ScreenLayout = new ScreenLayout() });

        Assert.Null(await ReadAsync());
    }

    /// <summary>The screen applies the moments: a venue hiding the band during a song still sends
    /// it, so the screen has it the moment the song ends.</summary>
    [Fact]
    public async Task ReadAsync_HiddenDuringSongs_StillSentWhileOneIsPlaying()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeHideDuringSong = true, MarqueeMessage = "Tonight" });
        Singing(Singer("Ada"));

        Assert.Equal("Tonight", (await BuildAsync()).Message);
    }

    [Fact]
    public async Task ReadAsync_MarqueeOn_TakesOnlyTheVenuesSingerCountInQueueOrder()
    {
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2 },
            Singer("Ada"), Singer("Grace"), Singer("Linus"));

        var command = await BuildAsync();

        Assert.Equal(["1. Ada", "2. Grace"], Turns(command));
    }

    /// <summary>The room is looking for the song as much as the name, so the band leads with it.</summary>
    [Fact]
    public async Task ReadAsync_SingerHasASongQueued_ReadsPlaceSongThenSinger()
    {
        var ada = Singer("Ada");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1 }, ada);
        Queued(ada, "Bohemian Rhapsody");

        Assert.Equal(["1. Bohemian Rhapsody - Ada"], Turns(await BuildAsync()));
    }

    /// <summary>A host's own wording replaces "{song} - {singer}", tag for tag.</summary>
    [Fact]
    public async Task ReadAsync_CustomEntryFormat_UsesTheVenuesWording()
    {
        var ada = Singer("Ada");
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1, MarqueeEntryFormat = "{artist} - {song}" },
            ada);
        Queued(ada, "Bohemian Rhapsody", "Queen");

        Assert.Equal(["Queen - Bohemian Rhapsody"], Turns(await BuildAsync()));
    }

    /// <summary>Numbering starts at one, matching how a host would read the list aloud.</summary>
    [Fact]
    public async Task ReadAsync_EntryFormatUsesPosition_NumbersFromOne()
    {
        var ada = Singer("Ada");
        var grace = Singer("Grace");
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2, MarqueeEntryFormat = "{position}. {song} - {singer}" },
            ada, grace);
        Queued(ada, "Africa");
        Queued(grace, "Wonderwall");

        Assert.Equal(["1. Africa - Ada", "2. Wonderwall - Grace"], Turns(await BuildAsync()));
    }

    /// <summary>A singer with no song keeps their number, so the room can see who goes before them.</summary>
    [Fact]
    public async Task ReadAsync_ASingerWithNoSong_StillShowsTheirPosition()
    {
        var ada = Singer("Ada");
        var bob = Singer("Bob");
        var grace = Singer("Grace");
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 3, MarqueeEntryFormat = "{position}. {singer} - {song}" },
            ada, bob, grace);
        Queued(ada, "Africa");
        Queued(grace, "Wonderwall");

        Assert.Equal(["1. Ada - Africa", "2. Bob", "3. Grace - Wonderwall"], Turns(await BuildAsync()));
    }

    [Fact]
    public async Task ReadAsync_ASingerWithNoSong_UsesTheVenuesNoSongFormat()
    {
        var ada = Singer("Ada");
        var bob = Singer("Bob");
        Arrange(
            new Venue.VenueSettings
            {
                MarqueeEnabled = true,
                MarqueeSingerCount = 2,
                MarqueeEntryFormat = "{position}. {singer} - {song}",
                MarqueeNoSongFormat = "#{position} {singer} (pick a song!)",
            },
            ada, bob);
        Queued(ada, "Africa");

        Assert.Equal(["1. Ada - Africa", "#2 Bob (pick a song!)"], Turns(await BuildAsync()));
    }

    /// <summary>Tags read the same regardless of how a host capitalises them while typing.</summary>
    [Fact]
    public async Task ReadAsync_EntryFormatTagsAreCaseInsensitive()
    {
        var ada = Singer("Ada");
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1, MarqueeEntryFormat = "{SONG} by {Singer}" },
            ada);
        Queued(ada, "Africa");

        Assert.Equal(["Africa by Ada"], Turns(await BuildAsync()));
    }

    /// <summary>A blank format would compose empty lines, so it reads as unset.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ReadAsync_BlankEntryFormat_FallsBackToTheDefault(string blank)
    {
        var ada = Singer("Ada");
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1, MarqueeEntryFormat = blank },
            ada);
        Queued(ada, "Bohemian Rhapsody");

        Assert.Equal(["1. Bohemian Rhapsody - Ada"], Turns(await BuildAsync()));
    }

    /// <summary>A singer with nothing queued must still show, or the band disagrees with the queue.</summary>
    [Fact]
    public async Task ReadAsync_SingerHasNoSongQueued_NamesThemWithTheirPlace()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1 }, Singer("Ada"));

        Assert.Equal(["1. Ada"], Turns(await BuildAsync()));
    }

    /// <summary>Each singer gets their own song, not the first one in the queue.</summary>
    [Fact]
    public async Task ReadAsync_SeveralSingers_PairsEachWithTheirOwnSong()
    {
        var ada = Singer("Ada");
        var grace = Singer("Grace");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2 }, ada, grace);
        Queued(ada, "Africa");
        Queued(grace, "Wonderwall");

        Assert.Equal(["1. Africa - Ada", "2. Wonderwall - Grace"], Turns(await BuildAsync()));
    }

    /// <summary>A media row that has lost its title must not read as " - Ada".</summary>
    [Fact]
    public async Task ReadAsync_QueuedSongHasNoTitle_ReadsAsNoSong()
    {
        var ada = Singer("Ada");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1 }, ada);
        Queued(ada, "   ");

        Assert.Equal(["1. Ada"], Turns(await BuildAsync()));
    }

    /// <summary>The band is one line; a pasted message keeps its words and loses its shape.</summary>
    [Fact]
    public async Task ReadAsync_MessageSpansLines_ArrivesAsOneLine()
    {
        Arrange(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueeMessage = "Happy hour until 8\n\nask your host   about specials",
        });

        Assert.Equal("Happy hour until 8 ask your host about specials", (await BuildAsync()).Message);
    }

    /// <summary>A modifier, not a look: it composes with whatever else the venue chose.</summary>
    [Fact]
    public async Task ReadAsync_CarriesWhetherTheLabelIsPinned()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueePinLabel = true });

        Assert.True((await BuildAsync()).PinLabel);
    }

    [Fact]
    public async Task ReadAsync_LabelNotPinned_SaysSo()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true });

        Assert.False((await BuildAsync()).PinLabel);
    }

    [Fact]
    public async Task ReadAsync_CarriesOncePerPass()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeOncePerPass = true });

        Assert.True((await BuildAsync()).OncePerPass);
    }

    /// <summary>A venue that never chose keeps today's band, repeated to fill it.</summary>
    [Fact]
    public async Task ReadAsync_NeverChosen_RepeatsToFillTheBand()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true });

        Assert.False((await BuildAsync()).OncePerPass);
    }

    [Fact]
    public async Task ReadAsync_NoScrollSpeedChosen_LeavesItToTheScreen()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true });

        Assert.Equal(0, (await BuildAsync()).ScrollSpeed);
    }

    [Fact]
    public async Task ReadAsync_CarriesTheVenuesScrollSpeed()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeScrollSpeed = 140 });

        Assert.Equal(140, (await BuildAsync()).ScrollSpeed);
    }

    /// <summary>Zero is a message-only band, not a broken one; the venue asked for no names.</summary>
    [Fact]
    public async Task ReadAsync_ZeroSingerCount_KeepsTheMessageAndNamesNobody()
    {
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 0, MarqueeMessage = "Happy hour" },
            Singer("Ada"));

        var command = await BuildAsync();

        Assert.Empty(Turns(command));
        Assert.Equal("Happy hour", command.Message);
    }

    /// <summary>A count past the queue's length is a quiet night, not an exception.</summary>
    [Fact]
    public async Task ReadAsync_MoreSingersWantedThanQueued_TakesWhatThereIs()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 5 }, Singer("Ada"));

        Assert.Equal(["1. Ada"], Turns(await BuildAsync()));
    }

    /// <summary>Zero is "the screen decides", and the screen is what holds that default.</summary>
    [Fact]
    public async Task ReadAsync_NoFontSizeChosen_LeavesItToTheScreen()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true });

        Assert.Equal(0, (await BuildAsync()).FontSizePixels);
    }

    [Fact]
    public async Task ReadAsync_CarriesTheVenuesFontSize()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeFontSizePixels = 44 });

        Assert.Equal(44, (await BuildAsync()).FontSizePixels);
    }

    /// <summary>Where it rides is the layout's, sent apart; the band carries only its look.</summary>
    [Fact]
    public async Task ReadAsync_CarriesTheColors()
    {
        Arrange(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueePosition = MarqueePosition.Top,
            MarqueeBackgroundColor = "#101820",
            MarqueeTextColor = "#f2f2f5",
        });

        var command = await BuildAsync();

        Assert.Equal("#101820", command.BackgroundColor);
        Assert.Equal("#f2f2f5", command.TextColor);
    }

    /// <summary>A cleared color must not hand the screen an empty CSS value instead of a default.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ReadAsync_BlankColorsAndMessage_ArriveAsNull(string blank)
    {
        Arrange(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueeMessage = blank,
            MarqueeBackgroundColor = blank,
            MarqueeTextColor = blank,
        });

        var command = await BuildAsync();

        Assert.Null(command.Message);
        Assert.Null(command.BackgroundColor);
        Assert.Null(command.TextColor);
    }

    /// <summary>"Up next" over who the room is already watching reads as the band a song behind.</summary>
    [Fact]
    public async Task ReadAsync_SomeoneIsSinging_LeavesThemOutOfUpNext()
    {
        var ada = Singer("Ada");
        var grace = Singer("Grace");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 3 }, ada, grace);
        Singing(ada);

        Assert.Equal(["1. Grace"], Turns(await BuildAsync()));
    }

    /// <summary>Dropping the singer must not cost the venue a slot on the band.</summary>
    [Fact]
    public async Task ReadAsync_SomeoneIsSinging_StillFillsTheVenuesSingerCount()
    {
        var ada = Singer("Ada");
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2 },
            ada, Singer("Grace"), Singer("Linus"));
        Singing(ada);

        Assert.Equal(["1. Grace", "2. Linus"], Turns(await BuildAsync()));
    }

    /// <summary>Nothing playing is the ordinary case: the whole queue is up next.</summary>
    [Fact]
    public async Task ReadAsync_NothingPlaying_NamesEveryQueuedSinger()
    {
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2 },
            Singer("Ada"), Singer("Grace"));

        Assert.Equal(["1. Ada", "2. Grace"], Turns(await BuildAsync()));
    }

    /// <summary>A one-singer room has nothing up next; the screen hides, not a bare label.</summary>
    [Fact]
    public async Task ReadAsync_TheOnlySingerIsSinging_NamesNobody()
    {
        var ada = Singer("Ada");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 3 }, ada);
        Singing(ada);

        Assert.Empty(Turns(await BuildAsync()));
    }

    /// <summary>Rejoins each turn's segments back into the string the old flat <c>Singers</c> list
    /// carried, splitting on the <see cref="MarqueeSegmentKind.Separator"/> the provider now sends
    /// between turns instead of the screen inserting one itself.</summary>
    private static IReadOnlyList<string> Turns(MarqueeContent command)
    {
        if (command.Entries.Count == 0) return [];

        var turns = new List<string>();
        var current = new List<string>();

        foreach (var segment in command.Entries)
        {
            if (segment.Kind == MarqueeSegmentKind.Separator)
            {
                turns.Add(string.Concat(current));
                current.Clear();
            }
            else
            {
                current.Add(segment.Text);
            }
        }

        turns.Add(string.Concat(current));
        return turns;
    }

    private void Singing(KHostUser singer)
        => _playback.CurrentPerformance.Returns(new Performance { SingerId = singer.Id, MediaId = Guid.NewGuid() });

    /// <summary>{singers-count} counts the whole queue, as the Singer Queue's badge does, in the message
    /// only: the entries leave it as typed.</summary>
    [Fact]
    public async Task Singers_IsTheQueuesCount_InTheMessageOnly()
    {
        var ada = Singer("Ada");
        Arrange(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueeSingerCount = 1,
            MarqueeMessage = "{Singers-Count} singers tonight!",
            MarqueeEntryFormat = "{singer} (of {singers-count})",
        }, ada, Singer("Bo"), Singer("Cy"));
        Queued(ada, "Africa");

        var band = await BuildAsync();

        Assert.Equal("3 singers tonight!", band.Message);
        Assert.Equal("Ada (of {singers-count})", string.Concat(band.Entries.Select(e => e.Text)));
    }

    /// <summary>{songs-count} adds up the songs queued by the singers in the queue (the Singer
    /// Queue's ♫ figures), leaving out songs of anyone who isn't in it.</summary>
    [Fact]
    public async Task Songs_AreTheQueuedSingersSongs_InTheMessageOnly()
    {
        var ada = Singer("Ada");
        var bo = Singer("Bo");
        Arrange(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueeSingerCount = 1,
            MarqueeMessage = "{Songs-Count} songs to go",
            MarqueeEntryFormat = "{singer} ({songs-count})",
        }, ada, bo);
        Queued(ada, "Africa");
        Queued(ada, "Hello");
        Queued(bo, "Jolene");
        Queued(Singer("Out of the queue"), "Toxic");

        var band = await BuildAsync();

        Assert.Equal("3 songs to go", band.Message);
        Assert.Equal("Ada ({songs-count})", string.Concat(band.Entries.Select(e => e.Text)));
    }

    /// <summary>Who is next alone: UpNextService announces it after every queue and performance change,
    /// a count's included (LocalScreenMarqueeRedrawTests follows that path end to end), so hearing the
    /// queue and the songs as well only drew the band twice per change.</summary>
    [Fact]
    public void Watch_HearsWhoIsNextAlone()
    {
        var broker = new KHost.Domain.Services.Messaging.MessageBroker(NullLogger<KHost.Domain.Services.Messaging.MessageBroker>.Instance);
        var heard = 0;
        using var watch = new MarqueeSource().Watch(broker, () => heard++);

        broker.Announce(new KHost.Abstractions.Messaging.Messages.SingerQueueChanged());
        broker.Announce(new KHost.Abstractions.Messaging.Messages.UpNextChanged());
        broker.Announce(new KHost.Abstractions.Messaging.Messages.PerformancesChanged());

        Assert.Equal(1, heard);
    }

    /// <summary>A host renamed (Users Manager) is announced without a venue change, so the band hears
    /// it to say the new <c>{host-name}</c>.</summary>
    [Fact]
    public void Watch_HearsTheHostChange()
    {
        var broker = new KHost.Domain.Services.Messaging.MessageBroker(NullLogger<KHost.Domain.Services.Messaging.MessageBroker>.Instance);
        var heard = 0;
        using var watch = new MarqueeSource().Watch(broker, () => heard++);

        broker.Announce(new SelectedHostChanged());

        Assert.Equal(1, heard);
    }

    /// <summary>Once unwatched, neither message reaches the band.</summary>
    [Fact]
    public void Watch_Disposed_HearsNothing()
    {
        var broker = new KHost.Domain.Services.Messaging.MessageBroker(NullLogger<KHost.Domain.Services.Messaging.MessageBroker>.Instance);
        var heard = 0;
        new MarqueeSource().Watch(broker, () => heard++).Dispose();

        broker.Announce(new KHost.Abstractions.Messaging.Messages.UpNextChanged());
        broker.Announce(new SelectedHostChanged());

        Assert.Equal(0, heard);
    }

    private void Arrange(Venue.VenueSettings settings, params KHostUser[] queued)
    {
        _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = settings });
        _queue.Users.Returns(queued);
    }

    private static KHostUser Singer(string name) => new() { Id = Guid.NewGuid(), Name = name };

    private void Queued(KHostUser singer, string title, string artist = "", string? sungAs = null)
    {
        var mediaId = Guid.NewGuid();
        var queued = _performances.ReadQueuedAsync().Result;

        queued.Add(new Performance { SingerId = singer.Id, MediaId = mediaId, SungAs = sungAs });
        _performances.ReadQueuedAsync().Returns(queued);
        _songs[mediaId] = new Media { Id = mediaId, Title = title, Artist = artist, FilePath = "/x.mp4" };
    }

    [Fact]
    public async Task UpNext_ANameQueuedWithTheSong_IsTheOneTheBandSays()
    {
        var singer = Singer("Priya");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1, AllowAliases = true }, singer);
        Queued(singer, "Africa", sungAs: "DJ P");

        var command = await BuildAsync();

        // The room is watching someone who typed their own name into a phone; the band saying the
        // account name would be naming a person nobody in the room is looking for.
        Assert.Equal("1. Africa - DJ P", Assert.Single(Turns(command)));
    }

    [Fact]
    public async Task UpNext_TheVenueRefusesAliases_SaysTheSingerItKnows()
    {
        var singer = Singer("Priya");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1, AllowAliases = false }, singer);
        Queued(singer, "Africa", sungAs: "DJ P");

        var command = await BuildAsync();

        Assert.Equal("1. Africa - Priya", Assert.Single(Turns(command)));
    }

    [Fact]
    public async Task UpNext_NoNameQueuedWithTheSong_StillNamesTheSinger()
    {
        var singer = Singer("Priya");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1, AllowAliases = true }, singer);
        Queued(singer, "Africa");

        var command = await BuildAsync();

        Assert.Equal("1. Africa - Priya", Assert.Single(Turns(command)));
    }

    // --- structured segments, so a display can color a singer's name apart from a song's title ---

    /// <summary>The default format's song then singer, each in its own kind, with the literal
    /// " - " between them kept as plain text so it takes the band's own color, not either one's.</summary>
    [Fact]
    public async Task ReadAsync_SingerHasASong_SegmentsPlaceSongThenSinger()
    {
        var ada = Singer("Ada");
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1 }, ada);
        Queued(ada, "Bohemian Rhapsody");

        var entries = (await BuildAsync()).Entries;

        Assert.Equal(
            [(MarqueeSegmentKind.Other, "1"), (MarqueeSegmentKind.Other, ". "), (MarqueeSegmentKind.Song, "Bohemian Rhapsody"), (MarqueeSegmentKind.Other, " - "), (MarqueeSegmentKind.Singer, "Ada")],
            entries.Select(s => (s.Kind, s.Text)));
    }

    /// <summary>Nothing queued reads as the default no-song entry: their place, then the singer, and no
    /// song run to color.</summary>
    [Fact]
    public async Task ReadAsync_SingerHasNoSong_SegmentsTheirPlaceThenSinger()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 1 }, Singer("Ada"));

        var entries = (await BuildAsync()).Entries;

        Assert.Equal([(MarqueeSegmentKind.Other, "1"), (MarqueeSegmentKind.Other, ". "), (MarqueeSegmentKind.Singer, "Ada")], entries.Select(s => (s.Kind, s.Text)));
    }

    /// <summary>Two turns carry one separator between them, and none at either end.</summary>
    [Fact]
    public async Task ReadAsync_SeveralSingers_OneSeparatorBetweenTurns()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2 }, Singer("Ada"), Singer("Grace"));

        var entries = (await BuildAsync()).Entries;

        Assert.Equal(
            [MarqueeSegmentKind.Singer, MarqueeSegmentKind.Separator, MarqueeSegmentKind.Singer],
            entries.Where(s => s.Kind is MarqueeSegmentKind.Singer or MarqueeSegmentKind.Separator).Select(s => s.Kind));
        Assert.NotEqual(MarqueeSegmentKind.Separator, entries[0].Kind);
        Assert.NotEqual(MarqueeSegmentKind.Separator, entries[^1].Kind);
    }

    /// <summary>The venue's own line is "other" wording; it never becomes a segment array of its
    /// own, so it keeps the band's plain color regardless of the singer/song choices.</summary>
    [Fact]
    public async Task ReadAsync_MessageOnly_CarriesNoEntrySegments()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 0, MarqueeMessage = "Happy hour" });

        var command = await BuildAsync();

        Assert.Empty(command.Entries);
        Assert.Equal("Happy hour", command.Message);
    }

    [Fact]
    public async Task ReadAsync_NoColorsChosen_LeaveSingerSongAndDividerColorNull()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true });

        var command = await BuildAsync();

        Assert.Null(command.SingerColor);
        Assert.Null(command.SongColor);
        Assert.Null(command.DividerColor);
    }

    [Fact]
    public async Task ReadAsync_CarriesTheVenuesSingerSongAndDividerColors()
    {
        Arrange(new Venue.VenueSettings
        {
            MarqueeEnabled = true,
            MarqueeSingerColor = "#ff8800",
            MarqueeSongColor = "#00ffaa",
            MarqueeDividerColor = "#8888ff",
        });

        var command = await BuildAsync();

        Assert.Equal("#ff8800", command.SingerColor);
        Assert.Equal("#00ffaa", command.SongColor);
        Assert.Equal("#8888ff", command.DividerColor);
    }

    [Fact]
    public async Task ReadAsync_NoOpacityChosen_LeavesItToTheScreen()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true });

        Assert.Null((await BuildAsync()).BackgroundOpacityPercent);
    }

    /// <summary>Zero is a real, fully-transparent choice, not "unset" the way the pixel settings use it.</summary>
    [Fact]
    public async Task ReadAsync_OpacitySetToZero_IsCarriedAsZeroNotNull()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeBackgroundOpacity = 0 });

        Assert.Equal(0, (await BuildAsync()).BackgroundOpacityPercent);
    }

    [Fact]
    public async Task ReadAsync_CarriesTheVenuesOpacity()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeBackgroundOpacity = 40 });

        Assert.Equal(40, (await BuildAsync()).BackgroundOpacityPercent);
    }

    /// <summary>Dot is the zero value: an old row with no divider shape reads as today's look.</summary>
    [Fact]
    public async Task ReadAsync_NoDividerShapeChosen_ResolvesToTheDot()
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2 }, Singer("Ada"), Singer("Grace"));

        Assert.Equal("•", (await BuildAsync()).DividerGlyph);
    }

    [Theory]
    [InlineData(MarqueeDividerShape.Dot, "•")]
    [InlineData(MarqueeDividerShape.Diamond, "◆")]
    [InlineData(MarqueeDividerShape.Star, "★")]
    [InlineData(MarqueeDividerShape.Slash, "/")]
    [InlineData(MarqueeDividerShape.Pipe, "|")]
    [InlineData(MarqueeDividerShape.Note, "♪")]
    public async Task ReadAsync_EachDividerShape_ResolvesItsOwnGlyph(MarqueeDividerShape shape, string glyph)
    {
        Arrange(new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2, MarqueeDividerShape = shape }, Singer("Ada"), Singer("Grace"));

        Assert.Equal(glyph, (await BuildAsync()).DividerGlyph);
    }

    /// <summary>"None" removes the divider entirely — no glyph, and no separator segment either,
    /// since a screen given neither has nothing to draw one with.</summary>
    [Fact]
    public async Task ReadAsync_DividerShapeNone_SendsNoGlyphAndNoSeparatorSegments()
    {
        Arrange(
            new Venue.VenueSettings { MarqueeEnabled = true, MarqueeSingerCount = 2, MarqueeDividerShape = MarqueeDividerShape.None },
            Singer("Ada"), Singer("Grace"));

        var command = await BuildAsync();

        Assert.Null(command.DividerGlyph);
        Assert.DoesNotContain(MarqueeSegmentKind.Separator, command.Entries.Select(s => s.Kind));
    }
}
