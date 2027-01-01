using System.Reflection;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Common.Display;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

public class EditVenueModelTests
{
    /// <summary>Reflects over every VenueSettings property rather than naming them, so a setting
    /// added to the model and left out of <see cref="EditVenueModel.From"/> or
    /// <see cref="EditVenueModel.ApplyTo"/> fails this test instead of quietly not saving. Every
    /// value below is deliberately non-default and non-boundary, so none of the model's own
    /// null/zero fallbacks or clamps kick in and mask a missing mapping.</summary>
    /// <remarks>The older placement settings (<see cref="LegacyPlacement"/>) are no longer edited on
    /// their own: the model reads them only through the layout and writes them back from it
    /// (<see cref="ScreenLayouts.WriteLegacy"/>). The source therefore holds them exactly as
    /// WriteLegacy would write its layout, so they still round-trip here; that they follow the layout
    /// is checked on its own below.</remarks>
    [Fact]
    public void FromThenApplyTo_RoundTripsEveryVenueSetting()
    {
        var source = new Venue { Name = "Round Trip Room", Settings = DistinctSettings() };
        var target = new Venue { Name = "Target Room" };

        var model = EditVenueModel.From(source);
        model.ApplyTo(target);

        foreach (var property in typeof(Venue.VenueSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            // QueueRotation, ScreenLayout and SkipSteps are copied, so each gets its own check below
            // rather than a reference comparison here.
            if (property.Name is nameof(Venue.VenueSettings.QueueRotation) or nameof(Venue.VenueSettings.ScreenLayout)
                or nameof(Venue.VenueSettings.SkipSteps))
                continue;

            var expected = property.GetValue(source.Settings);
            var actual = property.GetValue(target.Settings);

            Assert.True(Equals(expected, actual),
                $"{property.Name}: expected {expected}, got {actual} — check EditVenueModel.From/ApplyTo");
        }

        Assert.Equal(source.Settings.QueueRotation!.StrategyId, target.Settings.QueueRotation!.StrategyId);
        Assert.Equal(source.Settings.SkipSteps!.Steps.Select(s => (s.Kind, s.Places)), target.Settings.SkipSteps!.Steps.Select(s => (s.Kind, s.Places)));
        Assert.True(source.Settings.ScreenLayout!.SameAs(target.Settings.ScreenLayout!), "ScreenLayout did not round-trip");
        Assert.True(source.Settings.ScreenLayout!.SameMarginsAs(target.Settings.ScreenLayout!), "the edge margins did not round-trip");
    }

    /// <summary>A saved wait that isn't one of the dropdown's choices opens as Off, never as a blank
    /// dropdown that would save a number the host never picked.</summary>
    [Theory]
    [InlineData(7)]
    [InlineData(-1)]
    public void From_AnIdleSingerWaitThatIsNoChoice_OpensAsOff(int saved)
    {
        var venue = new Venue { Name = "Room", Settings = new Venue.VenueSettings { RemoveIdleSingersAfterMinutes = saved } };

        var model = EditVenueModel.From(venue);

        Assert.Equal(0, model.RemoveIdleSingersAfterMinutes);
    }

    /// <summary>A venue that never saved steps, or saved none, opens on the default three.</summary>
    [Fact]
    public void From_NoSkipSteps_OpensOnTheDefaultThree()
    {
        var never = EditVenueModel.From(new Venue { Name = "Room" });
        var empty = EditVenueModel.From(new Venue { Name = "Room", Settings = new Venue.VenueSettings { SkipSteps = new SkipSteps() } });

        foreach (var model in new[] { never, empty })
            Assert.Equal([SkipStepKind.Places, SkipStepKind.BehindFirstWhoHasNotSung, SkipStepKind.ToEnd], model.SkipSteps.Select(s => s.Kind));
    }

    /// <summary>Today's single Skip setting is replaced for every venue: whatever it said, the venue
    /// opens on the new default steps.</summary>
    [Fact]
    public void From_TheOldSkipSetting_IsNotRead()
    {
        var venue = new Venue { Name = "Room", Settings = new Venue.VenueSettings { SkipSingerPlaces = 3 } };

        Assert.Equal((SkipStepKind.Places, 1), (EditVenueModel.From(venue).SkipSteps[0].Kind, EditVenueModel.From(venue).SkipSteps[0].Places));
    }

    /// <summary>Hand-edited places outside 1–5 open as the nearest choice, so no select opens blank.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(9, 5)]
    public void From_PlacesOutOfRange_OpenAsTheNearestChoice(int saved, int expected)
    {
        var venue = new Venue
        {
            Name = "Room",
            Settings = new Venue.VenueSettings { SkipSteps = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.Places, Places = saved }] } },
        };

        Assert.Equal(expected, EditVenueModel.From(venue).SkipSteps.Single().Places);
    }

    /// <summary>Edits in an open dialog never reach the saved venue until Save, and Save copies.</summary>
    [Fact]
    public void SkipSteps_AreCopied_BothWays()
    {
        var saved = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.Remove }] };
        var venue = new Venue { Name = "Room", Settings = new Venue.VenueSettings { SkipSteps = saved } };

        var model = EditVenueModel.From(venue);
        model.SkipSteps[0].Kind = SkipStepKind.ToEnd;
        Assert.Equal(SkipStepKind.Remove, saved.Steps[0].Kind);

        model.ApplyTo(venue);
        model.SkipSteps[0].Kind = SkipStepKind.Places;
        Assert.Equal(SkipStepKind.ToEnd, venue.Settings.SkipSteps!.Steps.Single().Kind);
    }

    /// <summary>A hand-edited rounding naming no choice opens as Off, as App Settings read it, so the
    /// select never opens blank.</summary>
    [Theory]
    [InlineData(99)]
    [InlineData(-1)]
    public void From_AnEstimateRoundingThatIsNoChoice_OpensAsOff(int saved)
    {
        var venue = new Venue { Name = "Room", Settings = new Venue.VenueSettings { EstimatedWaitRounding = (EstimatedWaitRounding)saved } };

        var model = EditVenueModel.From(venue);

        Assert.Equal(EstimatedWaitRounding.Off, model.EstimatedWaitRounding);
    }

    /// <summary>A hand-edited changeover opens as the nearest choice, so the select never opens blank.</summary>
    [Theory]
    [InlineData(100, 90)]
    [InlineData(999, 300)]
    [InlineData(-5, 0)]
    public void From_AChangeoverThatIsNoChoice_OpensAsTheNearest(int saved, int expected)
    {
        var venue = new Venue { Name = "Room", Settings = new Venue.VenueSettings { EstimatedWaitGapSeconds = saved } };

        var model = EditVenueModel.From(venue);

        Assert.Equal(expected, model.EstimatedWaitGapSeconds);
    }

    /// <summary>The settings a venue placed things with before the layout. The layout owns them now:
    /// the model writes each from it on save.</summary>
    private static readonly string[] LegacyPlacement =
    [
        nameof(Venue.VenueSettings.MarqueeEnabled), nameof(Venue.VenueSettings.MarqueePosition),
        nameof(Venue.VenueSettings.MarqueeHideDuringSong), nameof(Venue.VenueSettings.QrCodeCorner),
        nameof(Venue.VenueSettings.QrCodeSize), nameof(Venue.VenueSettings.QrCodeHideDuringSong),
        nameof(Venue.VenueSettings.BreakMusicCardEnabled), nameof(Venue.VenueSettings.BreakMusicCardCorner),
        nameof(Venue.VenueSettings.LyricProgressPosition), nameof(Venue.VenueSettings.LyricProgressSize),
    ];

    /// <summary>The model holds no copy of the older placement settings to drift from the layout.</summary>
    /// <summary>A venue that never chose a lead-in pause shows the three seconds it waits for, and saving
    /// that untouched keeps it unset, so it goes on following the default.</summary>
    [Fact]
    public void LeadInPause_NeverChosen_ShowsTheDefault_AndSavesItBackAsUnset()
    {
        var venue = new Venue { Name = "Bar" };

        var model = EditVenueModel.From(venue);
        model.ApplyTo(venue);

        Assert.Equal(3, model.DynamicLeadInPauseSeconds);
        Assert.Null(venue.Settings.DynamicLeadInPauseSeconds);
    }

    /// <summary>Picking the default again drops a venue's own pause, so it follows the default from then on.</summary>
    [Fact]
    public void LeadInPause_TheDefaultPicked_IsStoredAsUnset()
    {
        var venue = new Venue { Name = "Bar", Settings = new Venue.VenueSettings { DynamicLeadInPauseSeconds = 2 } };
        var model = EditVenueModel.From(venue);

        model.DynamicLeadInPauseSeconds = 3;
        model.ApplyTo(venue);

        Assert.Null(venue.Settings.DynamicLeadInPauseSeconds);
    }

    /// <summary>A hand-edited (or carried) value off the choices opens as one of them, so neither select
    /// opens blank: the grace as the longest offered no longer than it, the pause held to the range.</summary>
    [Theory]
    [InlineData(7, 30, 5, 5)]
    [InlineData(60, 0, 10, 1)]
    [InlineData(-3, -2, 0, 1)]
    public void From_LeadInValuesOffTheChoices_OpenAsChoices(int grace, int pause, int graceShown, int pauseShown)
    {
        var venue = new Venue { Name = "Bar", Settings = new Venue.VenueSettings { LeadInGraceSeconds = grace, DynamicLeadInPauseSeconds = pause } };

        var model = EditVenueModel.From(venue);

        Assert.Equal((graceShown, pauseShown), (model.LeadInGraceSeconds, model.DynamicLeadInPauseSeconds));
    }

    /// <summary>Off is stored as unset, as are the seconds the toggle defaults to, so a venue nobody
    /// touched stays empty.</summary>
    [Fact]
    public void OutroStop_OffAndUntouched_SavesNothing()
    {
        var venue = new Venue { Name = "Bar" };

        EditVenueModel.From(venue).ApplyTo(venue);

        Assert.Null(venue.Settings.OutroStopSeconds);
        Assert.Null(venue.Settings.OutroStopLastSeconds);
    }

    /// <summary>Seconds picked in Edit Venue are what the bar's toggle turns back on after an Off.</summary>
    [Fact]
    public void OutroStop_SecondsPicked_AreWhatTheToggleTurnsBackOn()
    {
        var venue = new Venue { Name = "Bar" };
        var model = EditVenueModel.From(venue);

        model.OutroStopSeconds = 3;
        model.ApplyTo(venue);

        Assert.Equal(3, venue.Settings.OutroStopSeconds);
        Assert.Equal(3, venue.Settings.OutroStopLastSeconds);
    }

    /// <summary>Turned off in Edit Venue: the seconds it ran at stay remembered for the toggle.</summary>
    [Fact]
    public void OutroStop_TurnedOff_KeepsTheSecondsForTheToggle()
    {
        var venue = new Venue { Name = "Bar", Settings = new Venue.VenueSettings { OutroStopSeconds = 4, OutroStopLastSeconds = 4 } };
        var model = EditVenueModel.From(venue);

        model.OutroStopSeconds = 0;
        model.ApplyTo(venue);

        Assert.Null(venue.Settings.OutroStopSeconds);
        Assert.Equal(4, venue.Settings.OutroStopLastSeconds);
    }

    /// <summary>One and a half is stored as unset, so a venue nobody touched follows the default.</summary>
    [Theory]
    [InlineData(1.5, null)]
    [InlineData(0, 0.0)]
    [InlineData(4, 4.0)]
    public void BreakMusicFade_TheDefaultStaysUnset(double picked, double? saved)
    {
        var venue = new Venue { Name = "Bar" };
        var model = EditVenueModel.From(venue);

        model.BreakMusicFadeSeconds = picked;
        model.ApplyTo(venue);

        Assert.Equal(saved, venue.Settings.BreakMusicFadeSeconds);
    }

    [Theory]
    [InlineData(null, 1.5)]
    [InlineData(1.4, 1.5)]
    [InlineData(9.0, 5)]
    public void BreakMusicFade_OpensOnTheNearestChoice(double? stored, double expected)
        => Assert.Equal(expected, EditVenueModel.From(new Venue { Name = "Bar", Settings = new Venue.VenueSettings { BreakMusicFadeSeconds = stored } }).BreakMusicFadeSeconds);

    [Theory]
    [InlineData(25, 10)]
    [InlineData(-3, 0)]
    public void OutroStop_AHandEditedValue_OpensWithinTheChoices(int stored, int expected)
        => Assert.Equal(expected, EditVenueModel.From(new Venue { Name = "Bar", Settings = new Venue.VenueSettings { OutroStopSeconds = stored } }).OutroStopSeconds);

    [Fact]
    public void TheModel_HasNoPlacementOfItsOwn()
    {
        var properties = typeof(EditVenueModel).GetProperties().Select(p => p.Name).ToHashSet();

        Assert.All(LegacyPlacement, name => Assert.DoesNotContain(name, properties));
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>A layout edited in the dialog is saved whole, as a copy, and the older placement
    /// settings are written from it so anything still reading them agrees with the screen.</summary>
    [Fact]
    public void ApplyTo_SavesACopyOfTheLayout_AndMirrorsItIntoTheOlderSettings()
    {
        var venue = new Venue { Name = "Layout Room" };
        var model = EditVenueModel.From(venue);
        model.Layout = ScreenLayouts.Templates.Single(t => t.Id == "stage").Layout.Copy();
        // The code first in the bottom row, before its lyric bar: bottom-left to anything reading corners.
        model.Layout.Find(ScreenItem.GuestQrCode).Order = -1;
        model.Layout.Find(ScreenItem.GuestQrCode).Moments = ScreenMoments.All;
        model.Layout.Find(ScreenItem.BreakMusicCard).Slot = ScreenSlot.Off;
        model.Layout = ScreenLayouts.Normalise(model.Layout);

        model.ApplyTo(venue);

        var saved = venue.Settings;
        Assert.NotSame(model.Layout, saved.ScreenLayout);
        Assert.True(model.Layout.SameAs(saved.ScreenLayout!));
        Assert.Equal(
            (true, MarqueePosition.Top, false),
            (saved.MarqueeEnabled, saved.MarqueePosition, saved.MarqueeHideDuringSong));
        Assert.Equal(
            ((OverlayCorner?)OverlayCorner.BottomLeft, (QrCodeSize?)QrCodeSize.Small, false),
            (saved.QrCodeCorner, saved.QrCodeSize, saved.QrCodeHideDuringSong));
        Assert.False(saved.BreakMusicCardEnabled);
        Assert.Equal(LyricProgressPosition.Bottom, saved.LyricProgressPosition);

        // A later edit in a still-open dialog never reaches what was saved.
        model.Layout.Find(ScreenItem.Marquee).Slot = ScreenSlot.Off;
        Assert.Equal(ScreenSlot.Top, saved.ScreenLayout!.Find(ScreenItem.Marquee).Slot);
    }

    // MIGRATION: test of the old placement settings <-> ScreenLayout mapping; remove with FromLegacy/WriteLegacy (every venue has a layout; contracts 2.0)
    /// <summary>A venue saved before layouts opens on the layout its older settings describe, so
    /// saving it unchanged changes nothing on the screen.</summary>
    [Fact]
    public void From_AVenueWithNoLayout_ReadsItsOlderPlacement()
    {
        var venue = new Venue
        {
            Name = "Old Room",
            Settings = new Venue.VenueSettings
            {
                MarqueeEnabled = true,
                MarqueePosition = MarqueePosition.Top,
                QrCodeCorner = OverlayCorner.TopLeft,
                QrCodeHideDuringSong = true,
            },
        };

        var model = EditVenueModel.From(venue);

        Assert.Equal(ScreenSlot.Top, model.Layout.Find(ScreenItem.Marquee).Slot);
        Assert.Equal(ScreenSlot.Top, model.Layout.Find(ScreenItem.GuestQrCode).Slot);
        Assert.Equal(ScreenRowSide.Left, model.Layout.SideOf(ScreenItem.GuestQrCode));
        Assert.False(model.Layout.ShowsAt(ScreenItem.GuestQrCode, ScreenMoments.Singing));
    }

    /// <summary>Each row's order and where its gap sits are the layout's alone: they come back as
    /// saved, and the dialog's edits to them reach the venue.</summary>
    [Fact]
    public void FromThenApplyTo_KeepsEachRowsOrderAndGap()
    {
        var layout = ScreenLayouts.Normalise(new ScreenLayout
        {
            Items =
            [
                new() { Item = ScreenItem.VenueLogo, Slot = ScreenSlot.Top, Order = 0, Moments = ScreenMoments.All },
                new() { Item = ScreenItem.SingerName, Slot = ScreenSlot.Top, Order = 1, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Top, Order = 2, Moments = ScreenMoments.All },
                new() { Item = ScreenItem.UpNext, Slot = ScreenSlot.Bottom, Order = 0, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.SongTitle, Slot = ScreenSlot.Bottom, Order = 1, Moments = ScreenMoments.Singing },
            ],
            TopGap = 1,
            BottomGap = 2,
        });
        var source = new Venue { Name = "Rows Room", Settings = new Venue.VenueSettings { ScreenLayout = layout } };
        var target = new Venue { Name = "Target Room" };

        var model = EditVenueModel.From(source);
        model.ApplyTo(target);

        var saved = target.Settings.ScreenLayout!;
        Assert.Equal(
            [ScreenItem.VenueLogo, ScreenItem.SingerName, ScreenItem.GuestQrCode],
            saved.Row(ScreenSlot.Top).Select(e => e.Item));
        Assert.Equal([ScreenItem.UpNext, ScreenItem.SongTitle], saved.Row(ScreenSlot.Bottom).Select(e => e.Item));
        Assert.Equal((1, 2), (saved.TopGap, saved.BottomGap));
    }

    /// <summary>A new venue starts on the layout a venue with every default would have.</summary>
    [Fact]
    public void From_ANewVenue_StartsOnTheDefaultLayout()
    {
        var model = EditVenueModel.From(null);

        Assert.True(model.Layout.SameAs(ScreenLayouts.Resolve(new Venue.VenueSettings())));
    }

    /// <summary>A brand-new venue — the dialog's Add path — starts on the built-in Basic Backgrounds
    /// rather than black, and with no placeholder image.</summary>
    [Fact]
    public void From_ANewVenue_StartsOnBasicBackgrounds_WithNoPlaceholderImage()
    {
        var model = EditVenueModel.From(null);

        Assert.Equal(
            (VisualisationPlaylist.DefaultId, (Guid?)null, (ImageScaling?)null),
            (model.VisualisationPlaylistId, model.BrandingImageMediaId, model.BrandingImageScaling));
    }

    /// <summary>Add Venue keeps the placeholder image while nothing plays: no idle visualization.</summary>
    [Fact]
    public void From_ANewVenue_DrawsNoVisualizationWhileNothingPlays()
        => Assert.Null(EditVenueModel.From(null).IdleVisualisationPlaylistId);

    [Fact]
    public void From_ANewVenue_ShowsThePlaceholderImageWhileNothingPlays()
        => Assert.Equal(IdleScreen.PlaceholderImage, EditVenueModel.From(null).IdleScreen);

    [Fact]
    public void From_ANewVenue_KeepsTheDiscsOwnBackgroundUnderACdg()
        => Assert.Equal(CdgBackground.KeepDisc, EditVenueModel.From(null).CdgBackground);

    [Fact]
    public void CdgBackground_IsAHostOverridableSetting()
        => Assert.Equal(nameof(Venue.VenueSettings.CdgBackground), EditVenueModel.SettingsKeyOf(nameof(EditVenueModel.CdgBackground)));

    [Fact]
    public void From_AnExistingVenueThatNeverPickedOne_DrawsNoVisualizationWhileNothingPlays()
        => Assert.Null(EditVenueModel.From(new Venue { Name = "Old Room" }).IdleVisualisationPlaylistId);

    /// <summary>Each logo is its own setting, read and written apart from the placeholder image.</summary>
    [Fact]
    public void Logos_RoundTrip_ApartFromThePlaceholderImage()
    {
        var placeholder = Guid.NewGuid();
        var venueLogo = Guid.NewGuid();
        var hostLogo = Guid.NewGuid();
        var model = EditVenueModel.From(new Venue
        {
            Name = "Room",
            Settings = new Venue.VenueSettings { BrandingImageMediaId = placeholder, VenueLogoMediaId = venueLogo, HostLogoMediaId = hostLogo },
        });

        Assert.Equal((placeholder, venueLogo, hostLogo), (model.BrandingImageMediaId, model.VenueLogoMediaId, model.HostLogoMediaId));

        model.HostLogoMediaId = null;
        var target = new Venue { Name = "Room" };
        model.ApplyTo(target);

        Assert.Equal((placeholder, venueLogo, (Guid?)null),
            (target.Settings.BrandingImageMediaId, target.Settings.VenueLogoMediaId, target.Settings.HostLogoMediaId));
    }

    [Fact]
    public void From_ANewVenue_HasNoLogos()
    {
        var model = EditVenueModel.From(null);

        Assert.Equal(((Guid?)null, (Guid?)null), (model.VenueLogoMediaId, model.HostLogoMediaId));
    }

    /// <summary>An existing venue's own choices, "none" included, are never overridden.</summary>
    [Fact]
    public void From_AnExistingVenueWithNoPlaylistOrImage_StaysOnNone()
    {
        var model = EditVenueModel.From(new Venue { Name = "Dark Room" });

        Assert.Equal((null, null, null), (model.VisualisationPlaylistId, model.BrandingImageMediaId, model.BrandingImageScaling));
    }

    /// <summary>Every VenueSettings field, given a value nothing in From/ApplyTo treats specially:
    /// no nulls (some become screen-default fallbacks), no zeros where zero means "unset", and
    /// values already inside every Math.Clamp range.</summary>
    // Closing KHost asks instead, so the venue's old clear-on-close settings are neither edited nor
    // overwritten: a venue saved now still holds what it said, for a plugin that reads it.
    // MIGRATION: test that the retired close settings stay as saved; remove at contracts 2.0 with those Venue members
    [Fact]
    public void ApplyTo_LeavesTheRetiredCloseSettingsAsTheyWere()
    {
        var venue = new Venue
        {
            Name = "Old Room",
            Settings = new Venue.VenueSettings
            {
                ClearQueueOnClose = false,
                ClearQueuedSongsOnClose = true,
                RemoveUnsungSingersOnClose = true,
            },
        };

        EditVenueModel.From(venue).ApplyTo(venue);

        Assert.False(venue.Settings.ClearQueueOnClose);
        Assert.True(venue.Settings.ClearQueuedSongsOnClose);
        Assert.True(venue.Settings.RemoveUnsungSingersOnClose);
        Assert.DoesNotContain(nameof(Venue.VenueSettings.ClearQueueOnClose), EditVenueModel.SettingsKeys.Values);
        Assert.DoesNotContain(nameof(Venue.VenueSettings.ClearQueuedSongsOnClose), EditVenueModel.SettingsKeys.Values);
        Assert.DoesNotContain(nameof(Venue.VenueSettings.RemoveUnsungSingersOnClose), EditVenueModel.SettingsKeys.Values);
    }

    /// <summary>A venue that never set the card's opacity keeps following the card's own, so a later
    /// change to the default reaches it; one that chose a number keeps that number.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData(62, null)]
    [InlineData(100, 100)]
    [InlineData(0, 0)]
    public void NextSingerPanelOpacity_TheDefaultStaysUnset(int? stored, int? saved)
    {
        var source = new Venue { Name = "Room", Settings = new Venue.VenueSettings { NextSingerPanelOpacity = stored } };

        var model = EditVenueModel.From(source);
        var target = new Venue { Name = "Room" };
        model.ApplyTo(target);

        Assert.Equal(saved, target.Settings.NextSingerPanelOpacity);
    }

    /// <summary>A number the select doesn't offer (a hand edit) opens on the nearest it does.</summary>
    [Fact]
    public void NextSingerPanelOpacity_AnOddNumber_OpensOnTheNearestChoice()
        => Assert.Equal(75, EditVenueModel.From(new Venue { Name = "Room", Settings = new Venue.VenueSettings { NextSingerPanelOpacity = 73 } }).NextSingerPanelOpacity);

    /// <summary>A preset sets every style choice and leaves the colors as they were.</summary>
    [Fact]
    public void NextSingerCardPreset_SetsTheStyle_NotTheColors()
    {
        var model = EditVenueModel.From(new Venue { Name = "Room", Settings = DistinctSettings() });
        var colors = (model.NextSingerTextColor, model.NextSingerNameColor, model.NextSingerPanelColor, model.NextSingerPanelEdgeColor, model.NextSingerWordEdgeColor);

        NextSingerCardPresets.All.Single(p => p.Name == "High contrast").ApplyTo(model);

        Assert.Equal((100, NextSingerPanelBlur.Off, NextSingerPanelEdge.Thick, NextSingerWordEdge.Outline, true, NextSingerNameSize.Large),
            (model.NextSingerPanelOpacity, model.NextSingerPanelBlur, model.NextSingerPanelEdge, model.NextSingerWordEdge, model.NextSingerFullStrengthLines, model.NextSingerNameSize));
        Assert.Equal(colors, (model.NextSingerTextColor, model.NextSingerNameColor, model.NextSingerPanelColor, model.NextSingerPanelEdgeColor, model.NextSingerWordEdgeColor));
    }

    /// <summary>The Default preset is the card exactly as a venue that never set any of it.</summary>
    [Fact]
    public void NextSingerCardPreset_Default_IsTheUnsetCard()
    {
        var model = EditVenueModel.From(new Venue { Name = "Room", Settings = DistinctSettings() });
        NextSingerCardPresets.All.Single(p => p.Name == "Default").ApplyTo(model);
        var target = new Venue { Name = "Room" };
        model.ApplyTo(target);

        Assert.Equal(NextSingerCardLook.Resolve(new Venue.VenueSettings()), NextSingerCardLook.Resolve(target.Settings));
    }

    /// <summary>Every opacity a preset sets is one the select offers, so it shows as chosen.</summary>
    [Fact]
    public void NextSingerCardPresets_UseOnlyOfferedOpacities()
        => Assert.All(NextSingerCardPresets.All, p => Assert.Contains(p.PanelOpacity, NextSingerCardPresets.OpacityChoices));

    private static Venue.VenueSettings DistinctSettings() => new()
    {
        ShowEstimatedWaitTime = false,
        ShowIdleSingerCountdown = false,
        TippingEnabled = false,
        WarnOnDuplicateSong = true,
        DuplicateSongWindowHours = 8,
        RefuseSongQueuedForAnotherSinger = true,
        RemoteSongLimit = 3,
        RemoveIdleSingersAfterMinutes = 15,
        SkipSteps = new SkipSteps { Steps = [new SkipStep { Kind = SkipStepKind.Places, Places = 3 }, new SkipStep { Kind = SkipStepKind.Remove }] },
        QueueRotation = new QueueRotationConfig { StrategyId = "weighted-fair" },
        BrandingImageMediaId = Guid.NewGuid(),
        VenueLogoMediaId = Guid.NewGuid(),
        HostLogoMediaId = Guid.NewGuid(),
        AdPoolId = Guid.NewGuid(),
        BreakMusicPoolId = Guid.NewGuid(),
        BreakMusicDuringSong = BreakMusicDuringSong.KeepPlayingSilent,
        CrossfadeIntoBreakMusic = true,
        AllowAliases = true,
        ShowQueueToGuests = false,
        MarqueeEnabled = true,
        MarqueeSingerCount = 7,
        MarqueeMessage = "Two-for-one Tuesdays",
        MarqueeEntryFormat = "{song}",
        MarqueeNoSongFormat = "#{position} {singer}",
        MarqueePosition = MarqueePosition.Top,
        MarqueeBackgroundColor = "#123456",
        MarqueeTextColor = "#abcdef",
        MarqueeFontSizePixels = 40,
        MarqueeScrollSpeed = 120,
        MarqueePinLabel = true,
        MarqueeOncePerPass = true,
        MarqueeBackgroundOpacity = 55,
        MarqueeSingerColor = "#111111",
        MarqueeSongColor = "#222222",
        MarqueeDividerColor = "#333333",
        ThemePrimaryColor = "#b00001",
        ThemeHighlightColor = "#b00002",
        ThemeTextColor = "#b00003",
        ThemeShadowColor = "#b00004",
        ScreenBackgroundColor = "#b00005",
        LyricsSungColor = "#b00006",
        LyricsUnsungColor = "#b00007",
        LyricsOutlineColor = "#b00008",
        IntroTextColor = "#b00009",
        IntroOutlineColor = "#b0000a",
        NextSingerTextColor = "#b0000b",
        NextSingerNameColor = "#b0000c",
        NextSingerPanelColor = "#b0000d",
        NextSingerPanelEdgeColor = "#b00012",
        NextSingerWordEdgeColor = "#b00013",
        NextSingerPanelOpacity = 85,
        NextSingerPanelBlur = NextSingerPanelBlur.Light,
        NextSingerPanelEdge = NextSingerPanelEdge.Thick,
        NextSingerWordEdge = NextSingerWordEdge.Shadow,
        NextSingerFullStrengthLines = true,
        NextSingerNameSize = NextSingerNameSize.Small,
        BreakMusicCardTextColor = "#b0000e",
        BreakMusicCardBackgroundColor = "#b0000f",
        QrCodeFrameColor = "#b00010",
        QrCodeCaptionColor = "#b00011",
        MarqueeDividerShape = MarqueeDividerShape.Diamond,
        MarqueeHideDuringSong = true,
        VisualisationPlaylistId = Guid.NewGuid(),
        IdleScreen = IdleScreen.Blank,
        IdleVisualisationPlaylistId = Guid.NewGuid(),
        CdgBackground = CdgBackground.ShowVenue,
        NextSingerBackground = NextSingerBackground.Visualisation,
        AutoAnnounceNextSinger = true,
        NightEndsAt = new TimeOnly(2, 0),
        LyricsOffsetMilliseconds = -120,
        StopFadeSeconds = 8,
        OutroStopSeconds = 7,
        OutroStopLastSeconds = 7,
        BreakMusicFadeSeconds = 3,
        DefaultBackingVolume = 60,
        ColorBlindFriendlyLyrics = true,
        ShowLyricsOffsetControl = true,
        LeadInGraceSeconds = 10,
        DynamicLeadIns = true,
        DynamicLeadInPauseSeconds = 2,
        SongControlStyle = SongControlStyle.Dials,
        ShowPreviewPanel = false,
        EstimatedWaitRounding = EstimatedWaitRounding.TenMinutes,
        EstimatedWaitGapSeconds = 90,
        DefaultSearchMode = "ExampleMediaProvider",
        QrCodeSource = "khost.plugins.example",
        QrCodeCorner = OverlayCorner.TopLeft,
        QrCodeSize = QrCodeSize.Large,
        LyricProgress = LyricProgress.Bars,
        LyricProgressPosition = LyricProgressPosition.Top,
        LyricProgressSize = LyricProgressSize.Large,
        QrCodeHideDuringSong = true,
        QrCodeSafeZone = 3,
        QrCodeOffset = 5.5,
        BrandingImageScaling = ImageScaling.Fill,
        BreakMusicCardEnabled = true,
        BreakMusicCardCorner = OverlayCorner.TopRight,
        ScreenLayout = DistinctLayout(),
    };

    /// <summary>A layout whose older settings, as WriteLegacy writes them, are the ones
    /// <see cref="DistinctSettings"/> gives: marquee on top hidden during songs, large bars on top,
    /// a large QR top-left hidden during songs, the break card top-right; plus an item only the layout
    /// knows (the logo, left of the bottom row's gap) and gaps away from their defaults.</summary>
    private static ScreenLayout DistinctLayout()
    {
        var notDuringSongs = ScreenMoments.All & ~ScreenMoments.Singing;
        var layout = ScreenLayouts.Normalise(new ScreenLayout
        {
            Items =
            [
                new() { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Top, Order = 0, Size = ScreenItemSize.Large, Moments = notDuringSongs },
                new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Top, Order = 1, Moments = notDuringSongs },
                new() { Item = ScreenItem.LyricProgress, Slot = ScreenSlot.Top, Order = 2, Size = ScreenItemSize.Large, Moments = ScreenMoments.Singing },
                new() { Item = ScreenItem.BreakMusicCard, Slot = ScreenSlot.Top, Order = 3, Moments = ScreenMoments.BetweenSingers },
                new() { Item = ScreenItem.VenueLogo, Slot = ScreenSlot.Bottom, Order = 0, Size = ScreenItemSize.Small, Moments = ScreenMoments.BetweenSingers },
            ],
            TopGap = 2,
            BottomGap = 1,
            // Every edge its own; the code sits top-left, so its old offset is the larger of top
            // and left: DistinctSettings' 5.5.
            MarginTop = 5.5,
            MarginBottom = 1,
            MarginLeft = 2,
            MarginRight = 3,
        });

        // Holds the two together: a change to either that breaks the pairing fails here, not as a
        // confusing mismatch in the round trip.
        var written = new Venue.VenueSettings();
        ScreenLayouts.WriteLegacy(written, layout);
        Assert.Equal(
            (true, MarqueePosition.Top, true, (OverlayCorner?)OverlayCorner.TopLeft, (QrCodeSize?)QrCodeSize.Large, true),
            (written.MarqueeEnabled, written.MarqueePosition, written.MarqueeHideDuringSong, written.QrCodeCorner, written.QrCodeSize, written.QrCodeHideDuringSong));
        Assert.Equal(
            (true, (OverlayCorner?)OverlayCorner.TopRight, LyricProgressPosition.Top, (LyricProgressSize?)LyricProgressSize.Large),
            (written.BreakMusicCardEnabled, written.BreakMusicCardCorner, written.LyricProgressPosition, written.LyricProgressSize));
        Assert.Equal(5.5, written.QrCodeOffset);

        return layout;
    }
}
