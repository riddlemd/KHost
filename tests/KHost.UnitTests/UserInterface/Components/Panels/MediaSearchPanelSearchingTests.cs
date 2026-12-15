using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Catches a Cancel button wired to nothing during a search that runs for tens of seconds.</summary>
public class MediaSearchPanelSearchingTests : BunitContext
{
    private const string SearchingSelector = ".kh-media-search-panel__searching";

    private readonly IMediaSearchService _search = Substitute.For<IMediaSearchService>();

    /// <summary>One per search, in order, so a test can land an earlier one after a later one.</summary>
    private readonly List<TaskCompletionSource<List<MediaSearchEntity>>> _pendingSearches = [];

    private TaskCompletionSource<List<MediaSearchEntity>> _pending => _pendingSearches[0];

    public MediaSearchPanelSearchingTests()
    {
        this.AddKHostTestDefaults();

        // Never completes unless a test says so, which is what a slow provider looks like.
        _search.SearchAsync(Arg.Any<string>()).Returns(_ =>
        {
            var source = new TaskCompletionSource<List<MediaSearchEntity>>();
            _pendingSearches.Add(source);
            return source.Task;
        });

        _search.Providers.Returns([]);

        var queue = Substitute.For<ISingerQueueService>();
        queue.Users.Returns(_ => []);

        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);

        Services.AddSingleton(_search);
        Services.AddSingleton(queue);
        Services.AddSingleton(performances);
        Services.AddSingleton<IControlState>(new ControlState());

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());
        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<ICacheService>());
    }

    [Fact]
    public void AWaitingSearch_SaysSoWhereTheResultsWillBe()
    {
        var panel = Render<MediaSearchPanel>();

        panel.Find(".kh-split-button, button").Click();

        // Not merely a greyed-out button: the message and the way out belong where the host is
        // already looking.
        Assert.NotNull(panel.Find(SearchingSelector));
        Assert.Contains("Searching", panel.Find(SearchingSelector).TextContent);
    }

    [Fact]
    public void Cancelling_GivesThePanelBack_WithoutWaitingForTheProvider()
    {
        var panel = Render<MediaSearchPanel>();
        panel.Find(".kh-split-button, button").Click();

        panel.Find($"{SearchingSelector} button").Click();

        // The provider's task is still pending on purpose. Cancelling must not depend on it.
        Assert.False(_pending.Task.IsCompleted);
        Assert.Empty(panel.FindAll(SearchingSelector));
    }

    [Fact]
    public void AProviderThatFinishesAfterCancelling_DoesNotPutResultsBack()
    {
        var panel = Render<MediaSearchPanel>();
        panel.Find(".kh-split-button, button").Click();
        panel.Find($"{SearchingSelector} button").Click();

        // The abandoned search returning late must not repaint a panel the host has moved on from.
        _pending.SetResult([new MediaSearchEntity
        {
            SourceDisplayName = "Library",
            Source = "Local",
            ForeignKey = Guid.NewGuid().ToString(),
            Title = "Too late",
        }]);

        panel.WaitForAssertion(() => Assert.Empty(panel.FindAll(SearchingSelector)));
        Assert.DoesNotContain("Too late", panel.Markup);
    }

    /// <summary>The second click of a double-click lands before the button redraws disabled.</summary>
    [Fact]
    public async Task DoubleClickingSearch_RunsOneSearch()
    {
        var panel = Render<MediaSearchPanel>();
        var button = panel.Find(".kh-split-button, button");

        var first = button.ClickAsync(new());
        var second = button.ClickAsync(new());
        foreach (var search in _pendingSearches.ToList())
            search.TrySetResult([]);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        await _search.Received(1).SearchAsync(Arg.Any<string>());
    }

    /// <summary>A sign-in finishing repeats the last search over one the host started meanwhile.
    /// The search it replaced had already answered, its ending still queued behind the sign-in; that
    /// ending must not take the wait message from the search now running.</summary>
    [Fact]
    public async Task ASupersededSearchEnding_LeavesTheNewOnesWaitUp()
    {
        var signedIn = new TaskCompletionSource();
        var signIn = new MediaProviderAction
        {
            DisplayName = "Sign in",
            Icon = "plus-lg",
            PerformAsync = _ => signedIn.Task,
            RefreshesResults = true,
        };
        var panel = Render<MediaSearchPanel>();
        panel.Find(".kh-split-button, button").Click();
        _pendingSearches[0].SetResult([new MediaSearchEntity
        {
            SourceDisplayName = "Provider",
            Source = "Remote",
            ForeignKey = Guid.NewGuid().ToString(),
            Title = "Sign in to search",
            SupportedActions = [signIn],
        }]);
        panel.WaitForElement(".kh-table__cell--actions button");

        var signingIn = panel.Find(".kh-table__cell--actions button").ClickAsync(new());
        var replaced = panel.Find(".kh-split-button, button").ClickAsync(new());
        await panel.InvokeAsync(() =>
        {
            // The provider answers on its own thread while the panel is busy, so the search's
            // ending is queued, not run, when the sign-in finishes and supersedes it.
            var provider = new Thread(() => _pendingSearches[1].SetResult([]));
            provider.Start();
            provider.Join();
            signedIn.SetResult();
        });
        await replaced.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, _pendingSearches.Count);
        Assert.NotEmpty(panel.FindAll(SearchingSelector));

        // The search that replaced it still clears the wait when it answers.
        _pendingSearches[2].SetResult([]);
        await signingIn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(panel.FindAll(SearchingSelector));
    }
}
