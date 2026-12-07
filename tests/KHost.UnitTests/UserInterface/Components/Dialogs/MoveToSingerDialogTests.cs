using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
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
    private readonly List<Guid> _picked = [];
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
        Services.AddSingleton(_queue);
        Services.AddSingleton(_performances);
    }

    private IRenderedComponent<MoveToSingerDialog> Open() => Render<MoveToSingerDialog>(p => p
        .Add(d => d.IsOpen, true)
        .Add(d => d.SongTitle, "War Pigs")
        .Add(d => d.FromSingerId, _alex.Id)
        .Add(d => d.OnPick, id => { _picked.Add(id); return Task.CompletedTask; })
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

        Assert.Equal([_sam.Id], _picked);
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
            id => { _picked.Add(id); return Task.CompletedTask; }, onClose: () => dismissed++);
        host.WaitForElement(".kh-move-to-singer__singer");

        await host.Find(".kh-move-to-singer__singer").ClickAsync(new());

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".kh-move-to-singer__singer")));
        Assert.Equal([_dana.Id], _picked);
        Assert.Equal(0, dismissed);
    }

    [Fact]
    public void Search_IsAlwaysThere_AndNarrowsTheList()
    {
        var dialog = Open();

        var search = dialog.Find(".kh-move-to-singer__search");
        Assert.True(search.HasAttribute("autofocus"));

        search.Input("sa");

        Assert.Equal(["Sam"], dialog.FindAll(".kh-move-to-singer__name").Select(n => n.TextContent.Trim()));
    }

}
