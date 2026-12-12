using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.MediaProviders;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The venue's "Default search mode" (TODO 67; tonight's host's when they keep one): a fixed
/// mode, or "Remember" reading and writing a per-machine cache entry.</summary>
public class MediaSearchPanelDefaultSearchModeTests : BunitContext
{
    private const string PrimarySelector = ".kh-split-btn__primary";
    private const string ToggleSelector = ".kh-split-btn__toggle";
    private const string MenuSelector = ".kh-split-btn__menu button";

    private const string LocalSource = nameof(LocalMediaProvider);
    private const string ExampleSource = "ExampleMediaProvider";
    private const string CacheKey = "search-mode-last-used";

    private readonly IMediaSearchService _search = Substitute.For<IMediaSearchService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly KHostTestServices _defaults;

    /// <summary>The selected venue (or tonight's host over it); a test sets its mode.</summary>
    private Venue? _venue = new() { Name = "Bar 21" };
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private readonly ControlState _controlState = new();

    public MediaSearchPanelDefaultSearchModeTests()
    {
        _defaults = this.AddKHostTestDefaults();
        _venues.ReadSelectedVenueAsync().Returns(_ => _venue);

        var local = Substitute.For<IMediaProvider>();
        local.SourceName.Returns(LocalSource);
        local.DisplayName.Returns("Local");

        var example = Substitute.For<IMediaProvider>();
        example.SourceName.Returns(ExampleSource);
        example.DisplayName.Returns("Example");

        _search.Providers.Returns([local, example]);
        _search.SearchAsync(Arg.Any<string>()).Returns([]);
        _search.SearchAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>()).Returns([]);

        var queue = Substitute.For<ISingerQueueService>();
        queue.Users.Returns(_ => []);

        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);

        Services.AddSingleton(_search);
        Services.AddSingleton(queue);
        Services.AddSingleton(performances);
        Services.AddSingleton<IControlState>(_controlState);
        Services.AddSingleton(_venues);
        Services.AddSingleton(_cache);
    }

    [Fact]
    public void FixedDefault_StartsThePanelInTheConfiguredMode()
    {
        _venue!.Settings.DefaultSearchMode = ExampleSource;

        var panel = Render<MediaSearchPanel>();

        Assert.Equal("Example", panel.Find(PrimarySelector).TextContent.Trim());
    }

    /// <summary>A plugin that was uninstalled since the mode was configured must not leave a dead
    /// button; the panel's own Local fallback already covers this.</summary>
    [Fact]
    public void FixedDefault_NamingAProviderNoLongerLoaded_FallsBackToLocal()
    {
        _venue!.Settings.DefaultSearchMode = "AnUninstalledPlugin";

        var panel = Render<MediaSearchPanel>();

        Assert.Equal("Local", panel.Find(PrimarySelector).TextContent.Trim());

        panel.Find(PrimarySelector).Click();

        _search.Received(1).SearchAsync(Arg.Any<string>(), LocalSource, Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void Remember_WithNothingCachedYet_StartsInLocal()
    {
        _venue!.Settings.DefaultSearchMode = SearchModes.Remember;
        _cache.LoadAsync<string>(CacheKey).Returns((string?)null);

        var panel = Render<MediaSearchPanel>();

        Assert.Equal("Local", panel.Find(PrimarySelector).TextContent.Trim());
    }

    [Fact]
    public void Remember_WithAPreviousPickCached_StartsThere()
    {
        _venue!.Settings.DefaultSearchMode = SearchModes.Remember;
        _cache.LoadAsync<string>(CacheKey).Returns(ExampleSource);

        var panel = Render<MediaSearchPanel>();

        Assert.Equal("Example", panel.Find(PrimarySelector).TextContent.Trim());
    }

    [Fact]
    public void Remember_PickingAMode_SavesItToTheCache()
    {
        _venue!.Settings.DefaultSearchMode = SearchModes.Remember;
        _cache.LoadAsync<string>(CacheKey).Returns((string?)null);

        var panel = Render<MediaSearchPanel>();
        panel.Find(ToggleSelector).Click();
        panel.Find(MenuSelector).Click();

        _cache.Received(1).SaveAsync(CacheKey, ExampleSource);
    }

    /// <summary>The whole point of "Remember": the next render starts where the last pick left off.
    /// The cache is the one thing a restart does not clear, unlike <see cref="IControlState"/>.</summary>
    [Fact]
    public void Remember_APickSaved_IsWhatTheNextRenderStartsIn()
    {
        _venue!.Settings.DefaultSearchMode = SearchModes.Remember;
        _cache.LoadAsync<string>(CacheKey).Returns((string?)null);

        var first = Render<MediaSearchPanel>();
        first.Find(ToggleSelector).Click();
        first.Find(MenuSelector).Click();

        _cache.Received(1).SaveAsync(CacheKey, ExampleSource);

        // What a fresh circuit's ControlState starts as; the save above is what it reads back.
        _controlState.MediaSearchSource = null;
        _cache.LoadAsync<string>(CacheKey).Returns(ExampleSource);

        var rebuilt = Render<MediaSearchPanel>();

        Assert.Equal("Example", rebuilt.Find(PrimarySelector).TextContent.Trim());
    }

    /// <summary>With a fixed default, a pick is for this session only — never written to the cache.</summary>
    [Fact]
    public void FixedDefault_PickingAMode_DoesNotWriteTheCache()
    {
        _venue!.Settings.DefaultSearchMode = LocalSource;

        var panel = Render<MediaSearchPanel>();
        panel.Find(ToggleSelector).Click();
        panel.Find(MenuSelector).Click();

        _cache.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    /// <summary>No venue, or one that never chose: Local, as before the move.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoChoice_StartsInLocal(bool venueSelected)
    {
        _venue = venueSelected ? new Venue { Name = "Bar 21" } : null;

        var panel = Render<MediaSearchPanel>();

        Assert.Equal("Local", panel.Find(PrimarySelector).TextContent.Trim());
    }

    /// <summary>A venue or host picked since the panel opened decides whether a pick is remembered.</summary>
    [Fact]
    public void AVenueNowOnRemember_PickingAMode_SavesItToTheCache()
    {
        var panel = Render<MediaSearchPanel>();
        var readsBefore = VenueReads();

        _venue = new Venue { Name = "Club", Settings = { DefaultSearchMode = SearchModes.Remember } };
        _defaults.Broker.Announce(new SelectedVenueChanged());
        panel.WaitForAssertion(() => Assert.True(VenueReads() > readsBefore));

        panel.Find(ToggleSelector).Click();
        panel.Find(MenuSelector).Click();

        _cache.Received(1).SaveAsync(CacheKey, ExampleSource);
    }

    private int VenueReads() => _venues.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IVenuesService.ReadSelectedVenueAsync));
}
