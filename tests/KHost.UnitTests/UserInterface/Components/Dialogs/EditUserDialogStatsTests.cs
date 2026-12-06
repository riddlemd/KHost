using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Edit User's recent songs: newest first as the history reads them, and a song since
/// removed from the library still listed, saying so.</summary>
public class EditUserDialogStatsTests : BunitContext
{
    private readonly IMediaService _media;
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly KHostUser _ada = new() { Id = Guid.NewGuid(), Name = "Ada" };
    private readonly Media _jolene = new() { Id = Guid.NewGuid(), FilePath = "/music/jolene.mp3", Title = "Jolene", Artist = "Dolly Parton" };
    private readonly Media _wonderwall = new() { Id = Guid.NewGuid(), FilePath = "/music/wonderwall.mp3", Title = "Wonderwall", Artist = "Oasis" };
    private readonly Dictionary<Guid, Media> _rows = [];

    public EditUserDialogStatsTests()
    {
        var services = this.AddKHostTestDefaults();
        _media = services.Media;
        services.Users.ReadAsync(_ada.Id).Returns(_ada);

        var groups = Substitute.For<IUserGroupsService>();
        groups.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<KHostUserGroup>());
        _performances.ReadRecentVenueVisitsBySingerAsync(_ada.Id, Arg.Any<int>()).Returns([]);

        foreach (var row in new[] { _jolene, _wonderwall })
        {
            _rows[row.Id] = row;
            _media.ReadAsync(row.Id).Returns(row);
        }
        _media.ReadsMany(_rows.GetValueOrDefault);

        Services.AddSingleton(groups);
        Services.AddSingleton(_performances);
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(Substitute.For<ITipsService>());
    }

    [Fact]
    public void RecentSongs_KeepTheHistorysOrder_AndNameASongNoLongerInTheLibrary()
    {
        var at = new DateTime(2026, 12, 4, 22, 0, 0, DateTimeKind.Utc);
        _performances.ReadBySingerIdAsync(_ada.Id, 1, Arg.Any<int>(), PerformanceFilter.UnQueued).Returns(new PaginatedResult<Performance>
        {
            Items =
            [
                new Performance { MediaId = _wonderwall.Id, CreatedDate = at },
                new Performance { MediaId = Guid.NewGuid(), CreatedDate = at.AddMinutes(-30) },
                new Performance { MediaId = _jolene.Id, CreatedDate = at.AddMinutes(-60) },
                new Performance { MediaId = _wonderwall.Id, CreatedDate = at.AddMinutes(-90) },
            ],
        });

        var cut = Render<EditUserDialog>(ps => ps.Add(p => p.IsOpen, true).Add(p => p.User, _ada));

        cut.WaitForAssertion(() => Assert.Equal(
            ["Wonderwall", "Song no longer in library", "Jolene", "Wonderwall"],
            cut.FindAll(".kh-user-edit-dialog__stats-primary").Select(e => e.TextContent.Trim())));
    }
}
