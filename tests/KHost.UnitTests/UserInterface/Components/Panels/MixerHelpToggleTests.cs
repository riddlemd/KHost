using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.MixerHelp;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The mixer help button in Now Playing (Beta): there only while it's switched on and a
/// singer's song is loaded, with a dot when that song needs a move.</summary>
public class MixerHelpToggleTests : BunitContext
{
    private const string Button = "button[aria-label='Mixer help']";

    private readonly IMixerHelp _help = Substitute.For<IMixerHelp>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Media _song = new() { Id = Guid.NewGuid(), Title = "War Pigs", Artist = "Black Sabbath", FilePath = "/songs/war-pigs.mp4" };
    private readonly Performance _turn = new() { Id = Guid.NewGuid() };

    public MixerHelpToggleTests()
    {
        this.AddKHostTestDefaults(broker: _broker, dialogs: _dialogs);
        Services.AddSingleton(_help);
        Services.AddSingleton(_playback);

        _help.Enabled.Returns(true);
        _playback.CurrentPerformance.Returns(_turn);
        _playback.CurrentMedia.Returns(_song);
        _playback.CurrentSingerName.Returns("Ben");
    }

    private static MixerAdvice Advice(int gain) => new(new SongTone(-8.5, 0, 0, 0), MixerBaseline.Tonight, -13.2, 3,
        new KnobAdvice(gain, -gain), new KnobAdvice(0, 0), new KnobAdvice(0, 0), new KnobAdvice(0, 0));

    [Fact]
    public void Off_ShowsNoButton()
    {
        _help.Enabled.Returns(false);

        Assert.Empty(Render<MixerHelpToggle>().FindAll(Button));
    }

    [Fact]
    public void NoSongLoaded_TheButtonIsGreyedOut()
    {
        _playback.CurrentPerformance.Returns((Performance?)null);
        _playback.CurrentMedia.Returns((Media?)null);

        var button = Render<MixerHelpToggle>().Find(Button);

        Assert.True(button.HasAttribute("disabled"));
        Assert.Equal("Mixer help: available during a singer's song", button.GetAttribute("title"));
        Assert.Null(button.QuerySelector(".kh-mixer-help-toggle__dot"));
    }

    [Fact]
    public void Ad_TheButtonIsGreyedOut()
    {
        _playback.IsPlayingAd.Returns(true);
        _help.AdviceFor(_song.Id).Returns(Advice(-5));

        var button = Render<MixerHelpToggle>().Find(Button);

        Assert.True(button.HasAttribute("disabled"));
        Assert.Null(button.QuerySelector(".kh-mixer-help-toggle__dot"));
    }

    [Fact]
    public void SingersSong_TheButtonWorks()
        => Assert.False(Render<MixerHelpToggle>().Find(Button).HasAttribute("disabled"));

    [Fact]
    public void SongStarts_TheButtonLightsUp()
    {
        _playback.CurrentPerformance.Returns((Performance?)null);
        _playback.CurrentMedia.Returns((Media?)null);
        var cut = Render<MixerHelpToggle>();

        _playback.CurrentPerformance.Returns(_turn);
        _playback.CurrentMedia.Returns(_song);
        _broker.Announce(new PlaybackChanged());

        cut.WaitForAssertion(() => Assert.False(cut.Find(Button).HasAttribute("disabled")));
    }

    [Fact]
    public void SongNeedingAMove_HasTheDot()
    {
        _help.AdviceFor(_song.Id).Returns(Advice(-5));

        var button = Render<MixerHelpToggle>().Find(Button);

        Assert.NotNull(button.QuerySelector(".kh-mixer-help-toggle__dot"));
        Assert.Equal("Mixer help for the music channel: this song needs a move", button.GetAttribute("title"));
    }

    [Fact]
    public void SongNeedingNoMove_OrStillMeasuring_HasNoDot()
    {
        _help.AdviceFor(_song.Id).Returns(Advice(0));
        Assert.Null(Render<MixerHelpToggle>().Find(Button).QuerySelector(".kh-mixer-help-toggle__dot"));

        _help.AdviceFor(_song.Id).Returns((MixerAdvice?)null);
        Assert.Null(Render<MixerHelpToggle>().Find(Button).QuerySelector(".kh-mixer-help-toggle__dot"));
    }

    [Fact]
    public void Measured_TheDotAppears()
    {
        var cut = Render<MixerHelpToggle>();
        Assert.Null(cut.Find(Button).QuerySelector(".kh-mixer-help-toggle__dot"));

        _help.AdviceFor(_song.Id).Returns(Advice(-5));
        _broker.Announce(new MixerHelpChanged(_song.Id));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(Button).QuerySelector(".kh-mixer-help-toggle__dot")));
    }

    [Fact]
    public void SwitchedOn_TheButtonAppears()
    {
        _help.Enabled.Returns(false);
        var cut = Render<MixerHelpToggle>();

        _help.Enabled.Returns(true);
        _broker.Announce(new MixerHelpChanged(Guid.Empty));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(Button)));
    }

    [Fact]
    public void Click_OpensTheDialogForTheSongOnNow()
    {
        Render<MixerHelpToggle>().Find(Button).Click();

        _dialogs.Received(1).ShowMixerHelpAsync(_song.Id, _turn.Id, "War Pigs", "Black Sabbath", "Ben");
    }
}
