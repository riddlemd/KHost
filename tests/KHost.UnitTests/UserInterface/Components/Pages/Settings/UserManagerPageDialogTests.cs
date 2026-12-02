using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UnitTests.DataAccess;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Components.Pages.Settings;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Pages.Settings;

/// <summary>The Users page through the real dialogs onto a real store.</summary>
public class UserManagerPageDialogTests : BunitContext
{
    private readonly SqliteTestDatabase _database = new();
    private readonly UsersService _users;
    private readonly DialogService _dialogs = new(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());
    private readonly IFlashService _flash = Substitute.For<IFlashService>();

    public UserManagerPageDialogTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialogs, flash: _flash);

        var broker = new MessageBroker(NullLogger<MessageBroker>.Instance);
        var groups = new UserGroupsRepository(_database, NullLogger<BaseRepository<KHostUserGroup>>.Instance);
        _users = new UsersService(
            NullLogger<UsersService>.Instance,
            new UsersRepository(_database, NullLogger<BaseRepository<KHostUser>>.Instance),
            groups,
            broker);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        var userGroups = Substitute.For<IUserGroupsService>();
        userGroups.ReadAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(_ => new PaginatedResult<KHostUserGroup> { Items = [] });

        var performances = Substitute.For<IPerformanceService>();
        performances.ReadRecentVenueVisitsBySingerAsync(Arg.Any<Guid>(), Arg.Any<int>()).Returns([]);
        performances.ReadBySingerIdAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<PerformanceFilter>(), Arg.Any<DateTime?>())
            .Returns(new PaginatedResult<Performance>());

        Services.AddSingleton<IUsersService>(_users);
        Services.AddSingleton(userGroups);
        Services.AddSingleton(performances);
        Services.AddSingleton(Substitute.For<ITipsService>());
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(appSettings);
        Services.AddSingleton<IMessageBroker>(broker);
    }

    [Fact]
    public async Task DeletingAUserWithMarkupInTheName_ShowsTheNameAsText()
    {
        const string name = "<img src=x onerror=alert(1)>";
        await _database.SeedAsync(new KHostUser { Name = name });

        var host = Render<DialogHost>();
        var page = Render<UserManagerPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".kh-singer-manager__delete-btn")));
        await page.Find(".kh-singer-manager__delete-btn").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Single(host.FindAll(".kh-confirmation-dialog__message")));
        Assert.Empty(host.FindAll(".kh-confirmation-dialog__message img"));
        Assert.Equal(name, host.Find(".kh-confirmation-dialog__message .kh-emphasis").TextContent);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _database.Dispose();
        base.Dispose(disposing);
    }
}
