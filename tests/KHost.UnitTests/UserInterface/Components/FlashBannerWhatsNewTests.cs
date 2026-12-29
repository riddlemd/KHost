using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The "What's new" card: after an update that started mid-show, it waits for the host.</summary>
public class FlashBannerWhatsNewTests : BunitContext
{
    private readonly IWhatsNew _whatsNew = Substitute.For<IWhatsNew>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly WhatsNewRange _range = new("2.6.0", "2.7.0");

    public FlashBannerWhatsNewTests()
    {
        var broker = new MessageBroker(NullLogger<MessageBroker>.Instance);
        Services.AddSingleton<IMessageBroker>(broker);
        Services.AddSingleton<IFlashService>(new FlashService(broker));
        Services.AddSingleton(_whatsNew);
        Services.AddSingleton(_dialogs);
        _whatsNew.Pending.Returns(_range);
    }

    private const string Card = ".kh-flash--whats-new";

    [Fact]
    public void Waiting_ShowsTheCard_AndItStays()
    {
        var cut = Render<FlashBanner>();

        Assert.Equal("KHost was updated to 2.7.0.", cut.Find($"{Card} .kh-flash__text").TextContent);
    }

    [Fact]
    public void NothingWaiting_ShowsNoCard()
    {
        _whatsNew.Pending.Returns((WhatsNewRange?)null);

        Assert.Empty(Render<FlashBanner>().FindAll(Card));
    }

    /// <summary>The stack sits above the dialog scrim, so the card hides while the dialog is up.</summary>
    [Fact]
    public void WhileTheDialogIsUp_ShowsNoCard()
    {
        _whatsNew.IsShowing.Returns(true);

        Assert.Empty(Render<FlashBanner>().FindAll(Card));
    }

    [Fact]
    public async Task SeeWhatsNew_OpensTheDialog()
    {
        var cut = Render<FlashBanner>();

        cut.Find($"{Card} .kh-flash__action").Click();

        await _dialogs.Received(1).ShowWhatsNewAsync(_range, Arg.Any<Action?>());
    }

    [Fact]
    public void Dismissing_MarksItSeen()
    {
        var cut = Render<FlashBanner>();

        cut.Find($"{Card} .kh-flash__dismiss").Click();

        _whatsNew.Received(1).MarkSeen();
    }

    [Fact]
    public void ItGoes_WhenSeen()
    {
        var cut = Render<FlashBanner>();
        Assert.NotEmpty(cut.FindAll(Card));

        _whatsNew.Pending.Returns((WhatsNewRange?)null);
        _whatsNew.Changed += Raise.Event<Action>();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(Card)));
    }
}
