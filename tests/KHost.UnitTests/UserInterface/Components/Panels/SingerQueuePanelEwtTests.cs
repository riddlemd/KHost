using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>A singer's estimated wait is the length of the next song of everyone above them.</summary>
public class SingerQueuePanelEwtTests : BunitContext
{
    private const string InfoSelector = ".kh-singer-queue-panel__singer-queue__singer__info";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IMediaService _media;
    private readonly Dictionary<Guid, Media> _songs = [];
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _bob = new() { Id = Guid.NewGuid(), Name = "Bob" };
    private readonly KHostUser _cat = new() { Id = Guid.NewGuid(), Name = "Cat" };
    private readonly KHostTestServices _defaults;

    /// <summary>The selected venue (or tonight's host over it); none until a test picks one.</summary>
    private Venue? _venue;

    public SingerQueuePanelEwtTests()
    {
        _defaults = this.AddKHostTestDefaults();
        _media = _defaults.Media;
        _media.ReadsMany(id => _songs.GetValueOrDefault(id));

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        venues.ReadSelectedVenueAsync().Returns(_ => _venue);

        _queue.Users.Returns(_ => [_ann, _bob, _cat]);

        Services.AddSingleton(_queue);
        Services.AddSingleton(venues);
        Services.AddSingleton(_performances);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
    }

    [Fact]
    public void EachSinger_WaitsForTheNextSongOfEveryoneAboveThem()
    {
        var annFirst = Turn(_ann, TimeSpan.FromMinutes(3));
        var annSecond = Turn(_ann, TimeSpan.FromMinutes(10));
        var bobFirst = Turn(_bob, TimeSpan.FromSeconds(245));
        var catFirst = Turn(_cat, TimeSpan.FromMinutes(5));
        _performances.ReadQueuedAsync().Returns([annFirst, bobFirst, annSecond, catFirst]);

        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() =>
        {
            var rows = panel.FindAll(InfoSelector);
            Assert.Null(rows[0].QuerySelector(".kh-singer-queue-panel__stat--wait"));
            Assert.Equal("Estimated wait: 03:00", rows[1].QuerySelector(".kh-singer-queue-panel__stat--wait")?.GetAttribute("title"));
            // Ann's second song is not her next one; Bob's 4:05 is.
            Assert.Equal("Estimated wait: 07:05", rows[2].QuerySelector(".kh-singer-queue-panel__stat--wait")?.GetAttribute("title"));
        });
    }

    [Fact]
    public void TheWait_IsRoundedUpAsTheVenueSays_WithTheExactFigureInTheHoverText()
    {
        _venue = new Venue { Name = "Bar 21", Settings = { EstimatedWaitRounding = EstimatedWaitRounding.FiveMinutes } };

        var annFirst = Turn(_ann, TimeSpan.FromSeconds(245));
        _performances.ReadQueuedAsync().Returns([annFirst]);

        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() =>
        {
            var wait = panel.FindAll(InfoSelector)[1].QuerySelector(".kh-singer-queue-panel__stat--wait");
            Assert.Equal("5 min", wait?.TextContent.Trim());
            Assert.Equal("Estimated wait: 5 min (04:05)", wait?.GetAttribute("title"));
        });
    }

    /// <summary>Another venue or host picked, or the venue saved: the queue shows its rounding
    /// from then on, without a reload.</summary>
    [Fact]
    public void TheVenuesRounding_IsFollowedWhenTheVenueChanges()
    {
        _venue = new Venue { Name = "Bar 21" };
        var annFirst = Turn(_ann, TimeSpan.FromSeconds(245));
        _performances.ReadQueuedAsync().Returns([annFirst]);
        var panel = Render<SingerQueuePanel>();
        panel.WaitForAssertion(() => Assert.Equal("04:05", Wait(panel, 1)));

        _venue = new Venue { Name = "Club", Settings = { EstimatedWaitRounding = EstimatedWaitRounding.TenMinutes } };
        _defaults.Broker.Announce(new SelectedVenueChanged());

        panel.WaitForAssertion(() => Assert.Equal("10 min", Wait(panel, 1)));
    }

    /// <summary>No venue: the estimate to the second, as before the move.</summary>
    [Fact]
    public void NoVenue_ShowsTheWaitUnrounded()
    {
        var annFirst = Turn(_ann, TimeSpan.FromSeconds(245));
        _performances.ReadQueuedAsync().Returns([annFirst]);

        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() => Assert.Equal("04:05", Wait(panel, 1)));
    }

    private static string? Wait(IRenderedComponent<SingerQueuePanel> panel, int row)
        => panel.FindAll(InfoSelector)[row].QuerySelector(".kh-singer-queue-panel__stat--wait")?.TextContent.Trim();

    [Fact]
    public void EachSingerAhead_AddsTheChangeover_ButNotOneWithNothingQueued()
    {
        _venue = new Venue { Name = "Bar 21", Settings = { EstimatedWaitGapSeconds = 120 } };

        // Ann has nothing queued: she is passed over, so she adds neither a song nor a changeover.
        var bobFirst = Turn(_bob, TimeSpan.FromMinutes(3));
        _performances.ReadQueuedAsync().Returns([bobFirst]);
        _queue.Users.Returns(_ => [_ann, _bob, _cat]);

        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() =>
        {
            var rows = panel.FindAll(InfoSelector);
            Assert.Null(rows[1].QuerySelector(".kh-singer-queue-panel__stat--wait"));
            Assert.Equal("Estimated wait: 05:00", rows[2].QuerySelector(".kh-singer-queue-panel__stat--wait")?.GetAttribute("title"));
        });
    }

    /// <summary>A hand-edited changeover counts as the nearest choice, as App Settings read it.</summary>
    [Theory]
    [InlineData(100, "05:35")]
    [InlineData(999, "09:05")]
    [InlineData(-30, "04:05")]
    public void AChangeoverThatIsNoChoice_CountsAsTheNearestOne(int saved, string expected)
    {
        _venue = new Venue { Name = "Bar 21", Settings = { EstimatedWaitGapSeconds = saved } };
        var annFirst = Turn(_ann, TimeSpan.FromSeconds(245));
        _performances.ReadQueuedAsync().Returns([annFirst]);

        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() => Assert.Equal(expected, Wait(panel, 1)));
    }

    /// <summary>Another venue or host picked, or the venue saved: its changeover counts from then on.</summary>
    [Fact]
    public void TheVenuesChangeover_IsFollowedWhenTheVenueChanges()
    {
        _venue = new Venue { Name = "Bar 21" };
        var annFirst = Turn(_ann, TimeSpan.FromSeconds(245));
        _performances.ReadQueuedAsync().Returns([annFirst]);
        var panel = Render<SingerQueuePanel>();
        panel.WaitForAssertion(() => Assert.Equal("04:05", Wait(panel, 1)));

        _venue = new Venue { Name = "Club", Settings = { EstimatedWaitGapSeconds = 30 } };
        _defaults.Broker.Announce(new SelectedVenueChanged());

        panel.WaitForAssertion(() => Assert.Equal("04:35", Wait(panel, 1)));
    }

    [Fact]
    public void TheChangeover_IsAddedBeforeTheRounding()
    {
        _venue = new Venue { Name = "Bar 21", Settings = { EstimatedWaitGapSeconds = 60, EstimatedWaitRounding = EstimatedWaitRounding.FiveMinutes } };

        // 4:05 of song and a minute's changeover is 5:05: past 5, so it reads 10.
        var annFirst = Turn(_ann, TimeSpan.FromSeconds(245));
        _performances.ReadQueuedAsync().Returns([annFirst]);

        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() =>
            Assert.Equal("10 min", panel.FindAll(InfoSelector)[1].QuerySelector(".kh-singer-queue-panel__stat--wait")?.TextContent.Trim()));
    }

    /// <summary>A turn marked Short holds the room for its short length (Beta: short mode).</summary>
    [Fact]
    public void AShortTurn_CountsItsShortLength()
    {
        var annFirst = Turn(_ann, TimeSpan.FromSeconds(100));
        annFirst.Short = true;
        _performances.ReadQueuedAsync().Returns([annFirst]);

        var plans = Substitute.For<KHost.Domain.Services.ShortMode.IShortModePlans>();
        plans.TimelineFor(annFirst).Returns(new KHost.Domain.Services.ShortMode.ShortPlan
        {
            RulesVersion = 1, AudioHash = "x", DurationSeconds = 100,
            Cuts = [new KHost.Domain.Services.ShortMode.ShortCut(30, 70, 0.9, 0)],
        }.Timeline());
        Services.AddSingleton(plans);

        var panel = Render<SingerQueuePanel>();

        panel.WaitForAssertion(() => Assert.Equal("Estimated wait: 01:00",
            panel.FindAll(InfoSelector)[1].QuerySelector(".kh-singer-queue-panel__stat--wait")?.GetAttribute("title")));
    }

    private Performance Turn(KHostUser singer, TimeSpan length)
    {
        var media = new Media { Id = Guid.NewGuid(), Title = "Song", FilePath = "/media/song.mp4", Duration = length };
        _media.ReadAsync(media.Id).Returns(media);
        _songs[media.Id] = media;
        return new Performance { Id = Guid.NewGuid(), SingerId = singer.Id, MediaId = media.Id };
    }
}
