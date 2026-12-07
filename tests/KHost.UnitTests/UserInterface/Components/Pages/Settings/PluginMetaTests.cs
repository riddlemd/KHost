using KHost.Abstractions.Models.Plugins;
using KHost.UserInterface.Components.Pages.Settings;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

public class PluginMetaTests
{
    private static PluginManifest Manifest(string? author = null, string? license = null, string? homepage = null,
        string? repository = null, string? support = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test",
        Version = "1.0.0",
        Author = author,
        License = license,
        Homepage = homepage,
        Repository = repository,
        Support = support,
    };

    [Fact]
    public void ForInstalled_ListsEverythingDeclared_InOrder()
    {
        var items = PluginMeta.ForInstalled(Manifest("Jane Doe", "MIT", "https://www.janedoe.dev/plugin",
            "https://github.com/janedoe/plugin", "https://github.com/janedoe/plugin/issues"));

        Assert.Equal(["by Jane Doe", "MIT", "janedoe.dev", "Source", "Help"], items.Select(i => i.Text));
        Assert.Equal([null, null, "https://www.janedoe.dev/plugin", "https://github.com/janedoe/plugin",
            "https://github.com/janedoe/plugin/issues"], items.Select(i => i.Url));
    }

    [Fact]
    public void ForInstalled_LeavesOutWhatThePublisherDidNotGive()
        => Assert.Equal(["by KHost"], PluginMeta.ForInstalled(Manifest("KHost")).Select(i => i.Text));

    [Fact]
    public void ForInstalled_NoManifest_IsEmpty()
        => Assert.Empty(PluginMeta.ForInstalled(null));

    [Theory]
    [InlineData("janedoe.dev")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.test/plugin")]
    [InlineData("   ")]
    public void ForInstalled_OnlyAbsoluteHttpLinksAreShown(string homepage)
        => Assert.Empty(PluginMeta.ForInstalled(Manifest(homepage: homepage)));

    [Fact]
    public void ForAvailable_ShowsReleaseDateAndDownloadSize()
    {
        var entry = new PluginCatalogEntry { Id = Guid.NewGuid(), Name = "Test", Author = "KHost", License = "MIT" };
        var release = new PluginCatalogRelease
        {
            Version = "1.0.0",
            SizeBytes = 2_936_013,
            Released = new DateTimeOffset(2026, 11, 21, 18, 0, 0, TimeSpan.Zero),
        };

        var items = PluginMeta.ForAvailable(entry, release);

        Assert.Equal("by KHost", items[0].Text);
        Assert.Equal("MIT", items[1].Text);
        Assert.StartsWith("Released ", items[2].Text);
        Assert.Contains("2026", items[2].Text);
        Assert.Equal("2.8 MB", items[3].Text);
    }

    [Fact]
    public void ForAvailable_ReleaseWithoutADateOrSize_SkipsThem()
    {
        var entry = new PluginCatalogEntry { Id = Guid.NewGuid(), Name = "Test", Author = "KHost" };

        Assert.Equal(["by KHost"], PluginMeta.ForAvailable(entry, new PluginCatalogRelease { Version = "1.0.0" }).Select(i => i.Text));
    }

    /// <summary>Midday UTC, so the local date is the same in any time zone within eleven hours.</summary>
    [Fact]
    public void ReleaseDate_IsDayShortMonthYear()
        => Assert.Equal("21 Nov 2026", PluginMeta.ReleaseDate(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero)));
}
