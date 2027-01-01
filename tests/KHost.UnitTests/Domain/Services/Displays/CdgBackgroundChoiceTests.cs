using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Displays;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Displays;

/// <summary>A CD+G plays over the venue's background only on a display that draws the disc itself (the
/// local screen), and only when the venue in effect asks for it; anything else keeps the disc's own.</summary>
public class CdgBackgroundChoiceTests
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly List<IDisplayProvider> _displays = [];

    private ConnectedDisplayCdgBackground Choice()
    {
        var services = new ServiceCollection().AddSingleton(_venues);
        foreach (var display in _displays) services.AddSingleton(display);

        return new(services.BuildServiceProvider(), NullLogger<ConnectedDisplayCdgBackground>.Instance);
    }

    private void VenueSays(CdgBackground choice)
        => _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "The Bar", Settings = new() { CdgBackground = choice } });

    /// <summary>A display provider, connected or not, that draws a CD+G itself or does not.</summary>
    private void Display(bool connected, bool drawsCdg)
    {
        IDisplayProvider provider = drawsCdg
            ? Substitute.For<IDisplayProvider, IDrawsCdgGraphics>()
            : Substitute.For<IDisplayProvider>();

        provider.ConnectedDeviceId.Returns(connected ? "device-1" : null);
        provider.Devices.Returns([new DisplayDevice { Id = "device-1", Name = "Device", IsConnected = connected }]);
        if (provider is IDrawsCdgGraphics drawer) drawer.DrawsCdgGraphics.Returns(connected);

        _displays.Add(provider);
    }

    [Fact]
    public async Task ShowsVenueAsync_TheLocalScreenAndAVenueShowingItsOwn_IsTrue()
    {
        Display(connected: true, drawsCdg: true);
        VenueSays(CdgBackground.ShowVenue);

        Assert.True(await Choice().ShowsVenueAsync());
    }

    [Fact]
    public async Task ShowsVenueAsync_AVenueKeepingTheDiscs_IsFalse()
    {
        Display(connected: true, drawsCdg: true);
        VenueSays(CdgBackground.KeepDisc);

        Assert.False(await Choice().ShowsVenueAsync());
    }

    /// <summary>A receiver (Cast) or any display wanting burned-in words keeps today's encode.</summary>
    [Fact]
    public async Task ShowsVenueAsync_ADisplayThatCannotDrawTheDisc_IsFalse_AndReadsNoVenue()
    {
        Display(connected: true, drawsCdg: false);
        VenueSays(CdgBackground.ShowVenue);

        Assert.False(await Choice().ShowsVenueAsync());
        await _venues.DidNotReceive().ReadSelectedVenueAsync();
    }

    /// <summary>The screens provider stays registered beside a connected receiver: only the connected one counts.</summary>
    [Fact]
    public async Task ShowsVenueAsync_TheLocalScreenIdleBesideAConnectedReceiver_IsFalse()
    {
        Display(connected: false, drawsCdg: true);
        Display(connected: true, drawsCdg: false);
        VenueSays(CdgBackground.ShowVenue);

        Assert.False(await Choice().ShowsVenueAsync());
    }

    [Fact]
    public async Task ShowsVenueAsync_NothingConnected_IsFalse()
    {
        Display(connected: false, drawsCdg: true);
        VenueSays(CdgBackground.ShowVenue);

        Assert.False(await Choice().ShowsVenueAsync());
    }

    [Fact]
    public async Task ShowsVenueAsync_NoVenueSelected_IsFalse()
    {
        Display(connected: true, drawsCdg: true);
        _venues.ReadSelectedVenueAsync().Returns((Venue?)null);

        Assert.False(await Choice().ShowsVenueAsync());
    }

    [Fact]
    public async Task ShowsVenueAsync_AVenueThatCannotBeRead_KeepsTheDiscs()
    {
        Display(connected: true, drawsCdg: true);
        _venues.ReadSelectedVenueAsync().Returns<Task<Venue?>>(_ => throw new InvalidOperationException("database gone"));

        Assert.False(await Choice().ShowsVenueAsync());
    }

    /// <summary>The selected venue's read is the one a host's overrides are laid on; the venue's own read
    /// would miss a host's choice.</summary>
    [Fact]
    public async Task ShowsVenueAsync_ReadsTheVenueInEffect_WithTheHostsOverrides()
    {
        Display(connected: true, drawsCdg: true);
        VenueSays(CdgBackground.ShowVenue);

        await Choice().ShowsVenueAsync();

        await _venues.Received(1).ReadSelectedVenueAsync();
        await _venues.DidNotReceiveWithAnyArgs().ReadAsync(default);
    }
}
