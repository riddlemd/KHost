using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>Typing the next search leaves the results on show as they are: a redraw per key would
/// re-diff every row and its action buttons while the host types.</summary>
public class MediaSearchPanelTypingTests : BunitContext
{
    private const string QueryBox = "input[data-kh-shortcut='media-search']";

    private readonly IMediaSearchService _search = Substitute.For<IMediaSearchService>();

    public MediaSearchPanelTypingTests()
    {
        this.AddKHostTestDefaults();

        _search.SearchAsync(Arg.Any<string>()).Returns(call =>
            [new MediaSearchEntity { Title = $"{call.Arg<string>()} song", Artist = "Artist", Source = "Library", SourceDisplayName = "Library", ForeignKey = call.Arg<string>() }]);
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
    public async Task TypingInTheSearchBox_DoesNotRedrawTheResults()
    {
        var panel = await RenderWithResultsForAsync("love");
        var before = panel.RenderCount;

        await panel.Find(QueryBox).KeyDownAsync(new KeyboardEventArgs { Key = "h" });
        panel.Find(QueryBox).Input("h");

        Assert.Equal(before, panel.RenderCount);
    }

    [Fact]
    public async Task Enter_AfterTyping_SearchesTheTypedText_AndShowsItsAnswer()
    {
        var panel = await RenderWithResultsForAsync("love");

        panel.Find(QueryBox).Input("hate");
        await panel.Find(QueryBox).KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        panel.WaitForAssertion(() => Assert.Contains("hate song", panel.Markup));
        Assert.DoesNotContain("love song", panel.Markup);
    }

    private async Task<IRenderedComponent<MediaSearchPanel>> RenderWithResultsForAsync(string query)
    {
        var panel = Render<MediaSearchPanel>();
        panel.Find(QueryBox).Input(query);
        await panel.Find(QueryBox).KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });
        panel.WaitForAssertion(() => Assert.Contains($"{query} song", panel.Markup));
        return panel;
    }
}
