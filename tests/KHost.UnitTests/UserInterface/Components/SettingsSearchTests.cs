using Bunit;
using KHost.UserInterface.Components;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The search box at the top of App Settings and Edit Venue. The box is markup; settings-search.js
/// does the searching in the page, so typing never crosses the circuit (its matching is tested in
/// screen-ui-tests/console-settings-search.test.js). Here: what is rendered and what the page script is
/// told.</summary>
public class SettingsSearchTests : BunitContext
{
    public SettingsSearchTests()
    {
        this.AddKHostTestDefaults();
        JSInterop.Mode = JSRuntimeMode.Strict;
    }

    [Fact]
    public void RendersALabelledSearchBox_AClearButton_AndAQuietCountLine()
    {
        JSInterop.SetupModule(i => i.Identifier == "KHostSettingsSearch.attach");

        var cut = Render<SettingsSearch>(ps => ps.Add(p => p.Profile, SettingsSearchProfile.App));

        var input = cut.Find(".kh-settings-search input");
        Assert.Equal("search", input.GetAttribute("type"));
        Assert.Equal("Search settings", input.GetAttribute("aria-label"));
        Assert.Equal("Search settings", input.GetAttribute("placeholder"));
        Assert.Equal("off", input.GetAttribute("autocomplete"));
        Assert.Equal("Clear search", cut.Find(".kh-settings-search__clear").GetAttribute("aria-label"));
        Assert.Equal("polite", cut.Find(".kh-settings-search__count").GetAttribute("aria-live"));
    }

    [Theory]
    [InlineData(SettingsSearchProfile.App, "app")]
    [InlineData(SettingsSearchProfile.Venue, "venue")]
    public void TheBox_IsHandedToThePageScript_WithWhatItSearches(SettingsSearchProfile profile, string name)
    {
        JSInterop.SetupModule(i => i.Identifier == "KHostSettingsSearch.attach");

        Render<SettingsSearch>(ps => ps.Add(p => p.Profile, profile));

        var call = Assert.Single(JSInterop.Invocations["KHostSettingsSearch.attach"]);
        Assert.IsType<Microsoft.AspNetCore.Components.ElementReference>(call.Arguments[0]);
        Assert.Equal(name, call.Arguments[1]);
    }

    /// <summary>Closing the dialog or leaving the page lets the script go: its listeners and the
    /// highlights it drew.</summary>
    [Fact]
    public async Task Disposed_ThePageScriptLetsGo()
    {
        var handle = JSInterop.SetupModule(i => i.Identifier == "KHostSettingsSearch.attach");
        handle.SetupVoid("detach").SetVoidResult();
        var cut = Render<SettingsSearch>(ps => ps.Add(p => p.Profile, SettingsSearchProfile.Venue));

        await cut.Instance.DisposeAsync();

        handle.VerifyInvoke("detach");
    }

    /// <summary>The circuit gone (the window closing) is no reason to throw on the way out.</summary>
    [Fact]
    public async Task Disposed_AfterTheCircuitWentAway_IsQuiet()
    {
        var handle = JSInterop.SetupModule(i => i.Identifier == "KHostSettingsSearch.attach");
        handle.SetupVoid("detach").SetException(new Microsoft.JSInterop.JSDisconnectedException("gone"));
        var cut = Render<SettingsSearch>(ps => ps.Add(p => p.Profile, SettingsSearchProfile.App));

        await cut.Instance.DisposeAsync();

        handle.VerifyInvoke("detach");
    }

    /// <summary>Not let go twice: disposing again finds nothing held.</summary>
    [Fact]
    public async Task DisposedTwice_LetsGoOnce()
    {
        var handle = JSInterop.SetupModule(i => i.Identifier == "KHostSettingsSearch.attach");
        handle.SetupVoid("detach").SetVoidResult();
        var cut = Render<SettingsSearch>(ps => ps.Add(p => p.Profile, SettingsSearchProfile.App));

        await cut.Instance.DisposeAsync();
        await cut.Instance.DisposeAsync();

        handle.VerifyInvoke("detach", calledTimes: 1);
    }
}
