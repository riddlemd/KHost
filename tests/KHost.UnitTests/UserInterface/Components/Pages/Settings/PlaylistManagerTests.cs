using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>The page both AdsManagerPage and BreakMusicManagerPage wrap. Purpose-agnostic here;
/// the "In use" badge and the trigger column are what those two pages differ on.</summary>
public class PlaylistManagerTests : BunitContext
{
    private const string BadgeSelector = ".kh-badge--secondary";
    private const string TriggerHeaderSelector = "thead th:nth-child(4)";
    private const string DeleteSelector = ".kh-table__cell--actions button:last-child";
    private const string EditSelector = ".kh-table__cell--actions button:first-child";

    private readonly IMediaPoolService _pools = Substitute.For<IMediaPoolService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly IFlashService _flash = Substitute.For<IFlashService>();

    private readonly Guid _venueId = Guid.NewGuid();

    public PlaylistManagerTests()
    {
        this.AddKHostTestDefaults(broker: _broker, dialogs: _dialogs, flash: _flash);

        Services.AddSingleton(_pools);
        Services.AddSingleton(_venues);

        // The page always renders its EditPlaylistDialog, closed or not, which resolves app settings too.
        Services.AddSingleton(Substitute.For<IAppSettingsService>());
    }

    private MediaPool Pool(string name, Guid id) => new()
    {
        Id = id,
        Name = name,
        Purpose = PoolPurpose.Ads,
        Entries = [],
    };

    private void WithVenue(Guid? adPoolId)
        => _venues.ReadSelectedVenueAsync().Returns(new Venue
        {
            Id = _venueId,
            Name = "The Room",
            Settings = new Venue.VenueSettings { AdPoolId = adPoolId },
        });

    private IRenderedComponent<PlaylistManager> RenderAds()
        => Render<PlaylistManager>(parameters => parameters
            .Add(p => p.Purpose, PoolPurpose.Ads)
            .Add(p => p.Title, "Ads Manager")
            .Add(p => p.Icon, "megaphone")
            .Add(p => p.EmptyText, "No ad playlists yet.")
            .Add(p => p.DeleteWarning, "Any venue using it stops running ads.")
            .Add(p => p.ShowTrigger, true)
            .Add(p => p.ActivePoolOf, (Func<Venue.VenueSettings, Guid?>)(s => s.AdPoolId)));

    [Fact]
    public void ActivePool_ShowsTheInUseBadge()
    {
        var poolId = Guid.NewGuid();
        WithVenue(poolId);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("House Specials", poolId) });

        var cut = RenderAds();

        Assert.Single(cut.FindAll(BadgeSelector));
    }

    [Fact]
    public void NoActivePool_ShowsNoInUseBadge()
    {
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("House Specials", Guid.NewGuid()) });

        var cut = RenderAds();

        Assert.Empty(cut.FindAll(BadgeSelector));
    }

    /// <summary>The bug W7 fixes: the badge used to read whatever the venue was on first render and
    /// never again, so editing the venue elsewhere left it pointing at the wrong pool.</summary>
    [Fact]
    public async Task VenuesChanged_RefreshesTheActivePool()
    {
        var firstPool = Guid.NewGuid();
        var secondPool = Guid.NewGuid();
        WithVenue(firstPool);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("First", firstPool), Pool("Second", secondPool) });

        var cut = RenderAds();
        Assert.Contains("First", cut.Find(BadgeSelector).ParentElement!.TextContent);

        WithVenue(secondPool);
        await _broker.PublishAsync(new VenuesChanged());

        cut.WaitForAssertion(() => Assert.Contains("Second", cut.Find(BadgeSelector).ParentElement!.TextContent));
    }

    [Fact]
    public async Task SelectedVenueChanged_RefreshesTheActivePool()
    {
        var poolId = Guid.NewGuid();
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, Arg.Any<Guid?>())
            .Returns(new List<MediaPool> { Pool("Only Playlist", poolId) });

        var cut = RenderAds();
        Assert.Empty(cut.FindAll(BadgeSelector));

        WithVenue(poolId);
        await _broker.PublishAsync(new SelectedVenueChanged());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(BadgeSelector)));
    }

    [Fact]
    public void ShowTriggerTrue_RendersTheTriggerColumn()
    {
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("House Specials", Guid.NewGuid()) });

        var cut = RenderAds();

        Assert.Contains("They play", cut.Find("thead").TextContent);
    }

    [Fact]
    public void ShowTriggerFalse_OmitsTheTriggerColumn()
    {
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.BreakMusic, _venueId)
            .Returns(new List<MediaPool> { Pool("Lounge Mix", Guid.NewGuid()) });

        var cut = Render<PlaylistManager>(parameters => parameters
            .Add(p => p.Purpose, PoolPurpose.BreakMusic)
            .Add(p => p.Title, "Break Music Playlists")
            .Add(p => p.Icon, "music-note-beamed")
            .Add(p => p.EmptyText, "No break music playlists yet.")
            .Add(p => p.DeleteWarning, "Any venue using it falls back to silence.")
            .Add(p => p.ShowTrigger, false)
            .Add(p => p.ActivePoolOf, (Func<Venue.VenueSettings, Guid?>)(s => s.BreakMusicPoolId)));

        Assert.DoesNotContain("They play", cut.Find("thead").TextContent);
    }

    [Fact]
    public void ClickingDelete_AsksBeforeDeleting()
    {
        var poolId = Guid.NewGuid();
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("House Specials", poolId) });

        var cut = RenderAds();
        cut.Find(DeleteSelector).Click();

        _dialogs.Received(1).ShowConfirmationAsync(
            Arg.Is<string>(m => m.Contains("House Specials") && m.Contains("stops running ads")),
            Arg.Any<Func<Task>>(),
            "Delete Playlist",
            "Delete",
            Arg.Any<Action?>(),
            Arg.Any<Action?>());

        _pools.DidNotReceive().DeleteAsync(Arg.Any<Guid>());
    }

    /// <summary>The entries would let the playlist reach itself: the host fixes them in the dialog
    /// rather than losing them.</summary>
    [Fact]
    public async Task ARefusedEntryList_KeepsTheDialogOpen()
    {
        var poolId = Guid.NewGuid();
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("House Specials", poolId) });
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, null).Returns(new List<MediaPool>());
        _pools.ReadAsync(poolId).Returns(Pool("House Specials", poolId));
        _pools.ReplaceEntriesAsync(poolId, Arg.Any<IReadOnlyList<MediaPoolEntry>>()).Returns(false);

        var cut = RenderAds();
        cut.Find(EditSelector).Click();
        await cut.FindAll(".kh-playlist-dialog .kh-button--primary").Last().ClickAsync(new());

        _flash.Received(1).Show(Arg.Any<string>(), FlashType.Warning);
        Assert.NotEmpty(cut.FindAll(".kh-playlist-dialog"));
    }

    [Fact]
    public async Task ConfirmingDelete_DeletesThePool()
    {
        var poolId = Guid.NewGuid();
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("House Specials", poolId) });

        Func<Task>? onConfirm = null;
        _dialogs.ShowConfirmationAsync(
                Arg.Any<string>(), Arg.Do<Func<Task>>(f => onConfirm = f),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);

        var cut = RenderAds();
        cut.Find(DeleteSelector).Click();

        await cut.InvokeAsync(() => onConfirm!());

        await _pools.Received(1).DeleteAsync(poolId);
    }

    /// <summary>A playlist another playlist contains can't go; the store says so with a
    /// KHostException, which reached the error boundary and its dialog. It is the host's to act on
    /// (take it out of the other playlist first), so it is said as a warning, as sibling pages do.</summary>
    [Fact]
    public async Task ConfirmingDelete_RefusedByTheStore_SaysWhyAsAWarning()
    {
        var poolId = Guid.NewGuid();
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("Drinks", poolId) });
        _pools.DeleteAsync(poolId).Returns(Task.FromException<bool>(new KHost.Abstractions.Exceptions.KHostException(
            "Drinks is inside another playlist (All), so it can't be deleted.", "", "KH-POOL-IN-USE")));

        Func<Task>? onConfirm = null;
        _dialogs.ShowConfirmationAsync(
                Arg.Any<string>(), Arg.Do<Func<Task>>(f => onConfirm = f),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);

        var cut = RenderAds();
        await cut.InvokeAsync(() => cut.Find(DeleteSelector).Click());

        var thrown = await Record.ExceptionAsync(() => cut.InvokeAsync(() => onConfirm!()));

        Assert.Null(thrown);
        _flash.Received(1).Show("Drinks is inside another playlist (All), so it can't be deleted.", FlashType.Warning);
        await _dialogs.DidNotReceive().ShowErrorAsync(Arg.Any<KHost.Abstractions.Exceptions.KHostException>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>());
        Assert.Single(cut.FindAll("tbody tr"));
    }

    /// <summary>The store's refusal (MediaPoolRepository, KH-PLAYLIST-IN-USE) says what to do in its
    /// second half; the flash cut it off and left the host knowing only that it failed.</summary>
    [Fact]
    public async Task ConfirmingDelete_RefusedBecauseAnotherPlaylistHoldsIt_SaysTheWholeMessage()
    {
        var poolId = Guid.NewGuid();
        WithVenue(null);
        _pools.ReadAllWithEntriesAsync(PoolPurpose.Ads, _venueId)
            .Returns(new List<MediaPool> { Pool("Drinks", poolId) });
        _pools.DeleteAsync(poolId).Returns(Task.FromException<bool>(new KHost.Abstractions.Exceptions.KHostException(
            "“Drinks” is inside the playlist “All”, so it was not deleted.",
            "Take it out of “All” first.",
            "KH-PLAYLIST-IN-USE")));

        Func<Task>? onConfirm = null;
        _dialogs.ShowConfirmationAsync(
                Arg.Any<string>(), Arg.Do<Func<Task>>(f => onConfirm = f),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);

        var cut = RenderAds();
        await cut.InvokeAsync(() => cut.Find(DeleteSelector).Click());
        await cut.InvokeAsync(() => onConfirm!());

        _flash.Received(1).Show(
            "“Drinks” is inside the playlist “All”, so it was not deleted. Take it out of “All” first.",
            FlashType.Warning);
    }
}
