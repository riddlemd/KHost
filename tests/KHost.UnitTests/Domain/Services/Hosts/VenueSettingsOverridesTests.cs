using System.Text.Json.Nodes;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.QueueRotation;
using KHost.Domain.Services.Hosts;

namespace KHost.UnitTests.Domain.Services.Hosts;

/// <summary>A host's overrides over a venue: laid on by key, compared by key, and nothing about any
/// one setting written down anywhere.</summary>
public class VenueSettingsOverridesTests
{
    [Fact]
    public void Merge_LaysTheHostsKeysOverTheVenues()
    {
        var venue = new Venue.VenueSettings { LyricsOffsetMilliseconds = 0, MarqueeMessage = "Happy hour", TippingEnabled = true };
        var overrides = new JsonObject { ["LyricsOffsetMilliseconds"] = -80, ["TippingEnabled"] = false };

        var merged = VenueSettingsOverrides.Merge(venue, overrides);

        Assert.Equal(-80, merged.LyricsOffsetMilliseconds);
        Assert.False(merged.TippingEnabled);
        Assert.Equal("Happy hour", merged.MarqueeMessage);
    }

    [Fact]
    public void Merge_LeavesTheVenuesOwnSettingsAlone()
    {
        var venue = new Venue.VenueSettings { LyricsOffsetMilliseconds = 40 };

        VenueSettingsOverrides.Merge(venue, new JsonObject { ["LyricsOffsetMilliseconds"] = -80 });

        Assert.Equal(40, venue.LyricsOffsetMilliseconds);
    }

    /// <summary>A grouped setting is one override: the host's rotation replaces the venue's whole.</summary>
    [Fact]
    public void Merge_ReplacesAGroupedSettingWhole()
    {
        var venue = new Venue.VenueSettings { QueueRotation = new QueueRotationConfig { CoolDownSlots = 3, FirstTimeBoostSlots = 2 } };
        var host = new Venue.VenueSettings { QueueRotation = new QueueRotationConfig { CoolDownSlots = 7 } };

        var merged = VenueSettingsOverrides.Merge(venue, VenueSettingsOverrides.Pick(host, ["QueueRotation"]));

        Assert.Equal(7, merged.QueueRotation!.CoolDownSlots);
        Assert.Equal(new QueueRotationConfig().FirstTimeBoostSlots, merged.QueueRotation.FirstTimeBoostSlots);
    }

    /// <summary>What a CD+G plays over is a host's to choose like any venue setting, either way round.</summary>
    [Theory]
    [InlineData(CdgBackground.KeepDisc, CdgBackground.ShowVenue)]
    [InlineData(CdgBackground.ShowVenue, CdgBackground.KeepDisc)]
    public void Merge_AHostsCdgBackground_WinsOverTheVenues(CdgBackground venues, CdgBackground hosts)
    {
        var overrides = VenueSettingsOverrides.Pick(new Venue.VenueSettings { CdgBackground = hosts }, [nameof(Venue.VenueSettings.CdgBackground)]);

        var merged = VenueSettingsOverrides.Merge(new Venue.VenueSettings { CdgBackground = venues }, overrides);

        Assert.Equal(hosts, merged.CdgBackground);
        Assert.Contains(nameof(Venue.VenueSettings.CdgBackground), VenueSettingsOverrides.Keys);
    }

    /// <summary>A setting renamed after a host saved it must not break the rest of their overrides.</summary>
    [Fact]
    public void Merge_SkipsAKeyTheSettingsNoLongerHave()
    {
        var merged = VenueSettingsOverrides.Merge(new Venue.VenueSettings(),
            new JsonObject { ["RenamedLongAgo"] = 5, ["MarqueeMessage"] = "Mine" });

        Assert.Equal("Mine", merged.MarqueeMessage);
    }

    [Fact]
    public void Merge_SkipsAValueThatNoLongerReadsAsItsType()
    {
        var merged = VenueSettingsOverrides.Merge(new Venue.VenueSettings { LyricsOffsetMilliseconds = 40 },
            new JsonObject { ["LyricsOffsetMilliseconds"] = "not a number", ["MarqueeMessage"] = "Mine" });

        Assert.Equal(40, merged.LyricsOffsetMilliseconds);
        Assert.Equal("Mine", merged.MarqueeMessage);
    }

    [Fact]
    public void Merge_WithNoOverrides_IsAnEqualCopy()
    {
        var venue = new Venue.VenueSettings { MarqueeMessage = "Happy hour" };

        var merged = VenueSettingsOverrides.Merge(venue, null);

        Assert.NotSame(venue, merged);
        Assert.Empty(VenueSettingsOverrides.ChangedKeys(venue, merged));
    }

    /// <summary>Every property survives the trip through JSON, so a setting added later is
    /// overridable without anyone writing code for it.</summary>
    [Fact]
    public void EveryTopLevelSetting_IsAKey()
    {
        var names = typeof(Venue.VenueSettings).GetProperties()
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
            .Select(p => p.Name);

        Assert.Equal(names.Order(), VenueSettingsOverrides.Keys.Order());
    }

    [Fact]
    public void ChangedKeys_NamesOnlyTheSettingsThatDiffer()
    {
        var before = new Venue.VenueSettings { LyricsOffsetMilliseconds = 0, MarqueeMessage = "A" };
        var after = before.Clone();
        after.LyricsOffsetMilliseconds = 30;
        after.ScreenLayout = new ScreenLayout { TopGap = 2 };

        Assert.Equal(["LyricsOffsetMilliseconds", "ScreenLayout"],
            VenueSettingsOverrides.ChangedKeys(before, after).Order());
    }

    /// <summary>A change deep inside a grouped setting names the group, the unit a host overrides.</summary>
    [Fact]
    public void ChangedKeys_NamesTheGroupForAChangeInsideIt()
    {
        var before = new Venue.VenueSettings { QueueRotation = new QueueRotationConfig() };
        var after = before.Clone();
        after.QueueRotation!.CoolDownSlots = 9;

        Assert.Equal(["QueueRotation"], VenueSettingsOverrides.ChangedKeys(before, after));
    }

    [Fact]
    public void Pick_TakesOnlyTheNamedKeysTheSettingsHave()
    {
        var picked = VenueSettingsOverrides.Pick(new Venue.VenueSettings { MarqueeMessage = "Mine" }, ["MarqueeMessage", "Gone"]);

        Assert.Equal(["MarqueeMessage"], picked.Select(p => p.Key));
        Assert.Equal("Mine", picked["MarqueeMessage"]!.GetValue<string>());
    }

    [Fact]
    public void KnownKeys_LeavesOutStaleKeys()
        => Assert.Equal(["TippingEnabled"],
            VenueSettingsOverrides.KnownKeys(new JsonObject { ["TippingEnabled"] = false, ["Gone"] = 1 }));
}
