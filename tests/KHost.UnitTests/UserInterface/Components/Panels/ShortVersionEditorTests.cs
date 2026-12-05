using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Domain.Services.ShortMode;
using KHost.UserInterface.Components.Panels;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The Short version block in Edit Performance (Beta: short mode), on War Pigs' real plan:
/// 7:56 starting at 0:54 and jumping 1:53 → 2:06 and 3:14 → 4:26.</summary>
public class ShortVersionEditorTests : BunitContext
{
    private readonly IShortModePlans _plans = Substitute.For<IShortModePlans>();
    private readonly Media _media = new() { Id = Guid.NewGuid(), FilePath = "/karafun/17570.kit", Title = "War Pigs" };
    private readonly IMessageBroker _broker;
    private bool? _changedTo;

    private static readonly ShortPlan WarPigs = new()
    {
        RulesVersion = 1,
        AudioHash = "x",
        DurationSeconds = 476,
        Intro = new ShortIntro(54.7),
        Cuts = [new ShortCut(113.81, 126.95, 0.853, 1.28), new ShortCut(194.75, 266.4, 0.774, 0)],
    };

    public ShortVersionEditorTests()
    {
        _broker = this.AddKHostTestDefaults().Broker;
        _plans.Enabled.Returns(true);
        _plans.IsOfferedAsync(_media, Arg.Any<CancellationToken>()).Returns(true);
        _plans.StatusOf(_media.Id).Returns(ShortPlanStatus.Ready);
        _plans.Read(_media.Id).Returns(WarPigs);
        Services.AddSingleton(_plans);
    }

    private IRenderedComponent<ShortVersionEditor> Editor(bool shortVersion = true, bool disabled = false)
        => Render<ShortVersionEditor>(p => p
            .Add(c => c.Media, _media)
            .Add(c => c.Short, shortVersion)
            .Add(c => c.ShortChanged, (bool value) => _changedTo = value)
            .Add(c => c.Disabled, disabled));

    [Fact]
    public void ShortModeOff_ShowsNothing()
    {
        _plans.Enabled.Returns(false);

        Assert.Empty(Editor().FindAll(".kh-short-version"));
    }

    /// <summary>Not KaraFun, or a KaraFun plugin too old to send bars.</summary>
    [Fact]
    public void ASongWithoutBars_ShowsNothing()
    {
        _plans.IsOfferedAsync(_media, Arg.Any<CancellationToken>()).Returns(false);

        Assert.Empty(Editor().FindAll(".kh-short-version"));
    }

    [Fact]
    public void TickingIt_TurnsItOnAndStartsWorkingItOut()
    {
        _plans.Read(_media.Id).Returns((ShortPlan?)null);
        _plans.StatusOf(_media.Id).Returns(ShortPlanStatus.Unknown);

        Editor(shortVersion: false).Find("#edit-performance-short").Change(true);

        Assert.True(_changedTo);
        _plans.Received(1).Request(_media);
    }

    [Fact]
    public void Off_ShowsNoEdits()
        => Assert.Empty(Editor(shortVersion: false).FindAll(".kh-short-version__edit"));

    [Fact]
    public void On_ListsEveryEditWithItsSwitch()
    {
        var edits = Editor().FindAll(".kh-short-version__edit").Select(e => e.TextContent.Trim()).ToList();

        Assert.Equal(3, edits.Count);
        Assert.Contains("Start at 0:54", edits[0]);
        Assert.Contains("1:53 → 2:06", edits[1]);
        Assert.Contains("3:14 → 4:26", edits[2]);
    }

    [Fact]
    public void On_ShowsTheLengthItCameTo()
        => Assert.Equal("7:56 → 5:36 · saves 2:19", Editor().Find(".kh-short-version__total").TextContent.Trim());

    [Fact]
    public void UntickingACut_SwitchesItOffForTheSong()
    {
        Editor().FindAll(".kh-short-version__edit input")[2].Change(false);

        _plans.Received(1).SetCutAsync(_media.Id, 1, false);
    }

    [Fact]
    public void UntickingTheIntro_SwitchesItOffForTheSong()
    {
        Editor().FindAll(".kh-short-version__edit input")[0].Change(false);

        _plans.Received(1).SetIntroAsync(_media.Id, false);
    }

    [Fact]
    public void TurnAllBackOn_ResetsTheSong()
    {
        _plans.Read(_media.Id).Returns(WarPigs with { Cuts = [WarPigs.Cuts[0] with { On = false }, WarPigs.Cuts[1]] });

        Editor().Find(".kh-short-version__reset").Click();

        _plans.Received(1).ResetAsync(_media.Id);
    }

    [Fact]
    public void EverythingOn_OffersNoReset()
        => Assert.Empty(Editor().FindAll(".kh-short-version__reset"));

    [Fact]
    public void BeingWorkedOut_SaysSo()
    {
        _plans.Read(_media.Id).Returns((ShortPlan?)null);
        _plans.StatusOf(_media.Id).Returns(ShortPlanStatus.Working);

        Assert.Contains("Working out the short version", Editor().Find(".kh-short-version").TextContent);
    }

    [Fact]
    public void NothingToCut_SaysItPlaysInFull()
    {
        _plans.Read(_media.Id).Returns(WarPigs with { Intro = null, Cuts = [] });

        Assert.Contains("Nothing long enough to cut", Editor().Find(".kh-short-version").TextContent);
    }

    [Fact]
    public void WorkedOutWhileOpen_ShowsTheEdits()
    {
        _plans.Read(_media.Id).Returns((ShortPlan?)null);
        _plans.StatusOf(_media.Id).Returns(ShortPlanStatus.Working);
        var editor = Editor();

        _plans.Read(_media.Id).Returns(WarPigs);
        _plans.StatusOf(_media.Id).Returns(ShortPlanStatus.Ready);
        _broker.Announce(new ShortPlansChanged(_media.Id));

        editor.WaitForAssertion(() => Assert.Equal(3, editor.FindAll(".kh-short-version__edit").Count));
    }

    [Fact]
    public void Disabled_LocksEverySwitch()
        => Assert.All(Editor(disabled: true).FindAll(".kh-short-version input"), input => Assert.True(input.HasAttribute("disabled")));
}
