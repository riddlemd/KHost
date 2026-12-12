using KHost.Abstractions.Models;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>Which venue setting each dialog field writes: the map a host's overrides and the row tags
/// run on, kept by name so no setting needs code of its own.</summary>
public class EditVenueModelSettingsKeysTests
{
    [Fact]
    public void AFieldNamedAsItsSetting_WritesThatSetting()
        => Assert.Equal("LyricsOffsetMilliseconds", EditVenueModel.SettingsKeyOf(nameof(EditVenueModel.LyricsOffsetMilliseconds)));

    [Fact]
    public void TheLayoutField_WritesTheScreenLayout()
        => Assert.Equal("ScreenLayout", EditVenueModel.SettingsKeyOf(nameof(EditVenueModel.Layout)));

    [Fact]
    public void EverySettingNamed_IsAVenueSetting()
        => Assert.All(EditVenueModel.SettingsKeys.Values, key => Assert.NotNull(typeof(Venue.VenueSettings).GetProperty(key)));

    /// <summary>A field named unlike its setting would silently be no host's to own: only the venue's
    /// own fields may be left off the map.</summary>
    [Fact]
    public void EveryFieldButTheVenuesOwn_WritesASetting()
    {
        var unmapped = typeof(EditVenueModel).GetProperties()
            .Where(p => p.CanRead && p.CanWrite)
            .Select(p => p.Name)
            .Where(name => EditVenueModel.SettingsKeyOf(name) is null);

        Assert.Equal(["Enabled", "Id", "Name", "Notes"], unmapped.Order());
    }
}
