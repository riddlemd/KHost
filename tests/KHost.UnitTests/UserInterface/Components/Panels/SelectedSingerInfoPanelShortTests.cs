using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.ShortMode;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>A queued turn marked Short shows the length it will play (Beta: short mode).</summary>
public class SelectedSingerInfoPanelShortTests : BunitContext
{
    private const string PitchSelector = ".kh-selected-singer-info-panel__pitch";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IMediaService _mediaService = Substitute.For<IMediaService>();
    private readonly KHostUser _singer = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly Performance _performance;
    private readonly Media _media;
    private readonly IShortModePlans _plans = Substitute.For<IShortModePlans>();

    private static readonly ShortPlan WarPigs = new()
    {
        RulesVersion = 1,
        AudioHash = "x",
        DurationSeconds = 476,
        Intro = new ShortIntro(54.7),
        Cuts = [new ShortCut(113.81, 126.95, 0.853, 1.28), new ShortCut(194.75, 266.4, 0.774, 0)],
    };

    public SelectedSingerInfoPanelShortTests()
    {
        this.AddKHostTestDefaults(media: _mediaService);

        _performance = new Performance { Id = Guid.NewGuid(), SingerId = _singer.Id, MediaId = Guid.NewGuid() };
        _media = new Media { Id = _performance.MediaId, FilePath = "/music/song.mp4", Title = "Song", Status = MediaStatus.Ready };

        _queue.SelectedUser.Returns(_singer);
        _queue.SelectedUserId.Returns(_singer.Id);
        _performances.ReadQueuedAsync().Returns(_ => [_performance]);
        _mediaService.ReadsMany(id => id == _media.Id ? _media : null);

        var venues = Substitute.For<IVenuesService>();
        venues.ReadSelectedVenueAsync().Returns(new Venue { Id = Guid.NewGuid(), Name = "Bar" });

        Services.AddSingleton(_queue);
        Services.AddSingleton(_performances);
        Services.AddSingleton(venues);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton(Substitute.For<IMediaSearchService>());
        Services.AddSingleton(Substitute.For<IUserGroupsService>());
        Services.AddSingleton(Substitute.For<ITipsService>());

        _media.Duration = TimeSpan.FromSeconds(476);
        _performance.Short = true;
        _plans.TimelineFor(Arg.Is<Performance>(p => p.Short && p.MediaId == _media.Id)).Returns(WarPigs.Timeline());
        _plans.Read(_media.Id).Returns(WarPigs);
        Services.AddSingleton(_plans);
    }

    [Fact]
    public void AShortTurn_ShowsItsShortLengthWithScissors()
    {
        var duration = Render<SelectedSingerInfoPanel>().Find(".kh-selected-singer-info-panel__duration");

        Assert.Equal("05:36", duration.TextContent.Trim());
        Assert.NotNull(duration.QuerySelector(".bi-scissors"));
        Assert.Equal("Short version: 07:56 in full", duration.QuerySelector(".kh-selected-singer-info-panel__duration-short")!.GetAttribute("title"));
    }

    /// <summary>The Duration column already says it: no second mark beside the title.</summary>
    [Fact]
    public void AShortTurn_HasNoMarkBesideTheTitle()
        => Assert.Empty(Render<SelectedSingerInfoPanel>().FindAll(".kh-selected-singer-info-panel__short"));

    [Fact]
    public void ATurnInFull_ShowsItsFullLengthUnmarked()
    {
        _performance.Short = false;

        var panel = Render<SelectedSingerInfoPanel>();

        Assert.Equal("07:56", panel.Find(".kh-selected-singer-info-panel__duration").TextContent.Trim());
        Assert.Empty(panel.FindAll(".kh-selected-singer-info-panel__short"));
        Assert.Empty(panel.FindAll(".kh-selected-singer-info-panel__duration .bi-scissors"));
    }
}
