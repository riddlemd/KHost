using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The header's badge: songs sung tonight beside the singer's all-time total.</summary>
public class SingerPerformanceHistoryDialogTotalsTests : BunitContext
{
    private const string Totals = ".kh-singer-performance-history-dialog__totals";

    private readonly IPerformanceService _performances = Substitute.For<IPerformanceService>();
    private readonly IShowNightClock _night = Substitute.For<IShowNightClock>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private Func<Task>? _confirmDelete;
    private readonly Guid _singerId = Guid.NewGuid();
    private readonly DateTime _tonightStarted = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

    public SingerPerformanceHistoryDialogTotalsTests()
    {
        this.AddKHostTestDefaults(dialogs: _dialogs);

        _dialogs.ShowConfirmationAsync(Arg.Any<string>(), Arg.Do<Func<Task>>(confirm => _confirmDelete = confirm),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Action?>(), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        _night.TonightStartedAtUtc().Returns(_tonightStarted);

        Services.AddSingleton(_performances);
        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<IVenuesService>());
        Services.AddSingleton(_night);
    }

    [Fact]
    public void Header_ShowsTonight_ThenAllTime()
    {
        History(totalCount: 47);
        SungTonight(3);

        var dialog = Open();

        var badge = dialog.Find(Totals);
        Assert.Equal("3", badge.QuerySelector(".kh-singer-performance-history-dialog__tonight")!.TextContent.Trim());
        Assert.Equal("47", badge.QuerySelector(".kh-singer-performance-history-dialog__all-time")!.TextContent.Trim());
        Assert.Equal("3 sung tonight · 47 all time", badge.GetAttribute("title"));
    }

    /// <summary>Tonight is the show night the Singer Queue's ✓ counts from, not the calendar day.</summary>
    [Fact]
    public void Tonight_CountsFromTheShowNightsStart()
    {
        History(totalCount: 5);
        SungTonight(0);

        Open();

        _performances.Received().CountSungSinceAsync(
            Arg.Is<IEnumerable<Guid>>(ids => ids.Single() == _singerId), _tonightStarted);
    }

    /// <summary>All time is the list's own total across every page, not just the rows on this one.</summary>
    [Fact]
    public void AllTime_IsTheWholeHistory_NotThePage()
    {
        History(totalCount: 120, rowsOnPage: 2);
        SungTonight(1);

        var dialog = Open();

        Assert.Contains("120 all time", dialog.Find(Totals).GetAttribute("title"));
    }

    [Fact]
    public void Delete_RecountsBothTotals()
    {
        History(totalCount: 4, rowsOnPage: 1);
        SungTonight(2);
        var dialog = Open();
        dialog.Find("[title='Delete this performance']").Click();

        History(totalCount: 3);
        SungTonight(1);
        dialog.InvokeAsync(_confirmDelete!);

        dialog.WaitForAssertion(() =>
            Assert.Equal("1 sung tonight · 3 all time", dialog.Find(Totals).GetAttribute("title")));
    }

    private IRenderedComponent<SingerPerformanceHistoryDialog> Open() =>
        Render<SingerPerformanceHistoryDialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.UserId, _singerId));

    private void History(int totalCount, int rowsOnPage = 0) =>
        _performances
            .ReadBySingerIdAsync(_singerId, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<PerformanceFilter>(), Arg.Any<DateTime?>())
            .Returns(new PaginatedResult<Performance>
            {
                Items = [.. Enumerable.Range(0, rowsOnPage).Select(_ => new Performance { Id = Guid.NewGuid(), SingerId = _singerId, MediaId = Guid.NewGuid() })],
                TotalCount = totalCount,
                PageNumber = 1,
                PageSize = 25,
            });

    private void SungTonight(int count) =>
        _performances
            .CountSungSinceAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<DateTime>())
            .Returns(new Dictionary<Guid, int> { [_singerId] = count });
}
