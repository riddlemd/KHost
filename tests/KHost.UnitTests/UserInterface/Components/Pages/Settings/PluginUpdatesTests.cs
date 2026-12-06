using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using KHost.UserInterface.Components.Pages.Settings;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>The one rule both Plugins tabs use for "is there an update", and the one confirmation.</summary>
public class PluginUpdatesTests
{
    private static PluginCatalogEntry Entry(params PluginCatalogRelease[] releases)
        => new() { Id = Guid.NewGuid(), Name = "Test Plugin", Releases = [.. releases] };

    private static PluginCatalogRelease Release(string version, string? contractsVersion = null) => new()
    {
        Version = version,
        ContractsVersion = contractsVersion ?? ContractsVersion.ThisHost.ToString(),
        ApiVersion = 9,
        Url = "https://example.test/plugin.zip",
        Sha256 = "abc123",
    };

    [Fact]
    public void NewerRelease_ANewerReleaseThisHostRuns_IsTheUpdate()
    {
        var newer = Release("1.1.0");

        Assert.Same(newer, PluginUpdates.NewerRelease(Entry(Release("1.0.0"), newer), "1.0.0"));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("2.0.0")]
    public void NewerRelease_NothingNewerThanWhatIsInstalled_IsNull(string installed)
        => Assert.Null(PluginUpdates.NewerRelease(Entry(Release("1.0.0")), installed));

    [Fact]
    public void NewerRelease_ANewerReleaseThatNeedsAnotherKHost_IsNull()
        => Assert.Null(PluginUpdates.NewerRelease(Entry(Release("9.0.0", contractsVersion: "99.0.0")), "1.0.0"));

    [Fact]
    public void ConfirmationMessage_AnInstall_AsksToTrustThePublisher()
    {
        var message = PluginUpdates.ConfirmationMessage([("Fresh", "1.0.0", "Jane Doe")], update: false);

        Assert.Equal(
            "<p>Fresh 1.0.0 is published by Jane Doe.</p>"
            + "<p>A plugin runs inside KHost with the same access to this machine as KHost itself. "
            + "Install it only if you trust its publisher.</p>",
            message);
    }

    [Fact]
    public void ConfirmationMessage_SeveralUpdates_ListsEach_AndSaysWhenTheyInstall()
    {
        var message = PluginUpdates.ConfirmationMessage([("A", "1.1.0", null), ("B <b>", "2.0.0", "Jo & Co")], update: true);

        Assert.Equal(
            "<ul><li>A 1.1.0 is published by an unnamed publisher.</li>"
            + "<li>B &lt;b&gt; 2.0.0 is published by Jo &amp; Co.</li></ul>"
            + "<p>A plugin runs inside KHost with the same access to this machine as KHost itself. "
            + "Update only from publishers you trust. Updates install the next time KHost starts.</p>",
            message);
    }
}
