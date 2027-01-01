using System.Globalization;
using System.Reflection;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Playback;
using KHost.UserInterface.Components;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

public class EditPlaylistDialogTests : BunitContext
{
    private readonly IMediaPoolService _pools = Substitute.For<IMediaPoolService>();
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IAppSettingsService _appSettings = Substitute.For<IAppSettingsService>();
    private readonly Dictionary<Guid, Media> _rows = [];

    private readonly Media _bed = new()
    {
        Id = Guid.NewGuid(),
        FilePath = "/media/bed.mp3",
        Title = "Elevator Jazz",
        Artist = "Someone",
        Format = "MP3",
        Type = MediaType.Audio,
        Status = MediaStatus.Ready,
    };

    private readonly Media _spot = new()
    {
        Id = Guid.NewGuid(),
        FilePath = "/media/spot.mp4",
        Title = "Happy Hour Spot",
        Format = "MP4",
        Type = MediaType.Video,
        Status = MediaStatus.Ready,
    };

    public EditPlaylistDialogTests()
    {
        this.AddKHostTestDefaults(media: _media);
        _media.ReadsMany(_rows.GetValueOrDefault);

        // NSubstitute hands back a completed task wrapping null otherwise, and the dialog counts it.
        _media.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
                Arg.Any<SortDescriptor?>(), Arg.Any<MediaSearchOptions?>())
            .Returns(call =>
            {
                var types = call.Arg<MediaSearchOptions?>()?.Types ?? [];
                var hits = new[] { _bed, _spot }.Where(m => types.Contains(m.Type)).ToList();

                return Task.FromResult(new PaginatedResult<Media>
                {
                    Items = hits, TotalCount = hits.Count, PageNumber = 1, PageSize = 50,
                });
            });

        _pools.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>())
            .Returns(Task.FromResult<IReadOnlyList<MediaPool>>([]));

        Services.AddSingleton(_pools);

        // The ad rows show the configured default as their placeholder, so the dialog reads it
        // even for a break music playlist that never renders the column.
        _appSettings.Current.Returns(new AppSettings { AdDefaultDurationSeconds = 10 });
        Services.AddSingleton(_appSettings);
    }

    // The Break Music and Ads managers each open this for their own purpose, so the dialog is
    // told which one rather than asking.
    private IRenderedComponent<EditPlaylistDialog> RenderDialog(
        MediaPool? pool, PoolPurpose purpose = PoolPurpose.BreakMusic, Action<MediaPool>? onSave = null)
        => Render<EditPlaylistDialog>(parameters => parameters
            .Add(p => p.IsOpen, true)
            .Add(p => p.Pool, pool)
            .Add(p => p.Purpose, purpose)
            .Add(p => p.OnSave, EventCallback.Factory.Create<MediaPool>(this, saved => onSave?.Invoke(saved))));

    private static TimeSpan? ParseTime(string? text) => (TimeSpan?)typeof(EditPlaylistDialog)
        .GetMethod("ParseTime", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, [text]);

    [Fact]
    public void AdFields_AreHidden_ForABreakMusicPlaylist()
    {
        var rendered = RenderDialog(new MediaPool { Name = "Beds", Purpose = PoolPurpose.BreakMusic });

        Assert.DoesNotContain("When these ads play", rendered.Markup);
    }

    /// <summary>A carried length with no column left a host no way to say how long a spot runs.</summary>
    [Fact]
    public void DurationColumn_IsShown_ForAnAdPlaylist()
    {
        var rendered = RenderDialog(WithOneEntry(PoolPurpose.Ads), PoolPurpose.Ads);

        // The unit is in the header: the field itself holds a bare number.
        Assert.Contains("Duration (sec)", rendered.FindAll("thead th").Select(th => th.TextContent.Trim()));
    }

    /// <summary>A bed runs for its own length; only an ad is cut to a slot.</summary>
    [Fact]
    public void DurationColumn_IsHidden_ForABreakMusicPlaylist()
    {
        var rendered = RenderDialog(WithOneEntry(PoolPurpose.BreakMusic));

        Assert.DoesNotContain("Duration (sec)", rendered.FindAll("thead th").Select(th => th.TextContent.Trim()));
    }

    /// <summary>The placeholder must show the number, not just the rule a host is overriding.</summary>
    [Fact]
    public void DurationPlaceholder_AVideo_ShowsItsOwnLength()
    {
        var video = Media("spot.mp4", "MP4", TimeSpan.FromSeconds(22));

        var rendered = RenderDialog(WithEntry(new MediaPoolEntry { MediaId = video.Id }), PoolPurpose.Ads);

        Assert.Equal("22", rendered.Find(".kh-playlist-dialog__duration").GetAttribute("placeholder"));
    }

    [Fact]
    public void DurationPlaceholder_AStillWithNothingToHear_ShowsTheConfiguredDefault()
    {
        var still = Media("card.png", "PNG", TimeSpan.FromSeconds(15));

        var rendered = RenderDialog(WithEntry(new MediaPoolEntry { MediaId = still.Id }), PoolPurpose.Ads);

        // Its stamped 15s is deliberately passed over, exactly as AdService passes it over.
        Assert.Equal("10", rendered.Find(".kh-playlist-dialog__duration").GetAttribute("placeholder"));
    }

    /// <summary>The picture and the words finish together, so that is the length to show.</summary>
    [Fact]
    public void DurationPlaceholder_AStillWithAVoiceover_ShowsWhatIsLeftOfTheVoiceover()
    {
        var still = Media("card.png", "PNG", TimeSpan.FromSeconds(15));
        var voice = Media("voice.mp3", "MP3", TimeSpan.FromSeconds(25));

        var entry = new MediaPoolEntry
        {
            MediaId = still.Id,
            AudioMediaId = voice.Id,
            AudioStart = TimeSpan.FromSeconds(5),
        };

        var rendered = RenderDialog(WithEntry(entry), PoolPurpose.Ads);

        Assert.Equal("20", rendered.Find(".kh-playlist-dialog__duration").GetAttribute("placeholder"));
    }

    [Fact]
    public void DurationValue_TheEntrySaysHowLong_ShowsThatRatherThanThePlaceholder()
    {
        var still = Media("card.png", "PNG", null);
        var entry = new MediaPoolEntry { MediaId = still.Id, Duration = TimeSpan.FromSeconds(7) };

        var rendered = RenderDialog(WithEntry(entry), PoolPurpose.Ads);

        Assert.Equal("7", rendered.Find(".kh-playlist-dialog__duration").GetAttribute("value"));
    }

    /// <summary>A video ad always runs to its own end: a Duration would neither cut it short nor
    /// hold it past its last frame, so the box is there (the column lines up) but can't be typed in.</summary>
    [Fact]
    public void AVideoEntry_HasItsDurationDisabled_WithAHoverSayingWhy()
    {
        var video = Media("spot.mp4", "MP4", TimeSpan.FromSeconds(22));

        var rendered = RenderDialog(WithEntry(new MediaPoolEntry { MediaId = video.Id }), PoolPurpose.Ads);

        var box = rendered.Find(".kh-playlist-dialog__duration");
        Assert.True(box.HasAttribute("disabled"));
        Assert.Equal("A video runs its own length", box.Closest(".kh-hint")!.QuerySelector(".kh-hint__text")!.TextContent.Trim());
    }

    /// <summary>An older line may carry one from before; it would mean nothing, so it isn't kept.</summary>
    [Fact]
    public void Save_AVideoEntry_StoresNoDuration()
    {
        MediaPool? saved = null;
        var video = Media("spot.mp4", "MP4", TimeSpan.FromSeconds(22));
        var rendered = RenderDialog(
            WithEntry(new MediaPoolEntry { MediaId = video.Id, Duration = TimeSpan.FromSeconds(7) }),
            PoolPurpose.Ads, pool => saved = pool);

        Assert.Null(rendered.Find(".kh-playlist-dialog__duration").GetAttribute("value"));
        rendered.Find(".kh-button--primary").Click();

        Assert.Null(Assert.Single(saved!.Entries).Duration);
    }

    [Fact]
    public void AStillOrSoundOnlyEntry_KeepsItsDuration()
    {
        MediaPool? saved = null;
        var still = Media("card.png", "PNG", null);
        var sound = Media("voice.mp3", "MP3", TimeSpan.FromSeconds(30));
        var rendered = RenderDialog(new MediaPool
        {
            Name = "Spots",
            Purpose = PoolPurpose.Ads,
            Entries =
            [
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = still.Id, Duration = TimeSpan.FromSeconds(12) },
                new MediaPoolEntry { Id = Guid.NewGuid(), AudioMediaId = sound.Id, Position = 1, Duration = TimeSpan.FromSeconds(8) },
            ],
        }, PoolPurpose.Ads, pool => saved = pool);

        Assert.All(rendered.FindAll(".kh-playlist-dialog__duration"), box => Assert.False(box.HasAttribute("disabled")));
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal([TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(8)], saved!.Entries.Select(e => e.Duration));
    }

    /// <summary>A video whose length couldn't be read at import plays only for the Duration the host
    /// typed (AdService skips the line without one), so an edit and Save must not take it away.</summary>
    [Fact]
    public void AVideoOfUnknownLength_KeepsAnEditableDurationThroughSave()
    {
        MediaPool? saved = null;
        var video = Media("spot.webm", "WEBM", null);
        var rendered = RenderDialog(
            WithEntry(new MediaPoolEntry { MediaId = video.Id, Duration = TimeSpan.FromSeconds(20) }),
            PoolPurpose.Ads, pool => saved = pool);

        var box = rendered.Find(".kh-playlist-dialog__duration");
        Assert.False(box.HasAttribute("disabled"));
        Assert.Equal("20", box.GetAttribute("value"));

        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single(saved!.Entries).Duration);
    }

    [Fact]
    public void AVideoOfUnknownLength_SavesTheDurationTyped()
    {
        MediaPool? saved = null;
        var video = Media("spot.webm", "WEBM", null);
        var rendered = RenderDialog(WithEntry(new MediaPoolEntry { MediaId = video.Id }), PoolPurpose.Ads, pool => saved = pool);

        rendered.Find(".kh-playlist-dialog__duration").Change("15");
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(TimeSpan.FromSeconds(15), Assert.Single(saved!.Entries).Duration);
    }

    /// <summary>A length of zero is no length: the ad side refuses it, so the line needs the host's.</summary>
    [Fact]
    public void AVideoOfZeroLength_IsTreatedAsUnknown()
    {
        MediaPool? saved = null;
        var video = Media("spot.webm", "WEBM", TimeSpan.Zero);
        var rendered = RenderDialog(
            WithEntry(new MediaPoolEntry { MediaId = video.Id, Duration = TimeSpan.FromSeconds(9) }),
            PoolPurpose.Ads, pool => saved = pool);

        Assert.False(rendered.Find(".kh-playlist-dialog__duration").HasAttribute("disabled"));
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(TimeSpan.FromSeconds(9), Assert.Single(saved!.Entries).Duration);
    }

    /// <summary>Nothing to say how long it runs, so the box claims no default the ad side won't use.</summary>
    [Fact]
    public void DurationPlaceholder_AVideoOfUnknownLength_IsBlank()
    {
        var video = Media("spot.webm", "WEBM", null);

        var rendered = RenderDialog(WithEntry(new MediaPoolEntry { MediaId = video.Id }), PoolPurpose.Ads);

        Assert.Equal("", rendered.Find(".kh-playlist-dialog__duration").GetAttribute("placeholder") ?? "");
    }

    /// <summary>Playback and the dialog read one rule: the box is disabled, and shows the length, exactly
    /// when playback ignores the line's Duration.</summary>
    [Theory]
    [InlineData("MP4", 22.0, true)]
    [InlineData("MP4", 0.0, false)]
    [InlineData("MP4", null, false)]
    [InlineData("PNG", 8.0, false)]
    [InlineData("PNG", null, false)]
    public void TheDialogAndPlayback_AgreeOnWhoRunsItsOwnLength(string format, double? seconds, bool runsItsOwn)
    {
        var visual = Media("spot", format, seconds is { } s ? TimeSpan.FromSeconds(s) : null);
        var line = TimeSpan.FromSeconds(999);

        var rendered = RenderDialog(WithEntry(new MediaPoolEntry { MediaId = visual.Id, Duration = line }), PoolPurpose.Ads);
        var disabled = rendered.Find(".kh-playlist-dialog__duration").HasAttribute("disabled");
        var runsFor = AdChannels.RunsFor(new AdPlayback { Visual = visual, Duration = line });

        Assert.Equal(runsItsOwn, runsFor != line);
        Assert.Equal(runsFor != line, disabled);
    }

    [Fact]
    public void TheDialogAndPlayback_AgreeOnALineWhoseMediaIsMissing()
    {
        var line = TimeSpan.FromSeconds(999);
        var rendered = RenderDialog(WithEntry(new MediaPoolEntry { MediaId = Guid.NewGuid(), Duration = line }), PoolPurpose.Ads);

        Assert.False(rendered.Find(".kh-playlist-dialog__duration").HasAttribute("disabled"));
        Assert.Equal(line, AdChannels.RunsFor(new AdPlayback { Duration = line }));
    }

    /// <summary>A line whose media can't be read is of unknown length: never cleared.</summary>
    [Fact]
    public void ALineWhoseMediaIsMissing_KeepsItsDuration()
    {
        MediaPool? saved = null;
        var rendered = RenderDialog(
            WithEntry(new MediaPoolEntry { MediaId = Guid.NewGuid(), Duration = TimeSpan.FromSeconds(9) }),
            PoolPurpose.Ads, pool => saved = pool);

        Assert.False(rendered.Find(".kh-playlist-dialog__duration").HasAttribute("disabled"));
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(TimeSpan.FromSeconds(9), Assert.Single(saved!.Entries).Duration);
    }

    /// <summary>Duration is an ad rule; a break music line keeps whatever it holds.</summary>
    [Fact]
    public void Save_ABreakMusicPlaylist_LeavesAVideoLinesDurationAlone()
    {
        MediaPool? saved = null;
        var video = Media("spot.mp4", "MP4", TimeSpan.FromSeconds(22));
        var pool = WithEntry(new MediaPoolEntry { MediaId = video.Id, Duration = TimeSpan.FromSeconds(7) });
        pool.Purpose = PoolPurpose.BreakMusic;

        var rendered = RenderDialog(pool, PoolPurpose.BreakMusic, p => saved = p);
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(TimeSpan.FromSeconds(7), Assert.Single(saved!.Entries).Duration);
    }

    /// <summary>Registers the row so the dialog can read its format and length back by id.</summary>
    private Media Media(string title, string format, TimeSpan? duration)
    {
        var media = new Media
        {
            Id = Guid.NewGuid(),
            FilePath = $"/media/{title}",
            Title = title,
            Format = format,
            Duration = duration,
            Status = MediaStatus.Ready,
        };

        _rows[media.Id] = media;

        return media;
    }

    /// <summary>Choosing only fills the field, so a wrong pick is retyped rather than deleted.</summary>
    [Fact]
    public async Task ChoosingARow_DoesNotAddIt()
    {
        var dialog = RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic);
        var combo = OpenPicker(dialog);

        var row = (await combo.Instance.Search!("jazz")).First();
        await combo.InvokeAsync(() => combo.Instance.ValueChanged.InvokeAsync(row));

        Assert.Empty(dialog.FindAll("tbody tr"));
    }

    [Fact]
    public async Task PressingAdd_AddsTheChosenRowAndCollapsesAgain()
    {
        var dialog = RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic);
        var combo = OpenPicker(dialog);

        var row = (await combo.Instance.Search!("jazz")).First();
        await combo.InvokeAsync(() => combo.Instance.ValueChanged.InvokeAsync(row));

        dialog.FindAll("button").First(button => button.TextContent.Contains("Add")).Click();

        Assert.Single(dialog.FindAll("tbody tr"));

        // Back to the button: the row it made is the confirmation.
        Assert.Empty(dialog.FindComponents<ComboBox<EditPlaylistDialog.AddChoice>>());
    }

    [Fact]
    public void TheAddControl_RestsAsASingleButton()
    {
        var dialog = RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic);

        Assert.Empty(dialog.FindComponents<ComboBox<EditPlaylistDialog.AddChoice>>());
        Assert.Contains(dialog.FindAll("button"), button => button.TextContent.Contains("Add entry"));
    }

    /// <summary>The picker is revealed, not resident: nothing to find until Add entry is pressed.</summary>
    private static IRenderedComponent<ComboBox<EditPlaylistDialog.AddChoice>> OpenPicker(
        IRenderedComponent<EditPlaylistDialog> dialog)
    {
        dialog.FindAll("button").First(button => button.TextContent.Contains("Add entry")).Click();

        return dialog.FindComponent<ComboBox<EditPlaylistDialog.AddChoice>>();
    }

    /// <summary>Opening a long playlist read its rows one query at a time before anything showed.</summary>
    [Fact]
    public async Task Opening_ReadsEveryEntrysRowsInOneCall_AndKeepsTheEntryOrder()
    {
        var first = Media("first.mp4", "MP4", TimeSpan.FromSeconds(10));
        var second = Media("second.png", "PNG", null);
        var voice = Media("voice.mp3", "MP3", TimeSpan.FromSeconds(20));
        var third = Media("third.mp4", "MP4", TimeSpan.FromSeconds(30));

        // Answered back to front: the batch read promises no order, the playlist keeps its own.
        _media.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(call => (IReadOnlyList<Media>)[.. call.Arg<IEnumerable<Guid>>().Reverse().Select(id => _rows[id])]);

        var pool = new MediaPool
        {
            Name = "Spots",
            Purpose = PoolPurpose.Ads,
            Entries =
            [
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = first.Id, Position = 0 },
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = second.Id, AudioMediaId = voice.Id, Position = 1 },
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = third.Id, Position = 2 },
            ],
        };

        var rendered = RenderDialog(pool, PoolPurpose.Ads);

        Assert.Equal(
            ["first.mp4", "second.png", "third.mp4"],
            rendered.FindAll("tbody tr > td.kh-table__cell--fill").Select(cell => cell.FirstChild!.TextContent.Trim()));
        await _media.Received(1).ReadManyAsync(Arg.Is<IEnumerable<Guid>>(ids =>
            ids.Order().SequenceEqual(new[] { first.Id, second.Id, voice.Id, third.Id }.Order())));
        await _media.DidNotReceive().ReadAsync(Arg.Any<Guid>());
    }

    private static MediaPool WithEntry(MediaPoolEntry entry)
    {
        entry.Id = Guid.NewGuid();

        return new MediaPool { Name = "Spots", Purpose = PoolPurpose.Ads, Entries = [entry] };
    }

    private static MediaPool WithOneEntry(PoolPurpose purpose) => new()
    {
        Name = purpose == PoolPurpose.Ads ? "Spots" : "Beds",
        Purpose = purpose,
        Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid(), Position = 0 }],
    };

    [Fact]
    public void AdFields_AreShown_ForAnAdPlaylist()
    {
        var rendered = RenderDialog(new MediaPool { Name = "Spots" }, PoolPurpose.Ads);

        Assert.Contains("When these ads play", rendered.Markup);
    }

    // Host-only takes no number, so offering one describes a schedule that is not running.
    [Fact]
    public void TheIntervalField_IsHidden_ForAHostOnlyTrigger()
    {
        var rendered = RenderDialog(new MediaPool
        {
            Name = "Spots",
            AdTrigger = AdTriggerMode.HostOnly,
        }, PoolPurpose.Ads);

        Assert.Empty(rendered.FindAll("#playlist-interval"));
    }

    /// <summary>The idle trigger fires once, as the last queued song ends; "whenever nobody is
    /// queued" read as ads all through an empty room.</summary>
    [Fact]
    public void TheIdleTrigger_ReadsAfterTheLastQueuedSong()
    {
        var rendered = RenderDialog(new MediaPool { Name = "Spots" }, PoolPurpose.Ads);

        var option = rendered.FindAll("#playlist-trigger option")
            .Single(o => o.GetAttribute("value") == nameof(AdTriggerMode.OnIdle));
        Assert.Equal("After the last queued song", option.TextContent.Trim());
    }

    [Fact]
    public void TheIntervalField_IsShown_ForAnEveryNTrigger()
    {
        var rendered = RenderDialog(new MediaPool
        {
            Name = "Spots",
            AdTrigger = AdTriggerMode.EveryNPerformances,
        }, PoolPurpose.Ads);

        Assert.NotEmpty(rendered.FindAll("#playlist-interval"));
    }

    [Fact]
    public void WeightColumn_IsShown_OnlyForAWeightedPlaylist()
    {
        var weighted = RenderDialog(new MediaPool
        {
            Name = "Beds",
            SelectionMode = PoolSelectionMode.Weighted,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid() }],
        });

        Assert.Contains("Weight", weighted.Markup);

        var shuffled = RenderDialog(new MediaPool
        {
            Name = "Beds",
            SelectionMode = PoolSelectionMode.Shuffle,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid() }],
        });

        Assert.DoesNotContain(">Weight<", shuffled.Markup);
    }

    [Fact]
    public void Save_ReportsThePlaylistWithItsEntriesRenumbered()
    {
        MediaPool? saved = null;

        var rendered = RenderDialog(new MediaPool
        {
            Name = "Beds",
            Entries =
            [
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid(), Position = 7 },
                new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid(), Position = 3 },
            ],
        }, PoolPurpose.BreakMusic, pool => saved = pool);

        rendered.Find(".kh-button--primary").Click();

        Assert.NotNull(saved);
        Assert.Equal([0, 1], saved!.Entries.Select(e => e.Position));
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("500", 240)]
    [InlineData("12", 12)]
    public void Save_ClampsTheAdInterval(string typed, int expected)
    {
        MediaPool? saved = null;
        var rendered = RenderDialog(new MediaPool { Name = "Spots", AdTrigger = AdTriggerMode.EveryNMinutes },
            PoolPurpose.Ads, pool => saved = pool);

        Assert.Equal("240", rendered.Find("#playlist-interval").GetAttribute("max"));
        rendered.Find("#playlist-interval").Change(typed);
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(expected, saved!.AdTriggerInterval);
    }

    [Theory]
    [InlineData("150", 100)]
    [InlineData("100", 100)]
    [InlineData("40", 40)]
    public void Save_ClampsAnEntrysWeight(string typed, int expected)
    {
        MediaPool? saved = null;
        var rendered = RenderDialog(new MediaPool
        {
            Name = "Beds",
            SelectionMode = PoolSelectionMode.Weighted,
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid() }],
        }, PoolPurpose.BreakMusic, pool => saved = pool);

        Assert.Equal("100", rendered.Find(".kh-playlist-dialog__weight").GetAttribute("max"));
        rendered.Find(".kh-playlist-dialog__weight").Change(typed);
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(expected, Assert.Single(saved!.Entries).Weight);
    }

    [Theory]
    [InlineData("0.5", 1)]
    [InlineData("1000", 300)]
    [InlineData("45", 45)]
    public void Save_ClampsAnAdEntrysDuration(string typed, double expectedSeconds)
    {
        MediaPool? saved = null;
        var rendered = RenderDialog(new MediaPool
        {
            Name = "Spots",
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid() }],
        }, PoolPurpose.Ads, pool => saved = pool);

        Assert.Equal("300", rendered.Find(".kh-playlist-dialog__duration").GetAttribute("max"));
        rendered.Find(".kh-playlist-dialog__duration").Change(typed);
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), Assert.Single(saved!.Entries).Duration);
    }

    /// <summary>A number field always speaks with a point, whatever the machine's language, so a
    /// German machine must neither read "12.5" as 125 nor write "12,5" back into the field.</summary>
    [Fact]
    public void AnAdsSeconds_ReadAndShownWithAPoint_OnAMachineThatWritesACommaInstead()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            MediaPool? saved = null;
            var rendered = RenderDialog(new MediaPool
            {
                Name = "Spots",
                Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid(), Duration = TimeSpan.FromSeconds(7.5) }],
            }, PoolPurpose.Ads, pool => saved = pool);

            Assert.Equal("7.5", rendered.Find(".kh-playlist-dialog__duration").GetAttribute("value"));

            rendered.Find(".kh-playlist-dialog__duration").Change("12.5");
            rendered.Find(".kh-button--primary").Click();

            Assert.Equal(TimeSpan.FromSeconds(12.5), Assert.Single(saved!.Entries).Duration);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // Cancel has to leave the stored playlist alone, so the dialog edits a copy.
    [Fact]
    public void Editing_DoesNotMutateTheStoredPlaylist()
    {
        var stored = new MediaPool
        {
            Name = "Beds",
            Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = Guid.NewGuid(), Position = 5 }],
        };

        var rendered = RenderDialog(stored);
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(5, stored.Entries[0].Position);
    }

    [Fact]
    public void Save_WithNoName_ReportsNothing()
    {
        MediaPool? saved = null;

        var rendered = RenderDialog(new MediaPool { Name = "" }, PoolPurpose.BreakMusic, pool => saved = pool);
        rendered.Find(".kh-button--primary").Click();

        Assert.Null(saved);
    }

    /// <summary>Save stayed live and did nothing, with no word why: a host who began with the
    /// entries saw a dead button. The field says so, as the other edit dialogs' names do.</summary>
    [Fact]
    public void Save_WithNoName_FlagsTheNameField_UntilOneIsTyped()
    {
        var rendered = RenderDialog(new MediaPool { Name = "  " }, PoolPurpose.Ads);
        Assert.Empty(rendered.FindAll(".validation-message"));

        rendered.Find(".kh-button--primary").Click();

        Assert.Equal("Name is required.", rendered.Find(".kh-venue-settings__field .validation-message").TextContent.Trim());
        Assert.Contains("invalid", rendered.Find("#playlist-name").ClassList);

        rendered.Find("#playlist-name").Change("Spots");

        Assert.Empty(rendered.FindAll(".validation-message"));
        Assert.DoesNotContain("invalid", rendered.Find("#playlist-name").ClassList);
    }

    [Fact]
    public void Save_WithNoName_ThenReopened_StartsClean()
    {
        var rendered = RenderDialog(new MediaPool { Name = "" }, PoolPurpose.Ads);
        rendered.Find(".kh-button--primary").Click();

        rendered.Render(parameters => parameters.Add(p => p.IsOpen, false));
        rendered.Render(parameters => parameters.Add(p => p.IsOpen, true));

        Assert.Empty(rendered.FindAll(".validation-message"));
    }

    // The page owns the purpose, so the dialog saves whatever it was opened for.
    [Fact]
    public void Save_ReportsThePurposeThePageOpenedItFor()
    {
        MediaPool? saved = null;

        var rendered = RenderDialog(new MediaPool { Name = "Spots" }, PoolPurpose.Ads, pool => saved = pool);
        rendered.Find(".kh-button--primary").Click();

        Assert.Equal(PoolPurpose.Ads, saved?.Purpose);
    }

    private static async Task<IReadOnlyList<Media>> SearchThrough(IRenderedComponent<EditPlaylistDialog> dialog, string term)
        => await (Task<IReadOnlyList<Media>>)typeof(EditPlaylistDialog)
            .GetMethod("SearchMediaAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(dialog.Instance, [term])!;

    // An ad is a video, a sound or a still; break music is a record. Never the karaoke library,
    // because those are backing tracks with no singer on them.
    [Fact]
    public async Task TheMediaPicker_SearchesOnlyWhatThePurposeCanUse()
    {
        var beds = RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic);
        await SearchThrough(beds, "any");

        await _media.Received().SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
            Arg.Any<SortDescriptor?>(),
            Arg.Is<MediaSearchOptions>(o => o.Types!.SequenceEqual(new[] { MediaType.Audio })));

        _media.ClearReceivedCalls();

        var spots = RenderDialog(new MediaPool { Name = "Spots" }, PoolPurpose.Ads);
        await SearchThrough(spots, "any");

        await _media.Received().SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
            Arg.Any<SortDescriptor?>(),
            Arg.Is<MediaSearchOptions>(o =>
                o.Types!.SequenceEqual(new[] { MediaType.Video, MediaType.Audio, MediaType.Image })));
    }

    // Two characters cannot reach the trigram index, so they fall to a substring match that hits
    // the artist as well. Typing "ti" once returned every row, because every artist is "…artist".
    [Fact]
    public void TheMediaPicker_DoesNotSearchBelowTheTrigramMinimum()
    {
        var combo = OpenPicker(RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic));

        Assert.True(combo.Instance.MinimumSearchLength >= 3);
    }

    // The search covers the artist, so a row matched on its artist looks like a mistake when only
    // the title is shown.
    [Fact]
    public async Task TheMediaPicker_ShowsTheArtistBesideTheTitle()
    {
        var combo = OpenPicker(RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic));

        // Driven through the search, so this is the label the picker actually offers rather than
        // one the test handed to DisplayName itself.
        var rows = await combo.Instance.Search!("jazz");

        Assert.Contains(rows, row => row.Label == "Elevator Jazz - Someone");
    }

    [Fact]
    public async Task TheMediaPicker_WithNoArtistToShow_ShowsJustTheTitle()
    {
        var combo = OpenPicker(RenderDialog(new MediaPool { Name = "Spots" }, PoolPurpose.Ads));

        var rows = await combo.Instance.Search!("happy");

        Assert.Contains(rows, row => row.Label == "Happy Hour Spot");
    }

    /// <summary>Headings draw wherever the group changes and never reorder, so media comes first.</summary>
    [Fact]
    public async Task ThePicker_OffersMediaAndPlaylistsUnderTheirOwnHeadings()
    {
        // Stubbed before rendering: the dialog reads the playlists once, as it opens.
        _pools.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>())
            .Returns(Task.FromResult<IReadOnlyList<MediaPool>>(
                [new MediaPool { Id = Guid.NewGuid(), Name = "House Spots" }]));

        var combo = OpenPicker(RenderDialog(new MediaPool { Name = "Spots" }, PoolPurpose.Ads));

        var groups = (await combo.Instance.Search!("")).Select(row => row.Group).ToList();

        Assert.Contains("Media", groups);
        Assert.Contains("Playlists", groups);
        Assert.True(groups.IndexOf("Media") < groups.IndexOf("Playlists"), "media has to be listed first");
    }

    // Capped: the box is for finding one row, and a thousand of them help nobody.
    [Fact]
    public async Task TheMediaPicker_CapsWhatItAsksFor()
    {
        var dialog = RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic);
        await SearchThrough(dialog, "any");

        await _media.Received().SearchAsync(Arg.Any<string>(), 1, 50,
            Arg.Any<SortDescriptor?>(), Arg.Any<MediaSearchOptions>());
    }

    // Never the whole library: preloading every row was fine at four and is not at a few thousand.
    [Fact]
    public void TheDialog_NeverBulkReadsTheLibrary()
    {
        RenderDialog(new MediaPool { Name = "Beds" }, PoolPurpose.BreakMusic);

        _media.DidNotReceive().ReadAllByTypesAsync(Arg.Any<MediaType[]>());
    }
}
