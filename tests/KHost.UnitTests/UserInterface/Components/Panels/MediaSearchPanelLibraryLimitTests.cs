using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.MediaProviders;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>A library search shows every match up to the panel's limit, and says when it cut,
/// rather than the repository's default page of 50 with no word that there were more.</summary>
public class MediaSearchPanelLibraryLimitTests : BunitContext
{
    private const string LocalSource = nameof(LocalMediaProvider);
    private const string RowSelector = ".kh-media-search-panel__results__result";
    private const string TruncatedSelector = ".kh-media-search-panel__truncated";

    /// <summary>The repository's own rule for a page size: none asked means 50, at most 1000.</summary>
    private const int RepositoryDefaultPageSize = 50;
    private const int RepositoryMaxPageSize = 1000;

    private readonly IMediaSearchService _search = Substitute.For<IMediaSearchService>();
    private int _libraryMatches;

    public MediaSearchPanelLibraryLimitTests()
    {
        this.AddKHostTestDefaults();

        var local = Substitute.For<IMediaProvider>();
        local.SourceName.Returns(LocalSource);
        local.DisplayName.Returns("Library");
        _search.Providers.Returns([local]);

        _search.SearchAsync(Arg.Any<string>(), LocalSource, Arg.Any<int>(), Arg.Any<int>())
            .Returns(call => Page(call.ArgAt<int>(3)));

        var queue = Substitute.For<ISingerQueueService>();
        queue.Users.Returns(_ => []);

        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        Services.AddSingleton(_search);
        Services.AddSingleton(queue);
        Services.AddSingleton(performances);
        Services.AddSingleton<IControlState>(new ControlState());
        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<ICacheService>());
    }

    [Fact]
    public void ALibrarySearchWithMoreThanFiftyMatches_ShowsThemAll()
    {
        _libraryMatches = 120;

        var panel = Search();

        Assert.Equal(120, panel.FindAll(RowSelector).Count);
        Assert.Empty(panel.FindAll(TruncatedSelector));
    }

    [Fact]
    public void ALibrarySearchPastThePanelsLimit_SaysItWasCut()
    {
        _libraryMatches = 400;

        var panel = Search();

        Assert.Equal(300, panel.FindAll(RowSelector).Count);
        Assert.Contains("first 300", panel.Find(TruncatedSelector).TextContent);
    }

    private IRenderedComponent<MediaSearchPanel> Search()
    {
        var panel = Render<MediaSearchPanel>();
        panel.Find(".kh-split-btn__primary").Click();
        panel.WaitForAssertion(() => Assert.NotEmpty(panel.FindAll(RowSelector)));
        return panel;
    }

    private Task<List<MediaSearchEntity>> Page(int pageSize)
    {
        var size = pageSize < 1 ? RepositoryDefaultPageSize : Math.Min(pageSize, RepositoryMaxPageSize);

        return Task.FromResult<List<MediaSearchEntity>>([.. Enumerable.Range(0, Math.Min(size, _libraryMatches))
            .Select(i => new MediaSearchEntity
            {
                Title = $"Song {i}",
                Artist = "Artist",
                SourceDisplayName = "Library",
                Source = LocalSource,
                ForeignKey = Guid.NewGuid().ToString(),
            })]);
    }
}
