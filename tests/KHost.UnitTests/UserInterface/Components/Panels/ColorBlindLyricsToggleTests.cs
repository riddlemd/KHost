using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The header's shortcut to one App Setting: it shows what is saved and saves what it shows.</summary>
public class ColorBlindLyricsToggleTests : BunitContext
{
    private const string Toggle = "button[aria-label='Colour-blind friendly lyrics']";

    private readonly IAppSettingsService _appSettings = Substitute.For<IAppSettingsService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private AppSettings _saved = new();

    public ColorBlindLyricsToggleTests()
    {
        // A fresh snapshot per read, as the real service builds one, so a click cannot edit the saved one.
        _appSettings.Current.Returns(_ => _saved with { });

        Services.AddSingleton(_appSettings);
        Services.AddSingleton(_flash);
        Services.AddSingleton<IMessageBroker>(_broker);
    }

    [Theory]
    [InlineData(true, "true", "bi-palette-fill", "on — click to turn off")]
    [InlineData(false, "false", "bi-palette", "off — click to turn on")]
    public void Render_ShowsTheSavedSetting(bool on, string pressed, string icon, string says)
    {
        _saved = new AppSettings { ColorBlindFriendlyLyrics = on };

        var button = Render<ColorBlindLyricsToggle>().Find(Toggle);

        Assert.Equal(pressed, button.GetAttribute("aria-pressed"));
        Assert.Equal(on, button.ClassList.Contains("kh-header-toggle--on"));
        Assert.Contains(icon, button.QuerySelector("i")!.ClassList);
        Assert.EndsWith(says, button.GetAttribute("title"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Click_SavesTheFlippedValue_AndShowsIt(bool on)
    {
        _saved = new AppSettings { ColorBlindFriendlyLyrics = on, SegmentSeconds = 4 };
        var cut = Render<ColorBlindLyricsToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        // That one key alone: a whole-snapshot save would pin every default into the overlay.
        await _appSettings.Received(1).SaveColorBlindFriendlyLyricsAsync(!on);
        await _appSettings.DidNotReceive().SaveAsync(Arg.Any<AppSettings>());
        Assert.Equal((!on).ToString().ToLowerInvariant(), cut.Find(Toggle).GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task Click_TheSaveFails_StaysAsSaved_AndSaysSo()
    {
        _appSettings.SaveColorBlindFriendlyLyricsAsync(Arg.Any<bool>()).Returns(Task.FromException(new IOException("Disk full")));
        var cut = Render<ColorBlindLyricsToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-pressed"));
        _flash.Received(1).Show("Colour-blind friendly lyrics could not be saved.", FlashType.Warning);
    }

    /// <summary>Another console, or the App Settings page, saved it: this one follows.</summary>
    [Fact]
    public void TheAdjustmentsChange_ReadsTheSettingAgain()
    {
        var cut = Render<ColorBlindLyricsToggle>();

        _saved = new AppSettings { ColorBlindFriendlyLyrics = true };
        _broker.Announce(new TimedLyricsSettingsChanged());

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(Toggle).GetAttribute("aria-pressed")));
    }
}
