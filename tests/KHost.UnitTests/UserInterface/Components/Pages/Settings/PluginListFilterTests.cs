using KHost.UserInterface.Components.Pages.Settings;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

public class PluginListFilterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MatchesQuery_BlankQuery_MatchesEverything(string? query)
        => Assert.True(PluginListFilter.MatchesQuery(query, "anything"));

    [Fact]
    public void MatchesQuery_IgnoresCaseAndSurroundingSpaces()
        => Assert.True(PluginListFilter.MatchesQuery("  karaFUN ", "KaraFun Integration"));

    [Fact]
    public void MatchesQuery_LooksInEveryField_SkippingMissingOnes()
        => Assert.True(PluginListFilter.MatchesQuery("riddle", "Zebra Themes", null, "by riddlemd"));

    [Fact]
    public void MatchesQuery_NoFieldContainsIt_DoesNotMatch()
        => Assert.False(PluginListFilter.MatchesQuery("spotify", "KaraFun Integration", "Plays KaraFun songs."));

    [Fact]
    public void MatchesType_NoTypePicked_MatchesEverything()
        => Assert.True(PluginListFilter.MatchesType("", []));

    [Fact]
    public void MatchesType_OnlyPluginsThatDeclareIt()
    {
        Assert.True(PluginListFilter.MatchesType("Themes", ["Media provider", "themes"]));
        Assert.False(PluginListFilter.MatchesType("Themes", ["Media provider"]));
    }

    [Fact]
    public void TypesOf_ListsEachTypeOnce_SortedByName()
        => Assert.Equal(
            ["Break music", "Media provider", "Themes"],
            PluginListFilter.TypesOf([["Themes"], ["Media provider", "Break music"], ["Media provider"], [" "]]));

    [Theory]
    [InlineData(PluginsManagerPage.RowState.Running, false, PluginListFilter.Running)]
    [InlineData(PluginsManagerPage.RowState.Off, false, PluginListFilter.Off)]
    [InlineData(PluginsManagerPage.RowState.RestartToLoad, false, PluginListFilter.NeedsRestart)]
    [InlineData(PluginsManagerPage.RowState.RestartToUnload, false, PluginListFilter.NeedsRestart)]
    [InlineData(PluginsManagerPage.RowState.Failed, false, PluginListFilter.Problem)]
    [InlineData(PluginsManagerPage.RowState.Incompatible, false, PluginListFilter.Problem)]
    [InlineData(PluginsManagerPage.RowState.Running, true, PluginListFilter.NeedsRestart)]
    public void InstalledStatusOf_GroupsEachRowState(PluginsManagerPage.RowState state, bool pendingRemoval, string expected)
        => Assert.Equal(expected, PluginListFilter.InstalledStatusOf(state, pendingRemoval));

    [Fact]
    public void AvailableStatusOf_GroupsEachAvailableState()
    {
        Assert.Equal(PluginListFilter.NotInstalled, PluginListFilter.AvailableStatusOf(AvailablePluginsTab.AvailableState.Installable));
        Assert.Equal(PluginListFilter.UpdateAvailable, PluginListFilter.AvailableStatusOf(AvailablePluginsTab.AvailableState.UpdateAvailable));
        Assert.Equal(PluginListFilter.Installed, PluginListFilter.AvailableStatusOf(AvailablePluginsTab.AvailableState.Installed));
        Assert.Equal(PluginListFilter.CannotInstall, PluginListFilter.AvailableStatusOf(AvailablePluginsTab.AvailableState.Incompatible));
        Assert.Equal(PluginListFilter.CannotInstall, PluginListFilter.AvailableStatusOf(AvailablePluginsTab.AvailableState.Unverified));

        foreach (var busy in new[]
                 {
                     AvailablePluginsTab.AvailableState.Installing, AvailablePluginsTab.AvailableState.Staged,
                     AvailablePluginsTab.AvailableState.StageFailed, AvailablePluginsTab.AvailableState.PendingRemoval,
                 })
        {
            Assert.Equal(PluginListFilter.InProgress, PluginListFilter.AvailableStatusOf(busy));
        }
    }

    [Fact]
    public void EveryStatusAStateMapsTo_IsOfferedInItsDropdown()
    {
        foreach (var state in Enum.GetValues<PluginsManagerPage.RowState>())
            Assert.Contains(PluginListFilter.InstalledStatusOf(state, pendingRemoval: false), PluginListFilter.InstalledStatuses);

        foreach (var state in Enum.GetValues<AvailablePluginsTab.AvailableState>())
            Assert.Contains(PluginListFilter.AvailableStatusOf(state), PluginListFilter.AvailableStatuses);
    }
}
