using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>"Move <song> to…": tonight's queue, minus the singer who has it now.</summary>
public class MoveToSingerDialogTests : BunitContext
{
    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly KHostUser _alex = new() { Id = Guid.NewGuid(), Name = "Alex" };
    private readonly KHostUser _dana = new() { Id = Guid.NewGuid(), Name = "Dana" };
    private readonly KHostUser _sam = new() { Id = Guid.NewGuid(), Name = "Sam" };
    private readonly List<SongMoveTarget> _picked = [];
    private readonly IUsersService _users = Substitute.For<IUsersService>();
    private readonly KHostUser _priya = new() { Id = Guid.NewGuid(), Name = "Priya" };
    private bool _closed;

    public MoveToSingerDialogTests()
    {
        this.AddKHostTestDefaults();
        _queue.Users.Returns(_ => [_alex, _dana, _sam]);
        _performances.ReadQueuedAsync().Returns(_ =>
        [
            new Performance { SingerId = _alex.Id, MediaId = Guid.NewGuid() },
            new Performance { SingerId = _sam.Id, MediaId = Guid.NewGuid() },
            new Performance { SingerId = _sam.Id, MediaId = Guid.NewGuid() },
        ]);
        // Known singers outside the queue: Priya, plus the queue's own (the search doesn't know who's in it).
        _users.SearchAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<SortDescriptor?>(), Arg.Any<UserSearchOptions?>())
            .Returns(c => Task.FromResult(new PaginatedResult<KHostUser>
            {
                Items = [.. new[] { _alex, _dana, _sam, _priya }.Where(u => u.Name.Contains(c.ArgAt<string>(0), StringComparison.OrdinalIgnoreCase))],
            }));
        _performances.ReadLastVenueBySingersAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, RecentVenueVisit>>(new Dictionary<Guid, RecentVenueVisit>()));
        Services.AddSingleton(_queue);
        Services.AddSingleton(_performances);
        Services.AddSingleton(_users);
        Services.AddSingleton(Substitute.For<IVenuesService>());
    }

    private static List<string> Names(IRenderedComponent<MoveToSingerDialog> dialog)
        => [.. dialog.FindAll(".kh-move-to-singer__name").Select(n => n.TextContent.Trim())];

    private IRenderedComponent<MoveToSingerDialog> Open() => Render<MoveToSingerDialog>(p => p
        .Add(d => d.IsOpen, true)
        .Add(d => d.SongTitle, "War Pigs")
        .Add(d => d.FromSingerId, _alex.Id)
        .Add(d => d.OnPick, to => { _picked.Add(to); return Task.CompletedTask; })
        .Add(d => d.OnClose, () => _closed = true));

    /// <summary>The song's title is cut short with "…" on one line, keeping "to…" after it, rather
    /// than wrapping the header onto several; its hover text keeps the whole title.</summary>
    [Fact]
    public void TheHeader_PutsTheTitleInItsOwnCutShortPart_WithTheWholeTitleOnHover()
    {
        var header = Open().Find(".kh-dialog__header");

        var heading = header.QuerySelector(".kh-move-to-singer__heading");
        Assert.NotNull(heading);
        var song = heading!.QuerySelector(".kh-move-to-singer__song");
        Assert.NotNull(song);
        Assert.Equal("War Pigs", song!.TextContent.Trim());
        Assert.Equal("War Pigs", song.GetAttribute("title"));
        Assert.EndsWith("to…", heading.TextContent.Trim());
    }

    [Fact]
    public void ListsTonightsQueue_WithoutTheSingerWhoHasIt()
    {
        var dialog = Open();

        Assert.Contains("War Pigs", dialog.Find(".kh-dialog__header").TextContent);
        Assert.DoesNotContain("It goes to the end", dialog.Markup);
        var rows = dialog.FindAll(".kh-move-to-singer__singer");
        Assert.Equal(["Dana", "Sam"], rows.Select(r => r.QuerySelector(".kh-move-to-singer__name")!.TextContent.Trim()));
        Assert.Contains("none queued", rows[0].TextContent);
        Assert.Contains("2 queued", rows[1].TextContent);
    }

    /// <summary>A pick is the dialog's answer; closing is DialogHost's, since a close is a dismissal.</summary>
    [Fact]
    public async Task PickingOne_HandsItOver_WithoutReportingAClose()
    {
        var dialog = Open();

        await dialog.FindAll(".kh-move-to-singer__singer")[1].ClickAsync(new());

        Assert.Equal([SongMoveTarget.Known(_sam)], _picked);
        Assert.False(_closed);
    }

    /// <summary>Through DialogHost: the pick moves the song and closes the dialog, and the caller
    /// hears no "closed without an answer" after a move that happened.</summary>
    [Fact]
    public async Task PickingOne_ThroughTheHost_Closes_WithoutADismissal()
    {
        var dialogs = new DialogService(NullLogger<DialogService>.Instance, Substitute.For<IDisplaySwitcher>());
        Services.AddSingleton<IDialogService>(dialogs);
        var dismissed = 0;
        var host = Render<DialogHost>();
        await dialogs.RequestMoveToSingerAsync("War Pigs", _alex.Id,
            to => { _picked.Add(to); return Task.CompletedTask; }, onClose: () => dismissed++);
        host.WaitForElement(".kh-move-to-singer__singer");

        await host.Find(".kh-move-to-singer__singer").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-move-to-singer__singer")));
        Assert.Equal([SongMoveTarget.Known(_dana)], _picked);
        Assert.Equal(0, dismissed);
    }

    [Fact]
    public void Search_IsAlwaysThere_AndNarrowsTheList()
    {
        var dialog = Open();

        var search = dialog.Find(".kh-move-to-singer__search");
        Assert.True(search.HasAttribute("autofocus"));

        search.Input("sa");

        Assert.Equal(["Sam", "Add “sa”"], Names(dialog));
    }

    [Fact]
    public void Typing_FindsKnownSingersOutsideTheQueue_AfterTheQueuesOwn()
    {
        var dialog = Open();

        dialog.Find(".kh-move-to-singer__search").Input("a");

        // Dana and Sam are in the queue (Alex has the song); Priya isn't, so she joins it.
        dialog.WaitForAssertion(() => Assert.Equal(["Dana", "Sam", "Priya", "Add “a”"], Names(dialog)));
        var priya = dialog.Find(".kh-move-to-singer__singer--joins");
        Assert.Contains("joins the queue", priya.TextContent);
        Assert.Contains("joins the end of tonight's queue", priya.GetAttribute("title"));
    }

    [Fact]
    public async Task PickingSomeoneOutsideTheQueue_HandsThemOver()
    {
        var dialog = Open();
        dialog.Find(".kh-move-to-singer__search").Input("pri");
        dialog.WaitForElement(".kh-move-to-singer__singer--joins");

        await dialog.Find(".kh-move-to-singer__singer--joins").ClickAsync(new());

        Assert.Equal([SongMoveTarget.Known(_priya)], _picked);
    }

    [Fact]
    public async Task ANameNobodyHas_IsOfferedAsANewSinger()
    {
        var dialog = Open();
        dialog.Find(".kh-move-to-singer__search").Input("  Jordan ");

        var add = dialog.Find(".kh-move-to-singer__singer--new");
        Assert.Equal("Add “Jordan”", add.QuerySelector(".kh-move-to-singer__name")!.TextContent.Trim());
        Assert.Contains("new singer", add.TextContent);
        await add.ClickAsync(new());

        Assert.Equal([SongMoveTarget.Typed("Jordan")], _picked);
    }

    /// <summary>A name someone listed already has goes to them: no second "Priya".</summary>
    [Theory]
    [InlineData("priya")]
    [InlineData("SAM")]
    public void ANameAlreadyListed_IsNotOfferedAgainAsNew(string typed)
    {
        var dialog = Open();
        dialog.Find(".kh-move-to-singer__search").Input(typed);

        dialog.WaitForAssertion(() => Assert.Single(dialog.FindAll(".kh-move-to-singer__singer")));
        Assert.Empty(dialog.FindAll(".kh-move-to-singer__singer--new"));
    }

    /// <summary>Typing the name of the singer who has the song offers no new singer (it would land on them).</summary>
    [Fact]
    public void TheSongsOwnSinger_IsNotOfferedAsNew()
    {
        var dialog = Open();
        dialog.Find(".kh-move-to-singer__search").Input("Alex");

        Assert.Empty(dialog.FindAll(".kh-move-to-singer__singer--new"));
        Assert.Empty(dialog.FindAll(".kh-move-to-singer__singer"));
        Assert.Equal("No other singer matches.", dialog.Find(".kh-move-to-singer__none").TextContent.Trim());
    }

    [Fact]
    public void AnEmptyQueue_SaysHowToFindSomeone()
    {
        _queue.Users.Returns(_ => [_alex]);

        Assert.Contains("Type a name to find or add a singer.", Open().Find(".kh-move-to-singer__none").TextContent);
    }

}
