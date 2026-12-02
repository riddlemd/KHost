using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Panels;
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

    public SingerQueuePanelEwtTests()
    {
        _media = this.AddKHostTestDefaults().Media;
        _media.ReadsMany(id => _songs.GetValueOrDefault(id));

        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<Venue>());
        venues.ReadSelectedVenueAsync().Returns((Venue?)null);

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

    private Performance Turn(KHostUser singer, TimeSpan length)
    {
        var media = new Media { Id = Guid.NewGuid(), Title = "Song", FilePath = "/media/song.mp4", Duration = length };
        _media.ReadAsync(media.Id).Returns(media);
        _songs[media.Id] = media;
        return new Performance { Id = Guid.NewGuid(), SingerId = singer.Id, MediaId = media.Id };
    }
}
