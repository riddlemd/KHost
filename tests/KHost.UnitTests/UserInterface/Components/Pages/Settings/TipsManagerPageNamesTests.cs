using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>Every tip on the page names its singer and venue, whoever they are and whenever they
/// were added, rather than "Unknown Singer" for anyone outside a list read once on opening.</summary>
public class TipsManagerPageNamesTests : BunitContext
{
    private readonly ITipsService _tips = Substitute.For<ITipsService>();
    private readonly IUsersService _users = Substitute.For<IUsersService>();
    private readonly IUsersRepository _usersRepository = Substitute.For<IUsersRepository>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly Dictionary<Guid, KHostUser> _userRows = [];
    private readonly Dictionary<Guid, Venue> _venueRows = [];
    private readonly List<Tip> _tipRows = [];
    private readonly IMessageBroker _broker;

    public TipsManagerPageNamesTests()
    {
        _broker = this.AddKHostTestDefaults(users: _users).Broker;

        // What a read of "everyone" returned on opening: nobody the tips below name.
        _users.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(new PaginatedResult<KHostUser>());
        _users.ReadAsync(Arg.Any<Guid>()).Returns(call => _userRows.GetValueOrDefault(call.Arg<Guid>()));
        _usersRepository.ReadManyAsync(Arg.Any<IEnumerable<Guid>>()).Returns(call =>
            call.Arg<IEnumerable<Guid>>().Where(_userRows.ContainsKey).Select(id => _userRows[id]).ToList());

        _venues.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(_ => new PaginatedResult<Venue> { Items = [.. _venueRows.Values] });
        _venues.ReadAsync(Arg.Any<Guid>()).Returns(call => _venueRows.GetValueOrDefault(call.Arg<Guid>()));

        _tips.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SortDescriptor?>())
            .Returns(_ => new PaginatedResult<Tip> { Items = [.. _tipRows], TotalCount = _tipRows.Count });

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        Services.AddSingleton(_tips);
        Services.AddSingleton(_usersRepository);
        Services.AddSingleton(_venues);
        Services.AddSingleton(appSettings);
    }

    [Fact]
    public void ATipFromASingerOutsideTheFirstThousand_NamesThem()
    {
        var singer = AddUser("Zara");
        _tipRows.Add(new Tip { UserId = singer.Id, AmountInCents = 500 });

        var page = Render<TipsManagerPage>();

        page.WaitForAssertion(() => Assert.Contains("Zara", page.Markup));
        Assert.DoesNotContain("Unknown Singer", page.Markup);
    }

    [Fact]
    public void ATipFromASingerAddedAfterOpening_NamesThem()
    {
        var page = Render<TipsManagerPage>();

        var singer = AddUser("Late Larry");
        var venue = new Venue { Name = "The Annex" };
        _venueRows[venue.Id] = venue;
        _tipRows.Add(new Tip { UserId = singer.Id, VenueId = venue.Id, AmountInCents = 500 });
        _broker.Announce(new TipsChanged());

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Late Larry", page.Markup);
            Assert.Contains("The Annex", page.Markup);
        });
    }

    private KHostUser AddUser(string name)
    {
        var user = new KHostUser { Name = name };
        _userRows[user.Id] = user;
        return user;
    }
}
