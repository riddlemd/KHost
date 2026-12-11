using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The break music bar's shortcut to "Stop after the last lyric": it shows what is saved and
/// saves the flip through the one-setting save.</summary>
public class OutroStopToggleTests : BunitContext
{
    private const string Toggle = "button[aria-label='Stop after the last lyric']";

    private readonly IAppSettingsService _appSettings = Substitute.For<IAppSettingsService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private AppSettings _saved = new();

    public OutroStopToggleTests()
    {
        _appSettings.Current.Returns(_ => _saved with { });
        Services.AddSingleton(_appSettings);
        Services.AddSingleton(_flash);
    }

    [Theory]
    [InlineData(4, 5, "true", "on, 4 s — click to turn off")]
    [InlineData(0, 7, "false", "off — click to turn on (7 s)")]
    public void ShowsTheSavedSetting_AndTheSecondsOnWouldUse(int seconds, int last, string pressed, string says)
    {
        _saved = new AppSettings { OutroStopSeconds = seconds, OutroStopLastSeconds = last };

        var button = Render<OutroStopToggle>().Find(Toggle);

        Assert.Equal(pressed, button.GetAttribute("aria-pressed"));
        Assert.Equal(seconds > 0, button.ClassList.Contains("kh-outro-stop-toggle--on"));
        Assert.EndsWith(says, button.GetAttribute("title"));
    }

    /// <summary>Music + out, the same in both states: on is the button's border and fill.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void TheIcon_IsANoteWithAnArrowOut(int seconds)
    {
        _saved = new AppSettings { OutroStopSeconds = seconds };

        var glyph = Render<OutroStopToggle>().Find($"{Toggle} .kh-outro-stop-toggle__glyph");

        Assert.Equal(["bi-music-note-beamed", "bi-arrow-right"],
            glyph.QuerySelectorAll("i").Select(i => i.ClassList.First(c => c.StartsWith("bi-"))));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3, false)]
    public async Task Click_SavesTheFlip(int seconds, bool turnsOn)
    {
        _saved = new AppSettings { OutroStopSeconds = seconds };
        var cut = Render<OutroStopToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        await _appSettings.Received(1).SaveOutroStopAsync(turnsOn);
    }

    /// <summary>Read back from the settings after the save, so it shows what was written.</summary>
    [Fact]
    public async Task AfterTheSave_ItShowsTheNewValue()
    {
        _appSettings.SaveOutroStopAsync(true).Returns(_ =>
        {
            _saved = _saved with { OutroStopSeconds = 5 };
            return Task.CompletedTask;
        });
        var cut = Render<OutroStopToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task ASaveThatFails_SaysSo()
    {
        _appSettings.SaveOutroStopAsync(Arg.Any<bool>()).Returns(Task.FromException(new IOException("disk full")));
        var cut = Render<OutroStopToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        _flash.Received(1).Show("Stop after the last lyric could not be saved.", FlashType.Warning);
        Assert.False(cut.Find(Toggle).HasAttribute("disabled"));
    }
}
