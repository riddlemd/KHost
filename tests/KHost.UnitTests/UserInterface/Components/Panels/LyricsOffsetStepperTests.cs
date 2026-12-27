using System.Reflection;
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

/// <summary>The header's shortcut to the selected venue's lyrics offset: it shows what the venue
/// holds and saves what it shows there.</summary>
public class LyricsOffsetStepperTests : BunitContext
{
    private const string Stepper = ".kh-lyrics-offset";
    private const string Earlier = ".kh-lyrics-offset__earlier";
    private const string Later = ".kh-lyrics-offset__later";
    private const string Value = ".kh-lyrics-offset__value";

    private readonly IAppSettingsService _appSettings = Substitute.For<IAppSettingsService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    // What the database holds: read as a copy, as the real service hands out, and replaced by a save.
    private Venue? _venue = new() { Id = Guid.NewGuid(), Name = "Bar", Settings = { ShowLyricsOffsetControl = true } };

    private int SavedOffset
    {
        get => _venue!.Settings.LyricsOffsetMilliseconds;
        set => _venue!.Settings.LyricsOffsetMilliseconds = value;
    }

    public LyricsOffsetStepperTests()
    {
        _venues.ReadSelectedVenueAsync().Returns(_ => _venue is null
            ? null
            : new Venue { Id = _venue.Id, Name = _venue.Name, Settings = _venue.Settings.Clone() });
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(call =>
        {
            _venue = call.Arg<Venue>();
            return Task.CompletedTask;
        });

        Services.AddSingleton(_appSettings);
        Services.AddSingleton(_flash);
        Services.AddSingleton(_venues);
        Services.AddSingleton<IMessageBroker>(_broker);
        Services.AddScoped<KHost.UserInterface.Services.SelectedVenueChanges>();
        // No host picked: a save goes to the venue.
        Services.AddSingleton(Substitute.For<KHost.Domain.Services.Hosts.IHostsService>());
    }

    private IRenderedComponent<LyricsOffsetStepper> RenderStepper(bool songHasTimedLyrics = true)
        => Render<LyricsOffsetStepper>(p => p.Add(s => s.SongHasTimedLyrics, songHasTimedLyrics));

    /// <summary>The venue's "Show the offset on Now Playing" left off: no stepper, whatever the offset.</summary>
    [Fact]
    public void Render_TheVenueLeavesItOff_DrawsNothing()
    {
        _venue!.Settings.ShowLyricsOffsetControl = false;
        SavedOffset = -120;

        Assert.Empty(RenderStepper().FindAll(Stepper));
    }

    /// <summary>Turned on or off at the venue (Edit Venue, a host picked, another venue selected) while
    /// the dashboard is open: the header follows at once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheVenuesShowSettingMoved_TheHeaderFollows(bool was)
    {
        _venue!.Settings.ShowLyricsOffsetControl = was;
        var cut = RenderStepper();

        _venue.Settings.ShowLyricsOffsetControl = !was;
        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));

        cut.WaitForAssertion(() => Assert.Equal(!was, cut.FindAll(Stepper).Count == 1));
    }

    [Fact]
    public void Render_ASongWithNoTimedWords_DrawsNothing()
    {
        Assert.Empty(RenderStepper(songHasTimedLyrics: false).FindAll(Stepper));
    }

    [Theory]
    [InlineData(-120, "−120 ms", true)]
    [InlineData(250, "+250 ms", true)]
    [InlineData(0, "0 ms", false)]
    public void Render_ShowsTheSavedOffset(int offset, string label, bool set)
    {
        SavedOffset = offset;

        var value = RenderStepper().Find(Value);

        Assert.Equal(label, value.TextContent.Trim());
        Assert.Equal(set, value.ClassList.Contains("kh-lyrics-offset__value--set"));
    }

    [Theory]
    [InlineData(Earlier, -130, "−130 ms")]
    [InlineData(Later, -110, "−110 ms")]
    public async Task Click_AStep_SavesTheOffsetMovedTenMilliseconds_AndShowsIt(string button, int expected, string label)
    {
        SavedOffset = -120;
        _venue!.Settings.MarqueeMessage = "Two for one";
        var cut = RenderStepper();

        await cut.Find(button).ClickAsync(new());

        // On the venue, with the rest of it as it was; App Settings is not written at all.
        await _venues.Received(1).UpdateAsync(Arg.Is<Venue>(v => v.Settings.LyricsOffsetMilliseconds == expected && v.Settings.MarqueeMessage == "Two for one"));
        await _appSettings.DidNotReceive().SaveAsync(Arg.Any<AppSettings>());
        Assert.Equal(label, cut.Find(Value).TextContent.Trim());
    }

    [Fact]
    public async Task Click_SeveralSteps_EndsOnTheLastOne()
    {
        var cut = RenderStepper();

        await cut.Find(Later).ClickAsync(new());
        await cut.Find(Later).ClickAsync(new());
        await cut.Find(Later).ClickAsync(new());

        Assert.Equal(30, SavedOffset);
        Assert.Equal("+30 ms", cut.Find(Value).TextContent.Trim());
    }

    /// <summary>The first click's save announces itself while the second waits its turn: that reading
    /// is older than what the host clicked to, and must not pull the value back.</summary>
    [Fact]
    public async Task AReadingArrivingMidBurst_DoesNotPullTheValueBack()
    {
        var hold = new TaskCompletionSource();
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(call =>
        {
            _venue = call.Arg<Venue>();
            return hold.Task;
        });
        var cut = RenderStepper();

        var first = cut.Find(Later).ClickAsync(new());
        var second = cut.Find(Later).ClickAsync(new());
        cut.WaitForAssertion(() => Assert.Equal("+20 ms", cut.Find(Value).TextContent.Trim()), TimeSpan.FromSeconds(5));

        // The first save stored +10 and says so.
        await _broker.PublishAsync(new SelectedVenueChanged()).WaitAsync(TimeSpan.FromSeconds(5));
        await Services.GetRequiredService<SelectedVenueChanges>().LastRefresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("+20 ms", cut.Find(Value).TextContent.Trim());

        hold.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(20, SavedOffset);
    }

    [Theory]
    [InlineData(-2000, Earlier, Later)]
    [InlineData(2000, Later, Earlier)]
    public void Render_AtTheLimit_DisablesTheStepPastIt(int offset, string disabled, string enabled)
    {
        SavedOffset = offset;

        var cut = RenderStepper();

        Assert.True(cut.Find(disabled).HasAttribute("disabled"));
        Assert.False(cut.Find(enabled).HasAttribute("disabled"));
    }

    /// <summary>A hand-edited offset off the 10 ms grid still stops at the limit rather than passing it.</summary>
    [Fact]
    public async Task Click_AStepThatWouldPassTheLimit_StopsAtIt()
    {
        SavedOffset = -1995;
        var cut = RenderStepper();

        await cut.Find(Earlier).ClickAsync(new());

        Assert.Equal(-2000, SavedOffset);
    }

    [Fact]
    public async Task Click_TheValue_SetsTheOffsetBackToZero()
    {
        SavedOffset = -120;
        var cut = RenderStepper();

        await cut.Find(Value).ClickAsync(new());

        await _venues.Received(1).UpdateAsync(Arg.Is<Venue>(v => v.Settings.LyricsOffsetMilliseconds == 0));
        Assert.Equal("0 ms", cut.Find(Value).TextContent.Trim());
    }

    [Fact]
    public async Task Click_TheValueAtZero_SavesNothing()
    {
        var cut = RenderStepper();

        await cut.Find(Value).ClickAsync(new());

        await _venues.DidNotReceive().UpdateAsync(Arg.Any<Venue>());
    }

    [Fact]
    public async Task Click_TheSaveFails_GoesBackToTheSavedOffset_AndSaysSo()
    {
        SavedOffset = -120;
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(Task.FromException(new InvalidOperationException("database is locked")));
        var cut = RenderStepper();

        await cut.Find(Later).ClickAsync(new());

        Assert.Equal("−120 ms", cut.Find(Value).TextContent.Trim());
        _flash.Received(1).Show("The lyrics offset could not be saved.", FlashType.Warning);
    }

    /// <summary>Another console, or Edit Venue, saved it: this one follows.</summary>
    [Fact]
    public void TheAdjustmentsChange_ReadsTheOffsetAgain()
    {
        var cut = RenderStepper();

        SavedOffset = 90;
        _broker.Announce(new TimedLyricsSettingsChanged());

        cut.WaitForAssertion(() => Assert.Equal("+90 ms", cut.Find(Value).TextContent.Trim()));
    }

    /// <summary>The offset is the room's: another venue selected shows that venue's.</summary>
    [Fact]
    public void AnotherVenueSelected_ShowsItsOffset()
    {
        SavedOffset = -120;
        var cut = RenderStepper();

        _venue = new Venue { Id = Guid.NewGuid(), Name = "Club", Settings = new Venue.VenueSettings { LyricsOffsetMilliseconds = 40, ShowLyricsOffsetControl = true } };
        _broker.Announce(new SelectedVenueChanged());

        cut.WaitForAssertion(() => Assert.Equal("+40 ms", cut.Find(Value).TextContent.Trim()));
    }

    /// <summary>With no venue there is nowhere to keep an offset.</summary>
    [Fact]
    public void Render_WithNoVenueSelected_DrawsNothing()
    {
        _venue = null;

        Assert.Empty(RenderStepper().FindAll(Stepper));
    }

    /// <summary>The dashboard closed while a click's save was still running. Invoked by reflection:
    /// bUnit's dispatch swallows the exception the click handler would throw.</summary>
    [Fact]
    public async Task ASaveFinishingAfterTheStepperIsDisposed_DoesNotThrow()
    {
        var held = new TaskCompletionSource();
        _venues.UpdateAsync(Arg.Any<Venue>()).Returns(_ => held.Task);
        var cut = RenderStepper();
        var move = typeof(LyricsOffsetStepper).GetMethod("MoveAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        Task save = Task.CompletedTask;
        await cut.InvokeAsync(() => { save = (Task)move.Invoke(cut.Instance, [LyricsOffsetStepper.Step])!; });
        Assert.False(save.IsCompleted);
        cut.Instance.Dispose();
        held.SetResult();

        await save.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
