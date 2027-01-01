using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Endpoints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The Preview panel under the singer queue: the room's screen drawn again for the host, in a
/// card titled Preview, shown only while the selected venue has it on.</summary>
public class PreviewPanelTests : BunitContext
{
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private Venue? _stored = new() { Name = "Bar 21" };

    public PreviewPanelTests()
    {
        this.AddKHostTestDefaults(broker: _broker);
        JSInterop.Mode = JSRuntimeMode.Loose;

        _venues.ReadSelectedVenueAsync().Returns(_ => _stored is null
            ? null
            : new Venue { Id = _stored.Id, Name = _stored.Name, Settings = _stored.Settings.Clone() });
        Services.AddSingleton(_venues);
    }

    [Fact]
    public void TheVenueHasItOn_ACardTitledPreviewHoldsTheSquare()
    {
        // Given a venue with the panel on
        _stored!.Settings.ShowPreviewPanel = true;

        // When the panel renders
        var cut = Render<PreviewPanel>();

        // Then a card titled Preview frames the host display
        Assert.Equal("Preview", cut.Find(".kh-preview-panel .kh-card__title").TextContent);
        Assert.NotNull(cut.Find(".kh-preview-panel .kh-host-display iframe.kh-host-display__frame"));
    }

    // Off must not draw the screen a second time: no frame, so no page loads.
    [Fact]
    public void TheVenueHasItOff_NothingRenders()
    {
        // Given a venue with the panel off
        _stored!.Settings.ShowPreviewPanel = false;

        // When the panel renders
        var cut = Render<PreviewPanel>();

        // Then there is no card and no frame
        Assert.Empty(cut.FindAll(".kh-preview-panel"));
        Assert.Empty(cut.FindAll("iframe"));
    }

    [Fact]
    public void NoVenueSelected_ItShows()
    {
        // Given no venue selected yet
        _stored = null;

        // When the panel renders
        var cut = Render<PreviewPanel>();

        // Then it shows, as the setting's default does
        Assert.Single(cut.FindAll(".kh-preview-panel"));
    }

    [Fact]
    public void AVenueTurnedOff_ThePanelGoes()
    {
        // Given the panel showing
        var cut = Render<PreviewPanel>();
        Assert.Single(cut.FindAll(".kh-preview-panel"));

        // When the venue is saved with it off (a save announces the venue again)
        _stored!.Settings.ShowPreviewPanel = false;
        _broker.Announce(new SelectedVenueChanged());

        // Then the panel and its frame are gone
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("iframe")));
    }

    // The console's app:// scheme answers unknown paths with the console, so the page is framed from
    // the host's own web address, as Edit Venue's preview is.
    [Fact]
    public void TheSquare_FramesTheHostDisplayPageOnTheHostsAddress()
    {
        // Given the host's web address
        var options = Substitute.For<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>();
        options.CurrentValue.Returns(new HlsMediaStreamService.ServiceOptions { BaseAddress = "http://localhost:5251/" });
        Services.AddSingleton(options);

        // When the square renders
        var cut = Render<HostLyricsDisplay>();

        // Then its frame loads the host display page from there
        Assert.Equal("http://localhost:5251" + HostDisplayEndpoints.Path, cut.Find("iframe.kh-host-display__frame").GetAttribute("src"));
    }

    // The console adds its own word on whether the square can be seen, and lets go when the panel goes.
    [Fact]
    public async Task TheSquare_IsWatchedWhileItIsThere()
    {
        // Given the frame script
        JSInterop.Mode = JSRuntimeMode.Strict;
        var module = JSInterop.SetupModule(HostLyricsDisplay.Module);
        module.SetupVoid("attach", _ => true).SetVoidResult();
        module.SetupVoid("detach", _ => true).SetVoidResult();

        // When the square renders, then goes
        Render<HostLyricsDisplay>();
        Assert.Single(module.Invocations, i => i.Identifier == "attach");
        await DisposeComponentsAsync();

        // Then it was watched and let go once each
        Assert.Single(module.Invocations, i => i.Identifier == "detach");
    }
}
