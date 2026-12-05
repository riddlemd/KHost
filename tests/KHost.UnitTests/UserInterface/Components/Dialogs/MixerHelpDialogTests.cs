using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.MixerHelp;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Mixer help (Beta): the music channel's four knobs for the song on now.</summary>
public class MixerHelpDialogTests : BunitContext
{
    private readonly IMixerHelp _help = Substitute.For<IMixerHelp>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Guid _song = Guid.NewGuid();
    private readonly Guid _turn = Guid.NewGuid();
    private bool _closed;

    public MixerHelpDialogTests()
    {
        this.AddKHostTestDefaults(broker: _broker);
        Services.AddSingleton(_help);
        Services.AddSingleton(_playback);
        _help.Enabled.Returns(true);
        _playback.CurrentPerformance.Returns(new Performance { Id = _turn });
    }

    private static readonly MixerAdvice Jolene = new(new SongTone(-14.3, 0, 0, 0), MixerBaseline.Tonight, -13.2, 6,
        new KnobAdvice(1, -1.1), new KnobAdvice(2, -2.2), new KnobAdvice(-2, 2.4), new KnobAdvice(0, 0.2));

    private IRenderedComponent<MixerHelpDialog> Open() => Render<MixerHelpDialog>(p => p
        .Add(d => d.IsOpen, true)
        .Add(d => d.MediaId, _song)
        .Add(d => d.PerformanceId, _turn)
        .Add(d => d.SongTitle, "Jolene")
        .Add(d => d.Artist, "Dolly Parton")
        .Add(d => d.Singer, "Eli")
        .Add(d => d.OnClose, () => _closed = true));

    [Fact]
    public void Measured_ShowsTheFourKnobs_ForTheMusicChannel()
    {
        _help.StatusOf(_song).Returns(MixerHelpStatus.Ready);
        _help.AdviceFor(_song).Returns(Jolene);

        var dialog = Open();

        Assert.Contains("Mixer help · music channel", dialog.Find(".kh-dialog__header").TextContent);
        Assert.Contains("Jolene", dialog.Find(".kh-mixer-help__song").TextContent);
        Assert.Contains("Dolly Parton · Eli", dialog.Find(".kh-mixer-help__song").TextContent);
        var knobs = dialog.FindAll(".kh-mixer-help__knob");
        Assert.Equal(["Gain", "Low", "Mid", "High"], knobs.Select(k => k.QuerySelector("h5")!.TextContent));
        Assert.Equal(["+1", "+2", "−2", "0"], knobs.Select(k => k.QuerySelector(".kh-mixer-help__value")!.TextContent));
        Assert.Equal("Music channel low (under 250 Hz): 2.2 dB less than typical", knobs[1].GetAttribute("title"));
        Assert.Empty(knobs[3].QuerySelectorAll(".kh-mixer-help__arc"));
        Assert.Single(knobs[1].QuerySelectorAll(".kh-mixer-help__arc"));
        Assert.Equal("Music track −14.3 LUFS · tonight −13.2 LUFS over 6 songs", dialog.Find(".kh-mixer-help__foot").TextContent);
        Assert.DoesNotContain("left alone", dialog.Markup);
    }

    [Fact]
    public void NotMeasuredYet_SaysMeasuring_ThenShowsTheKnobs()
    {
        _help.StatusOf(_song).Returns(MixerHelpStatus.Measuring);
        var dialog = Open();
        Assert.Equal("Measuring…", dialog.Find(".kh-mixer-help__state").TextContent);
        Assert.Empty(dialog.FindAll(".kh-mixer-help__knob"));

        _help.StatusOf(_song).Returns(MixerHelpStatus.Ready);
        _help.AdviceFor(_song).Returns(Jolene);
        _broker.Announce(new MixerHelpChanged(_song));

        dialog.WaitForAssertion(() => Assert.Equal(4, dialog.FindAll(".kh-mixer-help__knob").Count));
    }

    [Fact]
    public void CouldNotMeasure_SaysSo()
    {
        _help.StatusOf(_song).Returns(MixerHelpStatus.Unavailable);

        Assert.Equal("This song couldn't be measured.", Open().Find(".kh-mixer-help__state").TextContent);
    }

    [Fact]
    public async Task NextSingersSongStarts_Closes()
    {
        Open();

        _playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid() });
        await _broker.PublishAsync(new PlaybackChanged());

        Assert.True(_closed);
    }

    [Fact]
    public async Task SameSongPausedOrEnded_StaysOpen()
    {
        Open();

        await _broker.PublishAsync(new PlaybackChanged());
        _playback.CurrentPerformance.Returns((Performance?)null);
        await _broker.PublishAsync(new PlaybackChanged());

        Assert.False(_closed);
    }

    /// <summary>The header's × closes it; a second Close button in the footer only repeated it.</summary>
    [Fact]
    public async Task HasNoCloseButton_TheHeaderXCloses()
    {
        _help.StatusOf(_song).Returns(MixerHelpStatus.Ready);
        _help.AdviceFor(_song).Returns(Jolene);
        var dialog = Open();

        Assert.Empty(dialog.FindAll(".kh-dialog__footer button"));
        Assert.NotNull(dialog.Find(".kh-mixer-help__foot"));

        await dialog.Find(".kh-dialog__close-btn").ClickAsync(new());

        Assert.True(_closed);
    }

    [Fact]
    public void StillMeasuring_HasNoFooter()
    {
        _help.StatusOf(_song).Returns(MixerHelpStatus.Measuring);

        Assert.Empty(Open().FindAll(".kh-dialog__footer"));
    }
}
