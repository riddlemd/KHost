using KHost.Domain.Services.Playback;
using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.ShortMode;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Both sliders emit a value per pixel; only the value released reaches the service.</summary>
public class SongControlsTests : BunitContext
{
    private const string Trigger = ".kh-song-controls__trigger";
    private const string Sliders = ".kh-song-control--slider .kh-song-control__track";
    private const string Values = ".kh-song-control__value";

    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly ISongVolumeControl _songVolume = Substitute.For<ISongVolumeControl>();
    private Venue? _venue = new() { Name = "Bar 21" };
    private readonly KHostTestServices _defaults;

    public SongControlsTests()
    {
        _defaults = this.AddKHostTestDefaults();

        _venues.ReadSelectedVenueAsync().Returns(_ => _venue);

        Services.AddSingleton(_playback);
        Services.AddSingleton(_venues);

        _songVolume.SongVolume.Returns(100);
        Services.AddSingleton(_songVolume);
    }

    // --- song volume ---

    /// <summary>Last, under the voices, on every song: 0-200 in fives, resting at the file's own level.</summary>
    [Fact]
    public void SongVolume_IsTheLastRow_0To200_RestingAt100()
    {
        var cut = Open();

        var song = cut.FindAll(Sliders)[^1];
        Assert.Equal("Output Volume", Labels(cut)[^1]);
        Assert.Equal("0", song.GetAttribute("min"));
        Assert.Equal("200", song.GetAttribute("max"));
        Assert.Equal("5", song.GetAttribute("step"));
        Assert.Equal("100", song.GetAttribute("value"));
        Assert.Equal("100%", cut.FindAll(Values)[^1].TextContent.Trim());
        Assert.Contains("--fill:transparent", song.GetAttribute("style"));
    }

    /// <summary>A line sets it apart from the song's own controls, in either shape, and only it.</summary>
    [Theory]
    [InlineData(SongControlStyle.Sliders)]
    [InlineData(SongControlStyle.Dials)]
    public void OutputVolume_IsSetApartByADivider_RightBeforeIt(SongControlStyle style)
    {
        _venue!.Settings.SongControlStyle = style;
        GiveVocalTracks();

        var list = Open().Find(".kh-song-control-list");

        var divider = Assert.Single(list.QuerySelectorAll(".kh-song-control-list__divider"));
        Assert.Equal("Output Volume", divider.NextElementSibling!.QuerySelector(".kh-song-control__label")!.TextContent.Trim());
        Assert.Equal("true", divider.GetAttribute("aria-hidden"));
    }

    /// <summary>Its hover says the level is the song's, kept for next time; the others keep their name.</summary>
    [Fact]
    public void OutputVolume_Hover_SaysItIsSavedPerSong()
    {
        var cut = Open();

        const string hint = "Output volume: saved per song, so this song plays at this level every time";
        Assert.Equal(hint, cut.FindAll(Sliders)[^1].GetAttribute("title"));
        Assert.Equal(hint, cut.FindAll(".kh-song-control__label")[^1].GetAttribute("title"));
        Assert.Equal("Key", cut.FindAll(".kh-song-control__label")[0].GetAttribute("title"));
        Assert.Null(cut.FindAll(Sliders)[0].GetAttribute("title"));
    }

    [Fact]
    public void OutputVolume_AsADial_HoverSaysItIsSavedPerSong()
    {
        _venue!.Settings.SongControlStyle = SongControlStyle.Dials;

        var dial = Open().FindAll(".kh-song-control--dial")[^1];

        Assert.Equal("Output volume: saved per song, so this song plays at this level every time", dial.GetAttribute("title"));
    }

    [Fact]
    public void SongVolume_LetGo_SetsTheSongVolume()
    {
        var cut = Open();

        cut.FindAll(Sliders)[^1].Change("140");

        _songVolume.Received(1).SetSongVolumeAsync(140);
    }

    /// <summary>Painted from 100, the middle: green up to a boost, red down to a cut.</summary>
    [Theory]
    [InlineData(150, "--from-frac:0.5000;--to-frac:0.7500;--fill:var(--kh-success)")]
    [InlineData(50, "--from-frac:0.2500;--to-frac:0.5000;--fill:var(--kh-danger)")]
    public void SongVolume_IsPaintedFromItsRest(int volume, string style)
    {
        _songVolume.SongVolume.Returns(volume);

        var cut = Open();

        Assert.Equal(style, cut.FindAll(Sliders)[^1].GetAttribute("style"));
    }

    /// <summary>A file turned up or down marks the trigger, like a moved key, and says so.</summary>
    [Fact]
    public void Trigger_ASongVolumeMoved_IsMarked_AndSaysIt()
    {
        _songVolume.SongVolume.Returns(140);

        var cut = Render<SongControls>();

        Assert.NotEmpty(cut.FindAll(".kh-song-controls__icon--on"));
        Assert.Equal("Performance Settings: key 0, tempo 0%, output volume 140%",
            cut.Find(".kh-song-controls__trigger").GetAttribute("title"));
    }

    [Fact]
    public void Trigger_EverythingAtRest_IsNotMarked()
    {
        var cut = Render<SongControls>();

        Assert.Empty(cut.FindAll(".kh-song-controls__icon--on"));
    }

    [Fact]
    public void Dragging_TellsTheServiceOnlyTheValueLetGoOf()
    {
        var cut = Open();
        var key = cut.FindAll(Sliders)[0];

        key.Input("2");
        key.Input("4");
        key.Change("4");

        // Each value the service hears is a database write, an announcement and a settle restarted.
        _playback.DidNotReceive().SetPitchAsync(2);
        _playback.Received(1).SetPitchAsync(4);
    }

    [Fact]
    public void Dragging_MovesTheReadoutBeforeItIsLetGoOf()
    {
        var cut = Open();

        cut.FindAll(Sliders)[0].Input("-3");

        // The thumb is under the host's finger; a readout that waited for the settle would lag it.
        Assert.Equal("−3", cut.FindAll(Values)[0].TextContent.Trim());
    }

    [Fact]
    public void TempoSlider_CommitsAPercentage()
    {
        var cut = Open();
        var tempo = cut.FindAll(Sliders)[1];

        tempo.Change("-20");

        _playback.Received(1).SetTempoAsync(-20);
        Assert.Equal("−20%", cut.FindAll(Values)[1].TextContent.Trim());
    }

    [Fact]
    public void Reopening_DiscardsADragThatWasNeverLetGoOf()
    {
        _playback.Pitch.Returns(-2);

        var cut = Open();
        cut.FindAll(Sliders)[0].Input("5");

        // Closed without a change event, so nothing was committed and nothing announced. The only
        // thing that puts the thumb back where the song actually is, is reading it again on open.
        cut.Find(Trigger).Click();
        cut.Find(Trigger).Click();

        Assert.Equal("−2", cut.FindAll(Values)[0].TextContent.Trim());
    }

    [Fact]
    public void Sliders_SpanTheRangeTheServiceAccepts()
    {
        var cut = Open();
        var sliders = cut.FindAll(Sliders);

        // A slider wider than the clamp lets a host drag to a value that silently snaps back.
        Assert.Equal("-6", sliders[0].GetAttribute("min"));
        Assert.Equal("6", sliders[0].GetAttribute("max"));
        Assert.Equal("-50", sliders[1].GetAttribute("min"));
        Assert.Equal("50", sliders[1].GetAttribute("max"));
        Assert.Equal("5", sliders[1].GetAttribute("step"));
    }

    [Fact]
    public void Readouts_StartFromWhatIsLoaded()
    {
        _playback.Pitch.Returns(-2);
        _playback.Tempo.Returns(15);

        var cut = Open();
        var values = cut.FindAll(Values);

        Assert.Equal("−2", values[0].TextContent.Trim());
        Assert.Equal("+15%", values[1].TextContent.Trim());
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(2, "kh-song-control__value--up")]
    [InlineData(-2, "kh-song-control__value--down")]
    public void Readout_TakesItsColourFromTheSign(int pitch, string? expected)
    {
        _playback.Pitch.Returns(pitch);

        var cut = Open();
        var className = cut.FindAll(Values)[0].ClassName ?? "";

        // The number and the bar must never disagree about which way the song moved.
        if (expected is null)
        {
            Assert.DoesNotContain("--up", className);
            Assert.DoesNotContain("--down", className);
        }
        else
        {
            Assert.Contains(expected, className);
        }
    }

    /// <summary>Named for everything the panel holds, not only key and tempo, and still says what moved.</summary>
    [Theory]
    [InlineData(0, 0, "Performance Settings")]
    [InlineData(2, 0, "Performance Settings: key +2, tempo 0%, output volume 100%")]
    public void Trigger_IsTitledPerformanceSettings_WithWhatMoved(int pitch, int tempo, string title)
    {
        _playback.Pitch.Returns(pitch);
        _playback.Tempo.Returns(tempo);

        var cut = Render<SongControls>();

        Assert.Equal(title, cut.Find(".kh-song-controls__trigger").GetAttribute("title"));
    }

    [Fact]
    public void Track_PaintsNothingAtRest()
    {
        _playback.Pitch.Returns(0);

        var cut = Open();

        // No line at zero: an untouched panel should read as untouched.
        Assert.Contains("--fill:transparent", cut.FindAll(Sliders)[0].GetAttribute("style"));
    }

    [Fact]
    public void Track_PaintsRightwardInGreen_AndLeftwardInRed()
    {
        _playback.Pitch.Returns(3);
        _playback.Tempo.Returns(-25);

        var cut = Open();
        var sliders = cut.FindAll(Sliders);

        // Key +3 of −6..+6: from the centre (0.5) rightward to 0.75.
        var key = sliders[0].GetAttribute("style")!;
        Assert.Contains("--from-frac:0.5000", key);
        Assert.Contains("--to-frac:0.7500", key);
        Assert.Contains("--fill:var(--kh-success)", key);

        // Tempo −25 of ±50: leftward from 0.25 back to the centre.
        var tempo = sliders[1].GetAttribute("style")!;
        Assert.Contains("--from-frac:0.2500", tempo);
        Assert.Contains("--to-frac:0.5000", tempo);
        Assert.Contains("--fill:var(--kh-danger)", tempo);
    }

    [Fact]
    public void Track_PaintsAVolumeFromTheLeft_NotTheMiddle()
    {
        GiveVocalTracks();
        _playback.LeadVolume.Returns(40);

        var cut = Open();
        var lead = cut.FindAll(Sliders)[3].GetAttribute("style")!;

        // A volume has no negative side, so its rest is the left edge.
        Assert.Contains("--from-frac:0.0000", lead);
        Assert.Contains("--to-frac:0.4000", lead);
        Assert.Contains("--fill:var(--kh-success)", lead);
    }

    [Fact]
    public void VocalRows_AreHidden_ForAnOrdinarySingleTrackSong()
    {
        var cut = Open();

        // Most songs carry one audio stream; offering faders for voices that are not there
        // would be two controls that do nothing.
        Assert.Equal(3, cut.FindAll(Sliders).Count);
    }

    [Fact]
    public void VocalRows_AppearForAFileThatShipsItsVoicesApart()
    {
        GiveVocalTracks();

        var cut = Open();

        Assert.Equal(5, cut.FindAll(Sliders).Count);
    }

    [Fact]
    public void VocalRows_ShowOnlyTheVoicesTheFileHas()
    {
        _playback.AudioTracks.Returns<IReadOnlyList<AudioTrack>>(
        [
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Lead, "Lead Vocal"),
        ]);

        var cut = Open();

        // A file with no harmonies gets no backing fader.
        Assert.Equal(4, cut.FindAll(Sliders).Count);
        Assert.DoesNotContain("Backing", cut.Markup);
    }

    [Fact]
    public void VocalSliders_CommitOnRelease()
    {
        GiveVocalTracks();

        var cut = Open();
        var sliders = cut.FindAll(Sliders);

        sliders[3].Change("60");
        sliders[2].Change("35");

        _playback.Received(1).SetLeadVolumeAsync(60);
        _playback.Received(1).SetBackingVolumeAsync(35);
    }

    [Fact]
    public void Trigger_IsNotMarkedByTheVocalLevels()
    {
        GiveVocalTracks();
        _playback.CurrentPerformance.Returns(new Performance { SingerId = Guid.NewGuid() });
        _playback.LeadVolume.Returns(0);
        _playback.BackingVolume.Returns(100);

        var cut = Render<SongControls>();

        // Those are where every song starts, so counting them marks the trigger all night.
        Assert.Empty(cut.FindAll(".kh-song-controls__icon--on"));
    }

    [Fact]
    public void Panel_DrawsDials_WhenTheSettingSaysSo()
    {
        _venue!.Settings.SongControlStyle = SongControlStyle.Dials;
        GiveVocalTracks();

        var cut = Open();

        Assert.Equal(5, cut.FindAll(".kh-song-control--dial").Count);
        Assert.Empty(cut.FindAll(".kh-song-control--slider"));
    }

    /// <summary>The shape is the selected venue's (or tonight's host's): another venue picked, or
    /// a save in Edit Venue, redraws it without a reload.</summary>
    [Fact]
    public void Panel_FollowsTheSelectedVenue()
    {
        GiveVocalTracks();
        var cut = Open();

        _venue = new Venue { Name = "Club", Settings = { SongControlStyle = SongControlStyle.Dials } };
        _defaults.Broker.Announce(new SelectedVenueChanged());

        cut.WaitForAssertion(() => Assert.Equal(5, cut.FindAll(".kh-song-control--dial").Count));
    }

    /// <summary>With no venue there is no choice to read: sliders, as before the move.</summary>
    [Fact]
    public void Panel_NoVenue_DrawsSliders()
    {
        _venue = null;
        GiveVocalTracks();

        var cut = Open();

        Assert.Equal(5, cut.FindAll(".kh-song-control--slider").Count);
    }

    [Fact]
    public void Panel_DrawsSlidersByDefault()
    {
        GiveVocalTracks();

        var cut = Open();

        Assert.Equal(5, cut.FindAll(".kh-song-control--slider").Count);
        Assert.Empty(cut.FindAll(".kh-song-control--dial"));
    }

    [Fact]
    public void Dials_CommitTheSameValuesAsSliders()
    {
        _venue!.Settings.SongControlStyle = SongControlStyle.Dials;
        GiveVocalTracks();

        var cut = Open();
        var grips = cut.FindAll(".kh-song-control__grip");

        grips[0].Change("-3");
        grips[2].Change("45");

        // Both shapes drive the same values; only the drawing differs.
        _playback.Received(1).SetPitchAsync(-3);
        _playback.Received(1).SetBackingVolumeAsync(45);
    }

    [Theory]
    [InlineData(0, "transparent")]
    [InlineData(3, "var(--kh-success)")]
    [InlineData(-3, "var(--kh-danger)")]
    public void Dial_ColoursItsArcBySign(int pitch, string expected)
    {
        _venue!.Settings.SongControlStyle = SongControlStyle.Dials;
        _playback.Pitch.Returns(pitch);

        var cut = Open();

        // A round cap paints a dot even on a zero-length dash, so rest has to draw in nothing
        // rather than draw nothing.
        var arcs = cut.FindAll(".kh-song-control--dial .kh-song-control__arc circle");
        Assert.Equal(expected, arcs[1].GetAttribute("stroke"));
    }

    [Fact]
    public void Dial_PushesTheArcToWhereTheSpanStarts()
    {
        _venue!.Settings.SongControlStyle = SongControlStyle.Dials;
        _playback.Tempo.Returns(25);

        var cut = Open();
        var arc = cut.FindAll(".kh-song-control--dial .kh-song-control__arc circle")[3];

        // Tempo +25 of ±50 runs from the centre of the travel to three quarters along it. The
        // segment is dashed to its own length and pushed there by a negative offset.
        Assert.Equal("30.63 163.36", arc.GetAttribute("stroke-dasharray"));
        Assert.Equal("-61.26", arc.GetAttribute("stroke-dashoffset"));
    }

    [Fact]
    public void VocalRows_ADuetWithALeadPerSinger_GetsAFaderPerSingerUnderTheirCaption()
    {
        GiveTracks(
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Backing, "Backing Vocal"),
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
            new AudioTrack(3, AudioTrackRole.Lead, "Lead Vocal (♀)") { Voice = "♀" });

        var cut = Open();

        // As a familiar karaoke product lays it out: no fader for the music, and no shared lead where each singer has one.
        Assert.Equal(["Key", "Tempo", "Backing Vocals", "♂", "♀", "Output Volume"], Labels(cut));
    }

    [Fact]
    public void VocalRows_ASharedUncaptionedLead_IsOneLeadVocalFader()
    {
        GiveTracks(
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Lead, "Lead Vocal"));

        var cut = Open();

        Assert.Equal(["Key", "Tempo", "Lead Vocal", "Output Volume"], Labels(cut));
    }

    [Fact]
    public void VocalRows_APlainKit_IsBackingThenLead()
    {
        GiveVocalTracks();

        var cut = Open();

        Assert.Equal(["Key", "Tempo", "Backing Vocals", "Lead Vocal", "Output Volume"], Labels(cut));
    }

    [Fact]
    public void VocalRows_TwoLeadsForOneSinger_ShareOneFader()
    {
        GiveTracks(
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" });

        var cut = Open();

        Assert.Equal(["Key", "Tempo", "♂", "Output Volume"], Labels(cut));
    }

    [Fact]
    public void SingerFader_StartsAtThatSingersLevel_AndCommitsToThatSinger()
    {
        GiveTracks(
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal (♀)") { Voice = "♀" });
        _playback.VoiceVolumes.Returns(new Dictionary<string, int> { ["♂"] = 25, ["♀"] = 0 });

        var cut = Open();
        var sliders = cut.FindAll(Sliders);

        Assert.Equal("25%", cut.FindAll(Values)[2].TextContent.Trim());

        sliders[3].Change("45");

        _playback.Received(1).SetVoiceVolumeAsync("♀", 45);
        _playback.DidNotReceive().SetVoiceVolumeAsync("♂", Arg.Any<int>());
        _playback.DidNotReceive().SetLeadVolumeAsync(Arg.Any<int>());
        Assert.Equal("45%", cut.FindAll(Values)[3].TextContent.Trim());
    }

    private void GiveTracks(params AudioTrack[] tracks) =>
        _playback.AudioTracks.Returns<IReadOnlyList<AudioTrack>>(tracks);

    private static List<string> Labels(IRenderedComponent<SongControls> cut) =>
        [.. cut.FindAll(".kh-song-control__label").Select(label => label.TextContent.Trim())];

    private void GiveVocalTracks() =>
        _playback.AudioTracks.Returns<IReadOnlyList<AudioTrack>>(
        [
            new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
            new AudioTrack(1, AudioTrackRole.Backing, "Backing Vocal"),
            new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal"),
        ]);

    [Fact]
    public void ClosedTrigger_SaysWhenTheSongIsNotAsRecorded()
    {
        _playback.CurrentPerformance.Returns(new Performance { SingerId = Guid.NewGuid() });
        _playback.Pitch.Returns(2);

        var cut = Render<SongControls>();

        // A host who left the last song down two semitones will not think to open the panel.
        Assert.NotEmpty(cut.FindAll(".kh-song-controls__icon--on"));
        Assert.Contains("+2", cut.Find(Trigger).GetAttribute("title"));
    }

    [Fact]
    public void ClosedTrigger_IsUnmarked_ForASongAsRecorded()
    {
        _playback.CurrentPerformance.Returns(new Performance { SingerId = Guid.NewGuid() });

        var cut = Render<SongControls>();

        Assert.Empty(cut.FindAll(".kh-song-controls__icon--on"));
    }

    [Fact]
    public void Escape_ClosesThePanel()
    {
        var cut = Open();

        cut.Find(".kh-song-controls").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(cut.FindAll(Sliders));
    }

    [Fact]
    public void ClickingAway_ClosesThePanel()
    {
        var cut = Open();

        cut.Find(".kh-song-controls__scrim").Click();

        Assert.Empty(cut.FindAll(Sliders));
    }

    [Fact]
    public void Trigger_IsDisabled_WithNoSongLoaded()
    {
        var cut = Render<SongControls>();

        // There is nothing to transpose, and opening would offer controls that go nowhere.
        Assert.True(cut.Find(Trigger).HasAttribute("disabled"));
    }

    /// <summary>Renders with a song loaded and the panel open, which is where the sliders live.</summary>
    /// <summary>Playback refuses key and tempo while a short version plays, so the sliders hold
    /// still rather than show a change that never happened.</summary>
    [Fact]
    public void DuringAShortVersion_KeyAndTempoAreLocked()
    {
        PlayingShort();

        var cut = Open();
        var sliders = cut.FindAll(Sliders);

        Assert.True(sliders[0].HasAttribute("disabled"));
        Assert.True(sliders[1].HasAttribute("disabled"));
    }

    [Fact]
    public void AShortVersionEndingMidPanel_FreesKeyAndTempo()
    {
        PlayingShort();
        var cut = Open();

        Services.GetRequiredService<IShortPlayback>().Set(null, null);

        cut.WaitForAssertion(() => Assert.False(cut.FindAll(Sliders)[0].HasAttribute("disabled")));
    }

    [Fact]
    public void ASongInFull_KeyAndTempoMove()
        => Assert.False(Open().FindAll(Sliders)[0].HasAttribute("disabled"));

    private Media PlayingShort()
    {
        var media = new Media { Id = Guid.NewGuid(), Title = "War Pigs", FilePath = "/karafun/17570.kit" };
        _playback.CurrentMedia.Returns(media);
        var plan = new ShortPlan { RulesVersion = 1, AudioHash = "x", DurationSeconds = 100, Cuts = [new ShortCut(40, 60, 0.9, 0)] };
        Services.GetRequiredService<IShortPlayback>().Set(media.Id, plan.Timeline());
        return media;
    }

    private IRenderedComponent<SongControls> Open()
    {
        _playback.CurrentPerformance.Returns(new Performance { SingerId = Guid.NewGuid() });

        var cut = Render<SongControls>();
        cut.Find(Trigger).Click();

        return cut;
    }
}
