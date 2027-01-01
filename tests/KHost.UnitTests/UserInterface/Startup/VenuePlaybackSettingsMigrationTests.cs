using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using KHost.UserInterface.Startup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Startup;

// MIGRATION: tests of VenuePlaybackSettingsMigration; remove with it (no supported update path before 2.7.0)
/// <summary>Playback App Settings that moved to the venue: an install from before the move keeps
/// what it had at every venue. Real overlay file, real reload.</summary>
public class VenuePlaybackSettingsMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-playback-migration-{Guid.NewGuid():n}");
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly Venue _bar = new() { Id = Guid.NewGuid(), Name = "Bar" };
    private readonly Venue _club = new() { Id = Guid.NewGuid(), Name = "Club" };
    private IConfigurationRoot? _configuration;

    public VenuePlaybackSettingsMigrationTests()
    {
        Directory.CreateDirectory(_directory);
        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue> { Items = [_bar, _club] });
    }

    private string OverlayPath => Path.Combine(_directory, AppSettingsService.OverlayFileName);

    public void Dispose()
    {
        (_configuration as IDisposable)?.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private VenuePlaybackSettingsMigration Start()
    {
        (_configuration as IDisposable)?.Dispose();
        _configuration = new ConfigurationBuilder().AddJsonFile(OverlayPath, optional: true, reloadOnChange: false).Build();

        var settings = new AppSettingsService(
            _configuration, Substitute.For<IFFmpegService>(), Substitute.For<IBreakMusicService>(), _directory);

        return new VenuePlaybackSettingsMigration(settings, _venues, NullLogger<VenuePlaybackSettingsMigration>.Instance);
    }

    [Fact]
    public async Task RunAsync_NothingSaved_TouchesNothing()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "PitchSettleDelay": "00:00:01" } }""");
        var before = await File.ReadAllTextAsync(OverlayPath);

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(before, await File.ReadAllTextAsync(OverlayPath));
    }

    // --- Stop after the last lyric ---

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheOutroStopAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "OutroStopSeconds": 3, "OutroStopLastSeconds": 3, "PitchSettleDelay": "00:00:01" } }""");

        await Start().RunAsync();

        Assert.Equal(3, _bar.Settings.OutroStopSeconds);
        Assert.Equal(3, _club.Settings.OutroStopSeconds);
        Assert.Equal(3, _bar.Settings.OutroStopLastSeconds);
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);

        Assert.Null(_configuration!["Playback:OutroStopSeconds"]);
        Assert.Null(_configuration["Playback:OutroStopLastSeconds"]);
        Assert.Equal("00:00:01", _configuration["Playback:PitchSettleDelay"]);
    }

    /// <summary>Off, but with seconds the toggle would turn back on: those are carried alone.</summary>
    [Fact]
    public async Task RunAsync_OffWithRememberedSeconds_CarriesTheSecondsAlone()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "OutroStopSeconds": 0, "OutroStopLastSeconds": 8 } }""");

        await Start().RunAsync();

        Assert.Null(_bar.Settings.OutroStopSeconds);
        Assert.Equal(8, _bar.Settings.OutroStopLastSeconds);
        Assert.Null(_configuration!["Playback:OutroStopSeconds"]);
    }

    /// <summary>Off with the default seconds is what every venue already does: no venue is written.</summary>
    [Fact]
    public async Task RunAsync_OffAndTheDefault_IsForgottenWithoutTouchingAVenue()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "OutroStopSeconds": 0, "OutroStopLastSeconds": 5 } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Playback:OutroStopSeconds"]);
        Assert.Null(_configuration["Playback:OutroStopLastSeconds"]);
    }

    [Theory]
    [InlineData("25", 10)]
    [InlineData("1", 1)]
    public async Task RunAsync_TheOutroStop_IsCarriedAsItWasHonored(string saved, int expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "OutroStopSeconds": {{saved}} } }""");

        await Start().RunAsync();

        Assert.Equal(expected, _bar.Settings.OutroStopSeconds);
    }

    // --- Break music fade ---

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheBreakMusicFadeAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "BreakMusic": { "Provider": "Jukebox", "FadeDuration": "00:00:03" } }""");

        await Start().RunAsync();

        Assert.Equal(3, _bar.Settings.BreakMusicFadeSeconds);
        Assert.Equal(3, _club.Settings.BreakMusicFadeSeconds);
        Assert.Null(_configuration!["BreakMusic:FadeDuration"]);
        Assert.Equal("Jukebox", _configuration["BreakMusic:Provider"]);
    }

    [Theory]
    [InlineData("00:00:01.5")]
    [InlineData("soon")]
    public async Task RunAsync_TheDefaultOrAnUnreadableBreakMusicFade_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "BreakMusic": { "FadeDuration": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["BreakMusic:FadeDuration"]);
    }

    /// <summary>As providers were handed it: never negative.</summary>
    [Fact]
    public async Task RunAsync_ANegativeBreakMusicFade_IsCarriedAsNone()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "BreakMusic": { "FadeDuration": "-00:00:02" } }""");

        await Start().RunAsync();

        Assert.Equal(0, _bar.Settings.BreakMusicFadeSeconds);
    }

    // --- Stop fade ---

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheStopFadeAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08", "PitchSettleDelay": "00:00:01" } }""");

        await Start().RunAsync();

        Assert.Equal(8, _bar.Settings.StopFadeSeconds);
        Assert.Equal(8, _club.Settings.StopFadeSeconds);
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);

        Assert.Null(_configuration!["Playback:StopFadeDuration"]);
        Assert.Equal("00:00:01", _configuration["Playback:PitchSettleDelay"]);
    }

    /// <summary>Once only: with the key gone, a venue's own later fade is never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnStopFade()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08" } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.StopFadeSeconds = 2;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(2, _bar.Settings.StopFadeSeconds);
    }

    /// <summary>Five seconds is what a venue that never chose already fades over, and a value naming
    /// no time could not be honored either: neither is written onto a venue.</summary>
    [Theory]
    [InlineData("00:00:05")]
    [InlineData("soon")]
    public async Task RunAsync_TheDefaultOrAnUnreadableStopFade_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "StopFadeDuration": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_bar.Settings.StopFadeSeconds);
        Assert.Null(_configuration!["Playback:StopFadeDuration"]);
    }

    /// <summary>As the stop honored it: a hand-edited value off the page's choices is kept, one
    /// below zero was no fade, and past the longest honored it is that.</summary>
    [Theory]
    [InlineData("00:00:02.5", 2.5)]
    [InlineData("00:00:07", 7)]
    [InlineData("-00:00:02", 0)]
    [InlineData("00:20:00", 600)]
    public async Task RunAsync_AStopFade_IsCarriedAsItWasHonored(string saved, double expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "StopFadeDuration": "{{saved}}" } }""");

        await Start().RunAsync();

        Assert.Equal(expected, _bar.Settings.StopFadeSeconds);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheStopFadeForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08" } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("00:00:08", await File.ReadAllTextAsync(OverlayPath));
    }

    // --- Default backing vocals volume ---

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheBackingLevelAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "DefaultBackingVolume": 60, "PitchSettleDelay": "00:00:01" } }""");

        await Start().RunAsync();

        Assert.Equal(60, _bar.Settings.DefaultBackingVolume);
        Assert.Equal(60, _club.Settings.DefaultBackingVolume);
        Assert.Null(_configuration!["Playback:DefaultBackingVolume"]);
        Assert.Equal("00:00:01", _configuration["Playback:PitchSettleDelay"]);
    }

    /// <summary>Once only: with the key gone, a venue's own later level is never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnBackingLevel()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "DefaultBackingVolume": 60 } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.DefaultBackingVolume = 20;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(20, _bar.Settings.DefaultBackingVolume);
    }

    /// <summary>Full is what a venue that never chose already starts at; a level past a fader's top
    /// was honored as full; and one naming no number could not be honored at all.</summary>
    [Theory]
    [InlineData("100")]
    [InlineData("140")]
    [InlineData("loud")]
    public async Task RunAsync_FullOrAnUnreadableBackingLevel_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "DefaultBackingVolume": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_bar.Settings.DefaultBackingVolume);
        Assert.Null(_configuration!["Playback:DefaultBackingVolume"]);
    }

    /// <summary>Below silent was honored as silent.</summary>
    [Fact]
    public async Task RunAsync_ABackingLevelBelowSilent_IsCarriedAsSilent()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "DefaultBackingVolume": -5 } }""");

        await Start().RunAsync();

        Assert.Equal(0, _bar.Settings.DefaultBackingVolume);
    }

    /// <summary>Several moved settings at once reach each venue in one save.</summary>
    [Fact]
    public async Task RunAsync_SeveralMovedSettings_AreSavedOncePerVenue()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08", "DefaultBackingVolume": 60 } }""");

        await Start().RunAsync();

        Assert.Equal((8.0, 60), (_bar.Settings.StopFadeSeconds!.Value, _bar.Settings.DefaultBackingVolume!.Value));
        await _venues.Received(1).UpdateAsync(_bar);
        Assert.Null(_configuration!["Playback:StopFadeDuration"]);
        Assert.Null(_configuration["Playback:DefaultBackingVolume"]);
    }

    // --- Color-blind friendly lyrics ---

    [Fact]
    public async Task RunAsync_ColorBlindFriendlyOn_TurnsItOnAtEveryVenue_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "ColorBlindFriendlyLyrics": true, "PitchSettleDelay": "00:00:01" } }""");

        await Start().RunAsync();

        Assert.True(_bar.Settings.ColorBlindFriendlyLyrics);
        Assert.True(_club.Settings.ColorBlindFriendlyLyrics);
        Assert.Null(_configuration!["Playback:ColorBlindFriendlyLyrics"]);
        Assert.Equal("00:00:01", _configuration["Playback:PitchSettleDelay"]);
    }

    /// <summary>Once only: a venue turned off since keeps it off.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenueThatTurnedItOff()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "ColorBlindFriendlyLyrics": true } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.ColorBlindFriendlyLyrics = false;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.False(_bar.Settings.ColorBlindFriendlyLyrics);
    }

    /// <summary>Off is what every venue already does, and a value naming neither read as off.</summary>
    [Theory]
    [InlineData("false")]
    [InlineData("sometimes")]
    public async Task RunAsync_OffOrAnUnreadableColorBlindSetting_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "ColorBlindFriendlyLyrics": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.False(_bar.Settings.ColorBlindFriendlyLyrics);
        Assert.Null(_configuration!["Playback:ColorBlindFriendlyLyrics"]);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheColorBlindSettingForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "ColorBlindFriendlyLyrics": true } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("ColorBlindFriendlyLyrics", await File.ReadAllTextAsync(OverlayPath));
    }

    // --- Song controls (Console section) ---

    [Fact]
    public async Task RunAsync_DialsChosen_GivesEveryVenueDials_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "SongControlStyle": "Dials" }, "Interface": { "CloseDialogsOnOutsideClick": true } }""");

        await Start().RunAsync();

        Assert.Equal(SongControlStyle.Dials, _bar.Settings.SongControlStyle);
        Assert.Equal(SongControlStyle.Dials, _club.Settings.SongControlStyle);
        Assert.Null(_configuration!["Console:SongControlStyle"]);
        Assert.Equal("True", _configuration["Interface:CloseDialogsOnOutsideClick"]);
    }

    /// <summary>Once only: a venue that went back to sliders since keeps them.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnSongControls()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "SongControlStyle": "Dials" } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.SongControlStyle = SongControlStyle.Sliders;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(SongControlStyle.Sliders, _bar.Settings.SongControlStyle);
    }

    /// <summary>Sliders is what every venue already shows, and a word naming no style read as
    /// sliders: neither is written onto a venue.</summary>
    [Theory]
    [InlineData("Sliders")]
    [InlineData("knobs")]
    [InlineData("")]
    public async Task RunAsync_SlidersOrAnUnreadableSongControlStyle_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Console": { "SongControlStyle": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(SongControlStyle.Sliders, _bar.Settings.SongControlStyle);
        Assert.Null(_configuration!["Console:SongControlStyle"]);
    }

    /// <summary>As App Settings read it: any case, and a number naming no style is kept.</summary>
    [Theory]
    [InlineData("dials", SongControlStyle.Dials)]
    [InlineData("1", SongControlStyle.Dials)]
    [InlineData("7", (SongControlStyle)7)]
    public async Task RunAsync_ASongControlStyle_IsCarriedAsItWasRead(string saved, SongControlStyle expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Console": { "SongControlStyle": "{{saved}}" } }""");

        await Start().RunAsync();

        Assert.Equal(expected, _bar.Settings.SongControlStyle);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheSongControlStyleForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "SongControlStyle": "Dials" } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("SongControlStyle", await File.ReadAllTextAsync(OverlayPath));
    }

    /// <summary>Moved settings from different App Settings sections still reach each venue in one save.</summary>
    [Fact]
    public async Task RunAsync_MovedSettingsFromTwoSections_AreSavedOncePerVenue()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "StopFadeDuration": "00:00:08" }, "Console": { "SongControlStyle": "Dials" } }""");

        await Start().RunAsync();

        Assert.Equal((8.0, SongControlStyle.Dials), (_bar.Settings.StopFadeSeconds!.Value, _bar.Settings.SongControlStyle));
        await _venues.Received(1).UpdateAsync(_bar);
        Assert.Null(_configuration!["Playback:StopFadeDuration"]);
        Assert.Null(_configuration["Console:SongControlStyle"]);
    }

    // --- Estimate rounding (Console section) ---

    [Fact]
    public async Task RunAsync_AnEstimateRounding_IsGivenToEveryVenue_ThenForgotten()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "EstimatedWaitRounding": "TenMinutes" }, "Interface": { "CloseDialogsOnOutsideClick": true } }""");

        await Start().RunAsync();

        Assert.Equal(EstimatedWaitRounding.TenMinutes, _bar.Settings.EstimatedWaitRounding);
        Assert.Equal(EstimatedWaitRounding.TenMinutes, _club.Settings.EstimatedWaitRounding);
        Assert.Null(_configuration!["Console:EstimatedWaitRounding"]);
        Assert.Equal("True", _configuration["Interface:CloseDialogsOnOutsideClick"]);
    }

    /// <summary>Once only: a venue that chose another rounding since keeps it.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnRounding()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "EstimatedWaitRounding": "TenMinutes" } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.EstimatedWaitRounding = EstimatedWaitRounding.Off;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(EstimatedWaitRounding.Off, _bar.Settings.EstimatedWaitRounding);
    }

    /// <summary>Off is what every venue already shows, and App Settings read anything naming no choice
    /// (a number past the last included) as Off: neither is written onto a venue.</summary>
    [Theory]
    [InlineData("Off")]
    [InlineData("hourly")]
    [InlineData("42")]
    public async Task RunAsync_OffOrAnUnreadableRounding_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Console": { "EstimatedWaitRounding": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(EstimatedWaitRounding.Off, _bar.Settings.EstimatedWaitRounding);
        Assert.Null(_configuration!["Console:EstimatedWaitRounding"]);
    }

    /// <summary>As App Settings read it: a name in any case, or the number of a choice.</summary>
    [Theory]
    [InlineData("rough", EstimatedWaitRounding.Rough)]
    [InlineData("2", EstimatedWaitRounding.FiveMinutes)]
    public async Task RunAsync_ARounding_IsCarriedAsItWasRead(string saved, EstimatedWaitRounding expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Console": { "EstimatedWaitRounding": "{{saved}}" } }""");

        await Start().RunAsync();

        Assert.Equal(expected, _bar.Settings.EstimatedWaitRounding);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheRoundingForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "EstimatedWaitRounding": "Minute" } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("EstimatedWaitRounding", await File.ReadAllTextAsync(OverlayPath));
    }

    // --- Singer changeover modifier (Console section) ---

    [Fact]
    public async Task RunAsync_AChangeover_IsGivenToEveryVenue_ThenForgotten()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "EstimatedWaitGapSeconds": 120 }, "Interface": { "CloseDialogsOnOutsideClick": true } }""");

        await Start().RunAsync();

        Assert.Equal(120, _bar.Settings.EstimatedWaitGapSeconds);
        Assert.Equal(120, _club.Settings.EstimatedWaitGapSeconds);
        Assert.Null(_configuration!["Console:EstimatedWaitGapSeconds"]);
        Assert.Equal("True", _configuration["Interface:CloseDialogsOnOutsideClick"]);
    }

    /// <summary>Once only: a venue that chose another changeover since keeps it.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnChangeover()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "EstimatedWaitGapSeconds": 120 } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.EstimatedWaitGapSeconds = 30;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(30, _bar.Settings.EstimatedWaitGapSeconds);
    }

    /// <summary>Off is what every venue already adds, and App Settings read a value that is no number,
    /// or one nearest Off, as Off: none is written onto a venue.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("a while")]
    [InlineData("10")]
    [InlineData("-60")]
    public async Task RunAsync_OffOrAnUnreadableChangeover_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Console": { "EstimatedWaitGapSeconds": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(0, _bar.Settings.EstimatedWaitGapSeconds);
        Assert.Null(_configuration!["Console:EstimatedWaitGapSeconds"]);
    }

    /// <summary>As App Settings honored it: the nearest choice.</summary>
    [Theory]
    [InlineData("100", 90)]
    [InlineData("999", 300)]
    [InlineData("45", 30)]
    public async Task RunAsync_AChangeover_IsCarriedAsTheNearestChoice(string saved, int expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Console": { "EstimatedWaitGapSeconds": "{{saved}}" } }""");

        await Start().RunAsync();

        Assert.Equal(expected, _bar.Settings.EstimatedWaitGapSeconds);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheChangeoverForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "EstimatedWaitGapSeconds": 60 } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("EstimatedWaitGapSeconds", await File.ReadAllTextAsync(OverlayPath));
    }

    // --- Default search mode (Search section) ---

    [Theory]
    [InlineData("ExampleMediaProvider")]
    [InlineData(SearchModes.Remember)]
    public async Task RunAsync_ADefaultSearchMode_IsGivenToEveryVenue_ThenForgottenWithItsSection(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Search": { "DefaultMode": "{{saved}}" }, "Interface": { "CloseDialogsOnOutsideClick": true } }""");

        await Start().RunAsync();

        Assert.Equal(saved, _bar.Settings.DefaultSearchMode);
        Assert.Equal(saved, _club.Settings.DefaultSearchMode);
        Assert.Null(_configuration!["Search:DefaultMode"]);
        Assert.DoesNotContain("\"Search\"", await File.ReadAllTextAsync(OverlayPath));
        Assert.Equal("True", _configuration["Interface:CloseDialogsOnOutsideClick"]);
    }

    /// <summary>Once only: a venue that chose another mode since keeps it.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnSearchMode()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Search": { "DefaultMode": "ExampleMediaProvider" } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.DefaultSearchMode = null;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_bar.Settings.DefaultSearchMode);
    }

    /// <summary>Local is what every venue already starts in, and App Settings read a blank mode as
    /// Local: neither is written onto a venue.</summary>
    [Theory]
    [InlineData(SearchModes.Local)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RunAsync_LocalOrABlankSearchMode_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Search": { "DefaultMode": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_bar.Settings.DefaultSearchMode);
        Assert.Null(_configuration!["Search:DefaultMode"]);
    }

    /// <summary>As App Settings read it: trimmed.</summary>
    [Fact]
    public async Task RunAsync_ASearchMode_IsCarriedTrimmed()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Search": { "DefaultMode": "  ExampleMediaProvider " } }""");

        await Start().RunAsync();

        Assert.Equal("ExampleMediaProvider", _bar.Settings.DefaultSearchMode);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheSearchModeForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Search": { "DefaultMode": "ExampleMediaProvider" } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("DefaultMode", await File.ReadAllTextAsync(OverlayPath));
    }

    /// <summary>Every Hosting Dashboard setting found at once reaches each venue in one save.</summary>
    [Fact]
    public async Task RunAsync_TheWholeHostingDashboardPanel_IsSavedOncePerVenue()
    {
        await File.WriteAllTextAsync(OverlayPath, """
            {
              "Console": { "SongControlStyle": "Dials", "EstimatedWaitRounding": "Rough", "EstimatedWaitGapSeconds": 60 },
              "Search": { "DefaultMode": "Remember" }
            }
            """);

        await Start().RunAsync();

        Assert.Equal(
            (SongControlStyle.Dials, EstimatedWaitRounding.Rough, 60, SearchModes.Remember),
            (_bar.Settings.SongControlStyle, _bar.Settings.EstimatedWaitRounding, _bar.Settings.EstimatedWaitGapSeconds, _bar.Settings.DefaultSearchMode));
        await _venues.Received(1).UpdateAsync(_bar);
        Assert.Equal("{}", (await File.ReadAllTextAsync(OverlayPath)).Replace(" ", "").Replace("\n", "").Replace("\r", ""));
    }

    // --- Night ends at (Show section) ---

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheCutOffAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Show": { "NightEndsAt": "06:00" }, "Playback": { "PitchSettleDelay": "00:00:01" } }""");

        await Start().RunAsync();

        Assert.Equal(new TimeOnly(6, 0), _bar.Settings.NightEndsAt);
        Assert.Equal(new TimeOnly(6, 0), _club.Settings.NightEndsAt);
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);

        Assert.Null(_configuration!["Show:NightEndsAt"]);
        Assert.Equal("00:00:01", _configuration["Playback:PitchSettleDelay"]);
        Assert.DoesNotContain("\"Show\"", await File.ReadAllTextAsync(OverlayPath));
    }

    /// <summary>Once only: with the key gone, a venue's own later choice is never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnCutOff()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Show": { "NightEndsAt": "06:00" } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.NightEndsAt = new TimeOnly(2, 0);

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(new TimeOnly(2, 0), _bar.Settings.NightEndsAt);
    }

    /// <summary>4:00 am is what a venue naming no cut-off already counts from, and a hand-edited
    /// value naming no time read as 4:00 am: neither is written onto a venue.</summary>
    [Theory]
    [InlineData("04:00")]
    [InlineData("late")]
    public async Task RunAsync_TheDefaultOrAnUnreadableCutOff_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Show": { "NightEndsAt": "{{saved}}" } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Show:NightEndsAt"]);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheCutOffForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Show": { "NightEndsAt": "06:00" } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("06:00", await File.ReadAllTextAsync(OverlayPath));
    }

    // --- Lyrics offset ---

    [Fact]
    public async Task RunAsync_GivesEveryVenueTheOffsetAppSettingsHeld_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": -120, "PitchSettleDelay": "00:00:01" } }""");

        await Start().RunAsync();

        Assert.Equal(-120, _bar.Settings.LyricsOffsetMilliseconds);
        Assert.Equal(-120, _club.Settings.LyricsOffsetMilliseconds);
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);

        Assert.Null(_configuration!["Playback:LyricsOffsetMilliseconds"]);
        Assert.Equal("00:00:01", _configuration["Playback:PitchSettleDelay"]);
    }

    /// <summary>Once only: with the key gone, a venue's own later offset is never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnOffset()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": -120 } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.LyricsOffsetMilliseconds = 30;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal(30, _bar.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>The offset is held as it was honored: one past the limit was the limit to every song.</summary>
    [Fact]
    public async Task RunAsync_AnOffsetPastTheLimit_IsCarriedAsTheLimit()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": 9000 } }""");

        await Start().RunAsync();

        Assert.Equal(2000, _bar.Settings.LyricsOffsetMilliseconds);
    }

    /// <summary>None, or a value naming no number (which read as none), is what a venue already has.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("\"soon\"")]
    public async Task RunAsync_NoOffsetOrAnUnreadableOne_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "LyricsOffsetMilliseconds": {{saved}} } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Playback:LyricsOffsetMilliseconds"]);
    }

    /// <summary>A venue that will not save leaves the key where it is, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheOffsetForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LyricsOffsetMilliseconds": -120 } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        Assert.Contains("-120", await File.ReadAllTextAsync(OverlayPath));
    }

    /// <summary>The cut-off and the offset found beside a playback setting reach each venue in one save.</summary>
    [Fact]
    public async Task RunAsync_TheCutOffAndOffsetBesideAPlaybackSetting_AreSavedOncePerVenue()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Show": { "NightEndsAt": "06:00" }, "Playback": { "LyricsOffsetMilliseconds": -120, "OutroStopSeconds": 3 } }""");

        await Start().RunAsync();

        Assert.Equal((new TimeOnly(6, 0), -120, 3),
            (_bar.Settings.NightEndsAt, _bar.Settings.LyricsOffsetMilliseconds, _bar.Settings.OutroStopSeconds));
        await _venues.Received(1).UpdateAsync(_bar);
        Assert.Equal("{}", (await File.ReadAllTextAsync(OverlayPath)).Replace(" ", "").Replace("\n", "").Replace("\r", ""));
    }

    // --- The Lyrics panel: lead-in grace, dynamic lead-ins and their pause, the offset on Now Playing ---

    /// <summary>The grace as the screen honored it: a hand-edited value off the choices is kept, and
    /// one past ten seconds was ten.</summary>
    [Theory]
    [InlineData("5", 5)]
    [InlineData("7", 7)]
    [InlineData("60", 10)]
    public async Task RunAsync_GivesEveryVenueTheLeadInGraceAppSettingsHeld_ThenForgetsIt(string saved, int expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "LeadInGraceSeconds": {{saved}}, "PitchSettleDelay": "00:00:01" } }""");

        await Start().RunAsync();

        Assert.Equal((expected, expected), (_bar.Settings.LeadInGraceSeconds, _club.Settings.LeadInGraceSeconds));
        Assert.Null(_configuration!["Playback:LeadInGraceSeconds"]);
        Assert.Equal("00:00:01", _configuration["Playback:PitchSettleDelay"]);
    }

    /// <summary>Off is what every venue already does; below zero was off, and a value naming no number
    /// could not be honored.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("\"soon\"")]
    public async Task RunAsync_NoLeadInGraceOrAnUnreadableOne_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "LeadInGraceSeconds": {{saved}} } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Playback:LeadInGraceSeconds"]);
    }

    [Fact]
    public async Task RunAsync_DynamicLeadInsOn_TurnsThemOnAtEveryVenue_ThenForgetsIt()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "DynamicLeadIns": true } }""");

        await Start().RunAsync();

        Assert.True(_bar.Settings.DynamicLeadIns);
        Assert.True(_club.Settings.DynamicLeadIns);
        Assert.Null(_configuration!["Playback:DynamicLeadIns"]);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("\"sometimes\"")]
    public async Task RunAsync_DynamicLeadInsOffOrUnreadable_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "DynamicLeadIns": {{saved}} } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Playback:DynamicLeadIns"]);
    }

    /// <summary>The pause, held to the choices; kept with the lead-ins off too, so turning them on at the
    /// venue brings back the pause chosen.</summary>
    [Theory]
    [InlineData("2", 2)]
    [InlineData("0", 1)]
    [InlineData("30", 5)]
    public async Task RunAsync_GivesEveryVenueTheLeadInPauseAppSettingsHeld_ThenForgetsIt(string saved, int expected)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "DynamicLeadInPauseSeconds": {{saved}} } }""");

        await Start().RunAsync();

        Assert.Equal((expected, expected), (_bar.Settings.DynamicLeadInPauseSeconds, _club.Settings.DynamicLeadInPauseSeconds));
        Assert.False(_bar.Settings.DynamicLeadIns);
        Assert.Null(_configuration!["Playback:DynamicLeadInPauseSeconds"]);
    }

    /// <summary>Three seconds is what a venue that never chose already waits for.</summary>
    [Theory]
    [InlineData("3")]
    [InlineData("\"long\"")]
    public async Task RunAsync_TheDefaultOrAnUnreadableLeadInPause_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Playback": { "DynamicLeadInPauseSeconds": {{saved}} } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_bar.Settings.DynamicLeadInPauseSeconds);
        Assert.Null(_configuration!["Playback:DynamicLeadInPauseSeconds"]);
    }

    /// <summary>The last Console setting: carried on, and the emptied section goes with it.</summary>
    [Fact]
    public async Task RunAsync_TheOffsetShownOnNowPlaying_IsShownAtEveryVenue_ThenForgotten()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Console": { "ShowLyricsOffsetControl": true } }""");

        await Start().RunAsync();

        Assert.True(_bar.Settings.ShowLyricsOffsetControl);
        Assert.True(_club.Settings.ShowLyricsOffsetControl);
        Assert.Equal("{}", (await File.ReadAllTextAsync(OverlayPath)).Replace(" ", "").Replace("\n", "").Replace("\r", ""));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("\"maybe\"")]
    public async Task RunAsync_TheOffsetNotShownOrUnreadable_IsForgottenWithoutTouchingAVenue(string saved)
    {
        await File.WriteAllTextAsync(OverlayPath, $$"""{ "Console": { "ShowLyricsOffsetControl": {{saved}} } }""");

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Null(_configuration!["Console:ShowLyricsOffsetControl"]);
    }

    /// <summary>The whole panel at once reaches each venue in one save, and leaves nothing behind.</summary>
    [Fact]
    public async Task RunAsync_TheWholeLyricsPanel_IsSavedOncePerVenue_AndForgotten()
    {
        await File.WriteAllTextAsync(OverlayPath,
            """{ "Playback": { "LeadInGraceSeconds": 10, "DynamicLeadIns": true, "DynamicLeadInPauseSeconds": 4 }, "Console": { "ShowLyricsOffsetControl": true } }""");

        await Start().RunAsync();

        Assert.Equal((10, true, (int?)4, true),
            (_bar.Settings.LeadInGraceSeconds, _bar.Settings.DynamicLeadIns, _bar.Settings.DynamicLeadInPauseSeconds, _bar.Settings.ShowLyricsOffsetControl));
        await _venues.Received(1).UpdateAsync(_bar);
        await _venues.Received(1).UpdateAsync(_club);
        Assert.Equal("{}", (await File.ReadAllTextAsync(OverlayPath)).Replace(" ", "").Replace("\n", "").Replace("\r", ""));
    }

    /// <summary>Once only: with the keys gone, a venue's own later choices are never written over.</summary>
    [Fact]
    public async Task RunAsync_ASecondStart_LeavesAVenuesOwnLyricsSettings()
    {
        await File.WriteAllTextAsync(OverlayPath,
            """{ "Playback": { "LeadInGraceSeconds": 10, "DynamicLeadIns": true, "DynamicLeadInPauseSeconds": 4 }, "Console": { "ShowLyricsOffsetControl": true } }""");
        await Start().RunAsync();
        _venues.ClearReceivedCalls();
        _bar.Settings.LeadInGraceSeconds = 0;
        _bar.Settings.DynamicLeadIns = false;
        _bar.Settings.DynamicLeadInPauseSeconds = null;
        _bar.Settings.ShowLyricsOffsetControl = false;

        await Start().RunAsync();

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
        Assert.Equal((0, false, (int?)null, false),
            (_bar.Settings.LeadInGraceSeconds, _bar.Settings.DynamicLeadIns, _bar.Settings.DynamicLeadInPauseSeconds, _bar.Settings.ShowLyricsOffsetControl));
    }

    /// <summary>A venue that will not save leaves the keys where they are, so the next start tries again.</summary>
    [Fact]
    public async Task RunAsync_AVenueThatWillNotSave_KeepsTheLyricsSettingsForTheNextStart()
    {
        await File.WriteAllTextAsync(OverlayPath, """{ "Playback": { "LeadInGraceSeconds": 5 }, "Console": { "ShowLyricsOffsetControl": true } }""");
        _venues.UpdateAsync(_club).Returns(Task.FromException(new InvalidOperationException("database is locked")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Start().RunAsync());

        var overlay = await File.ReadAllTextAsync(OverlayPath);
        Assert.Contains("LeadInGraceSeconds", overlay);
        Assert.Contains("ShowLyricsOffsetControl", overlay);
    }
}
