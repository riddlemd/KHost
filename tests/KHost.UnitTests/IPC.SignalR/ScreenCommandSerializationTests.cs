using KHost.Abstractions.Models;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using KHost.IPC.SignalR.Contracts;

namespace KHost.UnitTests.IPC.SignalR;

// Guards ScreenIpcSerializer's contract: commands must serialize through their base type or the
// $type discriminator is dropped and the receiver's base-typed deserialize throws.
public class ScreenCommandSerializationTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    // Every concrete command must appear here. The RegisteredCommands_… tests fail if this
    // drifts from the [JsonDerivedType] list.
    private static readonly Dictionary<string, ScreenCommandBase> Samples = new()
    {
        [nameof(LoadMediaCommand)] = new LoadMediaCommand { StreamUrl = "/music/x.mp4", Reload = true },
        [nameof(PlayCommand)] = new PlayCommand(),
        [nameof(PauseCommand)] = new PauseCommand(),
        [nameof(StopCommand)] = new StopCommand { FadeDuration = TimeSpan.FromSeconds(2) },
        [nameof(SeekCommand)] = new SeekCommand { Position = TimeSpan.FromSeconds(42) },
        [nameof(SetShortPiecesCommand)] = new SetShortPiecesCommand { Pieces = [new ShortPiece(0, 100)] },
        [nameof(SetVolumeCommand)] = new SetVolumeCommand { Volume = 0.75f },
        [nameof(SetSongVolumeCommand)] = new SetSongVolumeCommand { Volume = 140 },
        [nameof(SetStemVolumeCommand)] = new SetStemVolumeCommand
        {
            Role = AudioTrackRole.Lead,
            Volume = 40,
        },
        [nameof(LoadBackgroundCommand)] = new LoadBackgroundCommand { StreamUrl = "/music/bed.m3u8", AutoPlay = true, FadeIn = TimeSpan.FromSeconds(1.5) },
        [nameof(PlayBackgroundCommand)] = new PlayBackgroundCommand(),
        [nameof(PauseBackgroundCommand)] = new PauseBackgroundCommand(),
        [nameof(StopBackgroundCommand)] = new StopBackgroundCommand { FadeDuration = TimeSpan.FromSeconds(2) },
        [nameof(MuteBackgroundCommand)] = new MuteBackgroundCommand { Muted = true, Fade = TimeSpan.FromSeconds(1.5) },
        [nameof(SetBackgroundVolumeCommand)] = new SetBackgroundVolumeCommand { Volume = 0.4f },
        [nameof(ShowImageCommand)] = new ShowImageCommand { Url = "http://host/media/image/abc", Scaling = ImageScaling.Fill },
        [nameof(HideImageCommand)] = new HideImageCommand { ForSong = true },
        [nameof(SetTimedLyricsCommand)] = new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics
            {
                DurationSeconds = 362.1,
                Bounds = new LyricBox(0, 0, 640, 360),
                Pages =
                [
                    new LyricPage
                    {
                        ShowFromSeconds = 1.5,
                        ShowUntilSeconds = 6.25,
                        Active = new LyricColor(255, 240, 0),
                        Inactive = new LyricColor(255, 255, 255),
                        Lines =
                        [
                            new LyricLine
                            {
                                Position = new LyricBox(40, 120, 560, 48),
                                Syllables =
                                [
                                    new LyricSyllable(1.5, 1.9, "Turn"),
                                    new LyricSyllable(1.9, 2.4, " a"),
                                    new LyricSyllable(2.4, 3.0, "round"),
                                ],
                            },
                        ],
                    },
                ],
            },
        },
        [nameof(SetSystemAudioCommand)] = new SetSystemAudioCommand { Allowed = true },
        [nameof(SetVisualizerCommand)] = new SetVisualizerCommand { Enabled = true, PresetUrl = "http://host/media/visualizer-presets/Mine?v=1", Brightness = 80, Saturation = 150, Sensitivity = 200, LevelsUrl = "http://host/media/levels/abc", VideoUrl = "http://host/media/backdrops/def", VenuePalette = ["#6c63ff", "#c8b6ff", "#0b0a1a"], Idle = true },
        [nameof(SetScreenThemeCommand)] = new SetScreenThemeCommand
        {
            Background = "#010101",
            LyricsSung = "#020202",
            LyricsUnsung = "#030303",
            LyricsOutline = "#040404",
            IntroText = "#050505",
            IntroOutline = "#060606",
            NextSingerText = "#070707",
            NextSingerName = "#080808",
            NextSingerPanel = "#090909",
            BreakMusicCardText = "#0a0a0a",
            BreakMusicCardBackground = "#0b0b0b",
            QrCodeFrame = "#0c0c0c",
            QrCodeCaption = "#0d0d0d",
            NextSingerPanelEdgeColor = "#0e0e0e",
            NextSingerWordEdgeColor = "#0f0f0f",
            NextSingerPanelOpacity = 85,
            NextSingerPanelBlur = "strong",
            NextSingerPanelEdge = "thin",
            NextSingerWordEdge = "glow",
            NextSingerFullStrengthLines = true,
            NextSingerNameSize = "large",
        },
        [nameof(HideNextSingerCommand)] = new HideNextSingerCommand(),
        [nameof(CloseWindowCommand)] = new CloseWindowCommand(),
        [nameof(ShowNextSingerCommand)] = new ShowNextSingerCommand
        {
            Singer = "Ada",
            Song = "Total Eclipse of the Heart",
            Artist = "Bonnie Tyler",
            Background = NextSingerBackground.Visualisation,
            Visualizer = new SetVisualizerCommand { Enabled = true, BuiltIn = "ambient-embers", Brightness = 90 },
        },
        [nameof(SetScreenLayoutCommand)] = new SetScreenLayoutCommand
        {
            Items =
            [
                new ScreenLayoutPlacement { Item = ScreenItem.Marquee, Slot = ScreenSlot.Top, Order = 1, Moments = ScreenMoments.BetweenSingers },
                new ScreenLayoutPlacement { Item = ScreenItem.SingerName, Slot = ScreenSlot.Top, Order = 0, Size = ScreenItemSize.Large, Moments = ScreenMoments.Singing },
                new ScreenLayoutPlacement { Item = ScreenItem.UpNext, Slot = ScreenSlot.Bottom, Order = 0, Size = ScreenItemSize.ExtraLarge, Moments = ScreenMoments.Singing },
                new ScreenLayoutPlacement { Item = ScreenItem.VenueLogo, Slot = ScreenSlot.Off },
            ],
            TopGap = 1,
            BottomGap = 0,
            MarginTop = 0.5,
            MarginBottom = 5.1,
            MarginLeft = 1,
            MarginRight = 2.5,
        },
        [nameof(SetScreenStateCommand)] = new SetScreenStateCommand { PerformanceUnderWay = true },

        // One per kind of content, and one with nothing to show.
        [$"{nameof(SetScreenComponentCommand)}:{nameof(MarqueeContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.Marquee,
            Content = new MarqueeContent
            {
                Entries =
                [
                    new MarqueeSegment { Text = "Ada", Kind = MarqueeSegmentKind.Singer },
                    new MarqueeSegment { Text = "", Kind = MarqueeSegmentKind.Separator },
                    new MarqueeSegment { Text = "Grace", Kind = MarqueeSegmentKind.Singer },
                ],
                Message = "Happy hour until 8",
                BackgroundColor = "#101820",
                TextColor = "#f2f2f5",
                SingerColor = "#ff8800",
                SongColor = "#00ffaa",
                DividerColor = "#8888ff",
                DividerGlyph = "•",
                BackgroundOpacityPercent = 40,
                FontSizePixels = 36,
                ScrollSpeed = 140,
                PinLabel = true,
                OncePerPass = true,
            },
        },
        [$"{nameof(SetScreenComponentCommand)}:{nameof(QrCodeContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.GuestQrCode,
            Content = new QrCodeContent { ImageUrl = "data:image/svg+xml;base64,PHN2Zy8+", Caption = "Scan to join the queue", Modules = 25, SafeZone = 2 },
        },
        [$"{nameof(SetScreenComponentCommand)}:{nameof(BreakMusicCardContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.BreakMusicCard,
            Content = new BreakMusicCardContent { Title = "Slow Signal", Artist = "Harbor Lights" },
        },
        [$"{nameof(SetScreenComponentCommand)}:{nameof(SongTitleContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.SongTitle,
            Content = new SongTitleContent { Title = "Neon Harbor", Artist = "The Static Hours" },
        },
        [$"{nameof(SetScreenComponentCommand)}:{nameof(SingerNameContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.SingerName,
            Content = new SingerNameContent { Name = "Jess" },
        },
        [$"{nameof(SetScreenComponentCommand)}:{nameof(UpNextContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.UpNext,
            Content = new UpNextContent { Singer = "Marco", Song = "Paper Comets" },
        },
        [$"{nameof(SetScreenComponentCommand)}:{nameof(VenueLogoContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.VenueLogo,
            Content = new VenueLogoContent { ImageUrl = "http://host/media/image/logo" },
        },
        [$"{nameof(SetScreenComponentCommand)}:{nameof(HostLogoContent)}"] = new SetScreenComponentCommand
        {
            Item = ScreenItem.HostLogo,
            Content = new HostLogoContent { ImageUrl = "http://host/media/image/kj" },
        },
        [$"{nameof(SetScreenComponentCommand)}:nothing"] = new SetScreenComponentCommand { Item = ScreenItem.LyricProgress, Content = null },
    };

    public static TheoryData<string> CommandNames => [.. Samples.Keys];

    private static IReadOnlyList<Type> ConcreteSubtypesOf<TBase>() =>
        [.. typeof(TBase).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(TBase).IsAssignableFrom(t))];

    private static IReadOnlyList<Type> RegisteredSubtypesOf<TBase>() =>
        [.. typeof(TBase).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(a => a.DerivedType)];

    [Fact]
    public void SerializeByRuntimeType_OmitsDiscriminator()
    {
        IScreenCommand cmd = new LoadMediaCommand { StreamUrl = "/music/x.mp4" };

        // Mimics SignalR passing the argument as its concrete runtime type.
        var json = JsonSerializer.Serialize(cmd, cmd.GetType(), Options);

        Assert.DoesNotContain("$type", json);
    }

    [Theory]
    [MemberData(nameof(CommandNames))]
    public void EveryCommand_SerializedByBaseType_EmitsDiscriminatorAndRoundTrips(string commandName)
    {
        var original = Samples[commandName];

        var json = JsonSerializer.Serialize(original, typeof(ScreenCommandBase), Options);

        Assert.Contains("$type", json);

        var back = JsonSerializer.Deserialize<ScreenCommandBase>(json, Options);

        Assert.NotNull(back);
        Assert.IsType(original.GetType(), back);
    }

    /// <summary>Every color and the palette arrive as sent: a dropped one would draw in the screen's own.</summary>
    [Fact]
    public void RoundTrip_KeepsEveryScreenThemeColorAndTheVenuePalette()
    {
        foreach (var name in new[] { nameof(SetScreenThemeCommand), nameof(SetVisualizerCommand) })
        {
            var original = Samples[name];
            var back = JsonSerializer.Deserialize<ScreenCommandBase>(JsonSerializer.Serialize(original, typeof(ScreenCommandBase), Options), Options);

            Assert.Equivalent(original, back, strict: true);
        }
    }

    /// <summary>The screen places, draws and picks its moment from these alone; a field lost on the
    /// wire is a component in the wrong place, saying the wrong thing, or at the wrong time.</summary>
    [Fact]
    public void RoundTrip_KeepsTheWholeLayoutEveryComponentsContentAndTheState()
    {
        foreach (var (name, original) in Samples.Where(s => s.Value is SetScreenLayoutCommand or SetScreenComponentCommand or SetScreenStateCommand))
        {
            var back = JsonSerializer.Deserialize<ScreenCommandBase>(JsonSerializer.Serialize(original, typeof(ScreenCommandBase), Options), Options);

            Assert.True(back is not null, name);
            Assert.Equivalent(original, back, strict: true);
        }
    }

    /// <summary>Each kind of content arrives as itself, so the screen draws it from its own fields.</summary>
    [Fact]
    public void RoundTrip_EachComponentsContent_ArrivesAsItsOwnType()
    {
        foreach (var command in Samples.Values.OfType<SetScreenComponentCommand>())
        {
            var back = Assert.IsType<SetScreenComponentCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
                JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

            Assert.Equal(command.Item, back.Item);
            Assert.Equal(command.Content?.GetType(), back.Content?.GetType());
        }
    }

    /// <summary>Nothing to show arrives as nothing, not as an empty thing to draw.</summary>
    [Fact]
    public void RoundTrip_NoContent_StaysNone()
    {
        var json = JsonSerializer.Serialize(new SetScreenComponentCommand { Item = ScreenItem.UpNext }, typeof(ScreenCommandBase), Options);

        Assert.Null(Assert.IsType<SetScreenComponentCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options)).Content);
    }

    /// <summary>The lyric bar's content rides the words, with no placement of its own.</summary>
    [Fact]
    public void RoundTrip_KeepsTheLyricProgress()
    {
        var command = new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 200, Bounds = new LyricBox(0, 0, 640, 360) },
            Progress = new ScreenLyricProgress
            {
                Mode = LyricProgress.Bars,
                LastWordSeconds = 150,
                DurationSeconds = 200,
                Lanes = [new ScreenLyricLane("#0080ff", [new ScreenSungSpan(10, 20)])],
            },
        };

        var back = Assert.IsType<SetTimedLyricsCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

        Assert.Equivalent(command.Progress, back.Progress, strict: true);
    }

    /// <summary>A line's alignment reaches the screen, or a centered line is drawn at its box's edge.</summary>
    [Fact]
    public void RoundTrip_KeepsALinesAlignment()
    {
        var command = new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics
            {
                DurationSeconds = 200,
                Bounds = new LyricBox(0, 0, 640, 360),
                Pages = [new LyricPage { ShowFromSeconds = 0, ShowUntilSeconds = 9, Lines = [new LyricLine { Alignment = LyricAlignment.Center }] }],
            },
        };

        var back = Assert.IsType<SetTimedLyricsCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

        Assert.Equal(LyricAlignment.Center, back.Lyrics!.Pages[0].Lines[0].Alignment);
    }

    [Fact]
    public void RoundTrip_PreservesLoadMediaPayload()
    {
        var json = JsonSerializer.Serialize(
            (ScreenCommandBase)new LoadMediaCommand { StreamUrl = "http://host/media/a/stream.m3u8" },
            typeof(ScreenCommandBase), Options);

        var back = Assert.IsType<LoadMediaCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options));
        Assert.Equal("http://host/media/a/stream.m3u8", back.StreamUrl);
    }

    [Fact]
    public void RoundTrip_KeepsAHidesBlank()
    {
        var json = JsonSerializer.Serialize((ScreenCommandBase)new HideImageCommand { Blank = true }, typeof(ScreenCommandBase), Options);

        Assert.True(Assert.IsType<HideImageCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options)).Blank);
    }

    [Fact]
    public void RoundTrip_KeepsTheBlankUnderAnAd()
    {
        var json = JsonSerializer.Serialize(
            (ScreenCommandBase)new ShowImageCommand { Url = "http://host/media/image/ad", IsAd = true, Blank = true },
            typeof(ScreenCommandBase), Options);

        Assert.True(Assert.IsType<ShowImageCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options)).Blank);
    }

    [Fact]
    public void RoundTrip_KeepsTheVisualizersVideo()
    {
        var json = JsonSerializer.Serialize(
            (ScreenCommandBase)new SetVisualizerCommand { Enabled = true, VideoUrl = "http://host/media/backdrops/abc", Brightness = 70, Saturation = 40 },
            typeof(ScreenCommandBase), Options);

        var back = Assert.IsType<SetVisualizerCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options));
        Assert.Equal(("http://host/media/backdrops/abc", 70, 40), (back.VideoUrl, back.Brightness, back.Saturation));
    }

    /// <summary>Lost on the wire, a CD+G would be smoothed back into a blur on the screen.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundTrip_KeepsWhetherTheStreamIsGraphicsOnly(bool graphicsOnly)
    {
        var json = JsonSerializer.Serialize(
            (ScreenCommandBase)new LoadMediaCommand { StreamUrl = "http://host/media/a/stream.m3u8", IsGraphicsOnly = graphicsOnly },
            typeof(ScreenCommandBase), Options);

        var back = Assert.IsType<LoadMediaCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options));
        Assert.Equal(graphicsOnly, back.IsGraphicsOnly);
    }

    [Fact]
    public void RoundTrip_KeepsTheSingerAStemAndALevelBelongTo()
    {
        var load = new LoadMediaCommand
        {
            Stems = [new StemSource(2, AudioTrackRole.Lead, "http://host/l.ogg", 0) { Voice = "♀" }],
        };
        var level = new SetStemVolumeCommand { Role = AudioTrackRole.Lead, Voice = "♀", Volume = 55 };

        var loaded = Assert.IsType<LoadMediaCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(load, typeof(ScreenCommandBase), Options), Options));
        var moved = Assert.IsType<SetStemVolumeCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(level, typeof(ScreenCommandBase), Options), Options));

        // Lost on the wire, a named singer's stem would answer to the unnamed lead's fader.
        Assert.Equal("♀", Assert.Single(loaded.Stems).Voice);
        Assert.Equal("♀", moved.Voice);
    }

    /// <summary>The timing travels as the contract type itself, so everything the screen draws
    /// between the words has to survive the wire as well as the words do.</summary>
    [Fact]
    public void RoundTrip_KeepsTheCountInsAndLeadIns()
    {
        var countIn = new LyricCountIn
        {
            StartSeconds = 165.38,
            EndSeconds = 186.4,
            Position = new LyricBox(60, 282.5, 520, 35),
            StepSeconds = 1,
            Steps = 4,
            Active = new LyricColor(245, 44, 119),
            Inactive = new LyricColor(253, 215, 230),
            Border = new LyricColor(0, 0, 0),
            BorderWidth = 2.5,
        };
        var command = new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics
            {
                DurationSeconds = 300,
                Bounds = new LyricBox(0, 0, 640, 377.5),
                CountIns = [countIn],
                Pages = [new LyricPage { ShowFromSeconds = 185.2, ShowUntilSeconds = 189.4, Lines = [new LyricLine { LeadIn = new LyricLeadIn(185.2, 110.5) { ArriveAtSyllable = 3 } }] }],
            },
        };

        var back = Assert.IsType<SetTimedLyricsCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

        Assert.Equal(countIn, Assert.Single(back.Lyrics!.CountIns));
        Assert.Equal(new LyricLeadIn(185.2, 110.5) { ArriveAtSyllable = 3 }, back.Lyrics.Pages[0].Lines[0].LeadIn);
    }

    [Fact]
    public void RoundTrip_KeepsTheIntroCard()
    {
        var command = new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) },
            Intro = new ScreenIntroCard { Title = "Africa", Artist = "Toto", Singer = "DJ P" },
        };

        var back = Assert.IsType<SetTimedLyricsCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

        Assert.NotNull(back.Intro);
        Assert.Equal(("Africa", "Toto", "DJ P"), (back.Intro.Title, back.Intro.Artist, back.Intro.Singer));
    }

    /// <summary>Dropped on the wire, a song whose words start at once would start at once.</summary>
    [Fact]
    public void RoundTrip_KeepsTheLeadIn()
    {
        var command = new SetTimedLyricsCommand
        {
            Lyrics = new TimedLyrics { DurationSeconds = 90, Bounds = new LyricBox(0, 0, 640, 360) },
            LeadInSeconds = 3.8,
        };

        var back = Assert.IsType<SetTimedLyricsCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

        Assert.Equal(3.8, back.LeadInSeconds);
    }

    /// <summary>A song without a card must arrive without one, not with an empty card to draw.</summary>
    [Fact]
    public void RoundTrip_NoIntroCard_StaysNone()
    {
        var command = new SetTimedLyricsCommand { Lyrics = null };

        var back = Assert.IsType<SetTimedLyricsCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

        Assert.Null(back.Intro);
    }

    [Fact]
    public void RoundTrip_PreservesCommandPayloads()
    {
        static T RoundTrip<T>(T command) where T : ScreenCommandBase
        {
            var json = JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options);
            return Assert.IsType<T>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options));
        }

        Assert.Equal(TimeSpan.FromSeconds(42), RoundTrip(new SeekCommand { Position = TimeSpan.FromSeconds(42) }).Position);
        Assert.Equal(0.75f, RoundTrip(new SetVolumeCommand { Volume = 0.75f }).Volume);
        Assert.Equal(TimeSpan.FromSeconds(2), RoundTrip(new StopCommand { FadeDuration = TimeSpan.FromSeconds(2) }).FadeDuration);
        Assert.Null(RoundTrip(new StopCommand()).FadeDuration);

        // The role names the voice across the wire, so it has to survive as itself rather than as
        // whatever number the enum happens to sit at.
        var stem = RoundTrip(new SetStemVolumeCommand { Role = AudioTrackRole.Backing, Volume = 65 });
        Assert.Equal(AudioTrackRole.Backing, stem.Role);
        Assert.Equal(65, stem.Volume);
    }

    [Fact]
    public void SongVolume_RoundTrips_OnItsOwnAndOnTheLoad()
    {
        static T RoundTrip<T>(T command) where T : ScreenCommandBase
        {
            var json = JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options);
            return Assert.IsType<T>(JsonSerializer.Deserialize<ScreenCommandBase>(json, Options));
        }

        Assert.Equal(140, RoundTrip(new SetSongVolumeCommand { Volume = 140 }).Volume);
        Assert.Equal(60, RoundTrip(new LoadMediaCommand { SongVolume = 60 }).SongVolume);
        Assert.Equal(100, RoundTrip(new LoadMediaCommand()).SongVolume);
    }

    /// <summary>The colors, opacity, glyph and segment kinds all have to survive the wire, or a
    /// venue's chosen look reaches the screen as its own default instead.</summary>
    [Fact]
    public void RoundTrip_KeepsTheMarqueesColorsOpacityAndSegments()
    {
        var command = (MarqueeContent)((SetScreenComponentCommand)Samples[$"{nameof(SetScreenComponentCommand)}:{nameof(MarqueeContent)}"]).Content!;

        var back = Assert.IsType<MarqueeContent>(Assert.IsType<SetScreenComponentCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(new SetScreenComponentCommand { Item = ScreenItem.Marquee, Content = command }, typeof(ScreenCommandBase), Options), Options)).Content);

        Assert.Equal(command.SingerColor, back.SingerColor);
        Assert.Equal(command.SongColor, back.SongColor);
        Assert.Equal(command.DividerColor, back.DividerColor);
        Assert.Equal(command.DividerGlyph, back.DividerGlyph);
        Assert.Equal(command.BackgroundOpacityPercent, back.BackgroundOpacityPercent);
        Assert.Equal(
            command.Entries.Select(s => (s.Kind, s.Text)),
            back.Entries.Select(s => (s.Kind, s.Text)));
    }

    /// <summary>Zero opacity is a real, fully-transparent choice; it must not round-trip as null,
    /// which the venue's "never chosen" reads as instead.</summary>
    [Fact]
    public void RoundTrip_ZeroOpacity_StaysZeroNotNull()
    {
        var command = new SetScreenComponentCommand { Item = ScreenItem.Marquee, Content = new MarqueeContent { BackgroundOpacityPercent = 0 } };

        var back = Assert.IsType<SetScreenComponentCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(command, typeof(ScreenCommandBase), Options), Options));

        Assert.Equal(0, Assert.IsType<MarqueeContent>(back.Content).BackgroundOpacityPercent);
    }

    [Fact]
    public void RegisteredCommands_CoverEveryConcreteCommandType()
    {
        var missing = ConcreteSubtypesOf<ScreenCommandBase>()
            .Except(RegisteredSubtypesOf<ScreenCommandBase>())
            .Select(t => t.Name)
            .OrderBy(n => n);

        Assert.True(!missing.Any(),
            $"Missing [JsonDerivedType] on ScreenCommandBase for: {string.Join(", ", missing)}");
    }

    [Fact]
    public void RegisteredStates_CoverEveryConcreteStateType()
    {
        var missing = ConcreteSubtypesOf<ScreenStateBase>()
            .Except(RegisteredSubtypesOf<ScreenStateBase>())
            .Select(t => t.Name)
            .OrderBy(n => n);

        Assert.True(!missing.Any(),
            $"Missing [JsonDerivedType] on ScreenStateBase for: {string.Join(", ", missing)}");
    }

    [Fact]
    public void SampleCommands_CoverEveryRegisteredCommandType()
    {
        var covered = Samples.Values.Select(c => c.GetType());

        var uncovered = RegisteredSubtypesOf<ScreenCommandBase>()
            .Except(covered)
            .Select(t => t.Name)
            .OrderBy(n => n);

        Assert.True(!uncovered.Any(),
            $"No round-trip sample for: {string.Join(", ", uncovered)}");
    }

    [Fact]
    public void RegisteredContents_CoverEveryConcreteContentType()
    {
        var missing = ConcreteSubtypesOf<ScreenComponentContent>()
            .Except(RegisteredSubtypesOf<ScreenComponentContent>())
            .Select(t => t.Name)
            .OrderBy(n => n);

        Assert.True(!missing.Any(),
            $"Missing [JsonDerivedType] on ScreenComponentContent for: {string.Join(", ", missing)}");
    }

    [Fact]
    public void SampleCommands_CoverEveryKindOfContent()
    {
        var covered = Samples.Values.OfType<SetScreenComponentCommand>().Select(c => c.Content?.GetType()).OfType<Type>();

        var uncovered = RegisteredSubtypesOf<ScreenComponentContent>()
            .Except(covered)
            .Select(t => t.Name)
            .OrderBy(n => n);

        Assert.True(!uncovered.Any(), $"No round-trip sample for: {string.Join(", ", uncovered)}");
        Assert.Contains(Samples.Values.OfType<SetScreenComponentCommand>(), c => c.Content is null);
    }

    [Fact]
    public void ContentDiscriminators_AreUnique()
    {
        var duplicates = typeof(ScreenComponentContent)
            .GetCustomAttributes<JsonDerivedTypeAttribute>()
            .GroupBy(a => a.TypeDiscriminator?.ToString())
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);

        Assert.True(!duplicates.Any(), $"Duplicate content discriminators: {string.Join(", ", duplicates)}");
    }

    [Fact]
    public void CommandDiscriminators_AreUnique()
    {
        var duplicates = typeof(ScreenCommandBase)
            .GetCustomAttributes<JsonDerivedTypeAttribute>()
            .GroupBy(a => a.TypeDiscriminator?.ToString())
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);

        Assert.True(!duplicates.Any(),
            $"Duplicate $type discriminators: {string.Join(", ", duplicates)}");
    }

    [Fact]
    public void State_SerializeByBaseType_RoundTrips()
    {
        ScreenStateBase state = new ScreenPlaybackState
        {
            StreamUrl = "http://192.168.1.10:5251/media/abc123/stream.m3u8",
            IsPlaying = true,
            Position = TimeSpan.FromSeconds(5),
        };

        var json = JsonSerializer.Serialize(state, typeof(ScreenStateBase), Options);
        var back = JsonSerializer.Deserialize<ScreenStateBase>(json, Options);

        var playback = Assert.IsType<ScreenPlaybackState>(back);
        Assert.True(playback.IsPlaying);
        Assert.Equal("http://192.168.1.10:5251/media/abc123/stream.m3u8", playback.StreamUrl);
    }

    // The two states share a base, so a background report that deserialized as playback would be
    // read by PlaybackService as the song's own position.
    [Fact]
    public void BackgroundState_SerializeByBaseType_RoundTripsAsItsOwnType()
    {
        ScreenStateBase state = new ScreenBackgroundState { HasEnded = true };

        var json = JsonSerializer.Serialize(state, typeof(ScreenStateBase), Options);
        var back = JsonSerializer.Deserialize<ScreenStateBase>(json, Options);

        var background = Assert.IsType<ScreenBackgroundState>(back);
        Assert.True(background.HasEnded);
    }

    /// <summary>A short version's pieces survive the wire with the load (Beta: short mode).</summary>
    [Fact]
    public void LoadMedia_ShortPieces_RoundTrip()
    {
        var load = new LoadMediaCommand { ShortPieces = [new ShortPiece(10, 40), new ShortPiece(60, 100)] };

        var loaded = Assert.IsType<LoadMediaCommand>(JsonSerializer.Deserialize<ScreenCommandBase>(
            JsonSerializer.Serialize(load, typeof(ScreenCommandBase), Options), Options));

        Assert.Equal([new ShortPiece(10, 40), new ShortPiece(60, 100)], loaded.ShortPieces);
    }
}
