using KHost.UserInterface.Http;

namespace KHost.UnitTests.UserInterface.Http;

/// <summary>What the browser says about where a request came from (Sec-Fetch-Site), and what each route makes
/// of it.</summary>
public class PluginPageRequestRulesTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("same-origin", true)]
    [InlineData("SAME-ORIGIN", true)]
    [InlineData("same-site", false)]
    [InlineData("cross-site", false)]
    [InlineData("none", false)]
    [InlineData("anything", false)]
    public void IsFromThePage_OnlyTheSameOriginOrNothingSaid(string? site, bool expected)
        => Assert.Equal(expected, PluginPageRequestRules.IsFromThePage(site));

    [Theory]
    [InlineData(null, true)]
    [InlineData("same-origin", true)]
    [InlineData("none", true)]
    [InlineData("same-site", false)]
    [InlineData("cross-site", false)]
    public void MayLoadPageFile_AlsoWhatThePersonOpenedThemselves(string? site, bool expected)
        => Assert.Equal(expected, PluginPageRequestRules.MayLoadPageFile(site));

    [Fact]
    public void ApiMethods_LeaveOutPreflightsAndTheRest()
    {
        Assert.Equal(["DELETE", "GET", "PATCH", "POST", "PUT"], PluginPageRequestRules.ApiMethods.Order());
        Assert.Equal("X-KHost-Page-Token", PluginPageRequestRules.TokenHeader);
    }
}
