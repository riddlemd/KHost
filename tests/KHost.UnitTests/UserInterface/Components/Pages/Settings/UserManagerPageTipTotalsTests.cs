using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using KHost.Common.Monetary;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>Each row shows its singer's tip total, read for the whole page at once.</summary>
public class UserManagerPageTipTotalsTests : BunitContext
{
    private readonly IUsersService _users = Substitute.For<IUsersService>();
    private readonly ITipsRepository _tips = Substitute.For<ITipsRepository>();
    private readonly KHostUser _ann = new() { Id = Guid.NewGuid(), Name = "Ann" };
    private readonly KHostUser _bob = new() { Id = Guid.NewGuid(), Name = "Bob" };

    public UserManagerPageTipTotalsTests()
    {
        this.AddKHostTestDefaults(users: _users);

        _users.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SortDescriptor?>())
            .Returns(new PaginatedResult<KHostUser> { Items = [_ann, _bob], TotalCount = 2 });
        _tips.GetTotalsInCentsByUserIdsAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, int> { [_ann.Id] = 1550 });

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        Services.AddSingleton(_tips);
        Services.AddSingleton(Substitute.For<ITipsService>());
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(appSettings);
    }

    [Fact]
    public async Task EachRow_ShowsItsSingersTotal_ReadForThePageInOneGo()
    {
        var cut = Render<UserManagerPage>();

        var rows = cut.FindAll("tbody tr");
        Assert.Contains(1550.CentsToCurrencyString(), rows[0].TextContent);
        Assert.Contains(0.CentsToCurrencyString(), rows[1].TextContent);
        await _tips.Received(1).GetTotalsInCentsByUserIdsAsync(
            Arg.Is<IEnumerable<Guid>>(ids => ids.SequenceEqual(new[] { _ann.Id, _bob.Id })));
    }
}
