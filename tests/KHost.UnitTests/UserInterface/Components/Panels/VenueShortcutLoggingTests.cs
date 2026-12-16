using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The dashboard's venue-setting shortcuts (the Now Playing header's color-blind toggle and
/// lyrics offset, the break music bar's three): a save or a re-read that fails says why in the log,
/// not only in a flash or not at all.</summary>
public class VenueShortcutLoggingTests : BunitContext
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly RecordedLogs _logs;
    private readonly Venue _stored = new() { Id = Guid.NewGuid(), Name = "Bar 21" };

    public VenueShortcutLoggingTests()
    {
        this.AddKHostTestDefaults(broker: _broker, flash: _flash);
        this.UseAppSettings(new AppSettings { ShowLyricsOffsetControl = true });

        // Each read is a fresh copy, as the real service hands out.
        _venues.ReadSelectedVenueAsync().Returns(_ => new Venue { Id = _stored.Id, Name = _stored.Name, Settings = _stored.Settings.Clone() });
        Services.AddSingleton(_venues);

        _logs = this.RecordLogs();
    }

    public static TheoryData<string> Shortcuts => ["color-blind", "lyrics offset", "outro stop", "crossfade", "during a song"];

    [Theory]
    [MemberData(nameof(Shortcuts))]
    public async Task AFailedSave_IsLoggedWithItsCause_BesideTheFlash(string shortcut)
    {
        var failure = new InvalidOperationException("database is locked");
        _venues.UpdateAsync(Arg.Any<Venue>()).ThrowsAsync(failure);
        var cut = RenderShortcut(shortcut);

        await PressAsync(cut, shortcut);

        cut.WaitForAssertion(() => _flash.ReceivedWithAnyArgs().Show(default!, default), TimeSpan.FromSeconds(5));
        cut.WaitForAssertion(() => Assert.Contains(_logs.For(failure), entry => entry.Level == LogLevel.Warning), TimeSpan.FromSeconds(5));
    }

    /// <summary>The button keeps its old value either way; the log is the only place the cause shows.</summary>
    [Theory]
    [MemberData(nameof(Shortcuts))]
    public async Task AFailedReread_AfterAVenueChange_IsLoggedWithItsCause(string shortcut)
    {
        var cut = RenderShortcut(shortcut);
        var failure = new InvalidOperationException("database is locked");
        _venues.ReadSelectedVenueAsync().ThrowsAsync(failure);

        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        cut.WaitForAssertion(() => Assert.NotEmpty(_logs.For(failure)), TimeSpan.FromSeconds(5));
    }

    private IRenderedComponent<IComponent> RenderShortcut(string shortcut) => shortcut switch
    {
        "color-blind" => Render<ColorBlindLyricsToggle>(),
        "lyrics offset" => Render<LyricsOffsetStepper>(p => p.Add(s => s.SongHasTimedLyrics, true)),
        "outro stop" => Render<OutroStopToggle>(),
        "crossfade" => Render<SingerBreakCrossfadeToggle>(),
        "during a song" => Render<BreakMusicDuringSongPicker>(),
        _ => throw new ArgumentOutOfRangeException(nameof(shortcut)),
    };

    private static async Task PressAsync(IRenderedComponent<IComponent> cut, string shortcut)
    {
        switch (shortcut)
        {
            case "color-blind":
                await cut.Find("button[aria-label='Color-blind friendly lyrics']").ClickAsync(new());
                break;
            case "lyrics offset":
                await cut.Find(".kh-lyrics-offset__later").ClickAsync(new());
                break;
            case "outro stop":
                await cut.Find("button[aria-label='Stop after the last lyric']").ClickAsync(new());
                break;
            case "crossfade":
                await cut.Find("button[aria-label='Singer break crossfade']").ClickAsync(new());
                break;
            case "during a song":
                await cut.Find("button[aria-label=\"During a singer's song\"]").ClickAsync(new());
                await cut.FindAll(".kh-dropdown__item")[1].ClickAsync(new());
                break;
        }
    }
}
