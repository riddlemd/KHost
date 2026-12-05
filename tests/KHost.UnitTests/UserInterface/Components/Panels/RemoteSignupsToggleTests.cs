using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The singer queue's lock on remote sign-ups: the console's own state, open at every
/// launch, never saved on the venue.</summary>
public class RemoteSignupsToggleTests : BunitContext
{
    private const string Toggle = "button[aria-label='Remote sign-ups']";

    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly RemoteSignups _signups;

    public RemoteSignupsToggleTests()
    {
        _signups = new RemoteSignups(_broker, NullLogger<RemoteSignups>.Instance);

        Services.AddSingleton<IMessageBroker>(_broker);
        Services.AddSingleton<IRemoteSignups>(_signups);
    }

    [Fact]
    public void AtLaunch_ItIsUnlocked()
    {
        var button = Render<RemoteSignupsToggle>().Find(Toggle);

        Assert.Equal("true", button.GetAttribute("aria-pressed"));
        Assert.Contains("bi-unlock", button.QuerySelector("i")!.ClassList);
        Assert.EndsWith("open — click to close", button.GetAttribute("title"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Click_FlipsTheLock_AndShowsIt(bool open)
    {
        await _signups.SetOpenAsync(open);
        var cut = Render<RemoteSignupsToggle>();

        await cut.Find(Toggle).ClickAsync(new());

        Assert.Equal(!open, _signups.IsOpen);
        var button = cut.Find(Toggle);
        Assert.Equal((!open).ToString().ToLowerInvariant(), button.GetAttribute("aria-pressed"));
        Assert.Contains(open ? "bi-lock-fill" : "bi-unlock", button.QuerySelector("i")!.ClassList);
    }

    /// <summary>Another console window locking it: this one follows.</summary>
    [Fact]
    public async Task LockedElsewhere_ShowsIt()
    {
        var cut = Render<RemoteSignupsToggle>();

        await _signups.SetOpenAsync(false);

        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find(Toggle).GetAttribute("aria-pressed")));
    }
}
