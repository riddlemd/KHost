using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.QueueRotation;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Models;
using Microsoft.Extensions.DependencyInjection;
using KHost.Domain.Services;
using KHost.Domain.Services.QrCodes;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The rotation dialog moved onto the "Queue behavior" section when EditVenueDialog was
/// split into section components (W9b): it edits Model.QueueRotation in place, so it now belongs
/// with the button that opens it rather than back up at the top-level dialog.</summary>
public class EditVenueQueueBehaviourTests : BunitContext
{
    private const string RotationButtonSelector = ".kh-venue-queue-behaviour__rotation-btn";
    private const string ScrimSelector = ".kh-scrim";

    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();
    private readonly IMediaPoolService _mediaPools = Substitute.For<IMediaPoolService>();

    public EditVenueQueueBehaviourTests()
    {
        this.AddKHostTestDefaults();

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();

        _mediaPools.ListsPools();
        _breakMusic.Providers.Returns(new List<IBreakMusicProvider>());

        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(Substitute.For<IMediaUploader>());
        Services.AddSingleton(_mediaPools);

        // The dialog reads the visualisation playlists as it opens; none is all these need.
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists();
        Services.AddSingleton(visualisations);

        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        Services.AddSingleton(plugins);

        // Only reached once the rotation dialog itself opens; every other EditVenueDialog test
        // never clicks the button, so it never needs these.
        Services.AddSingleton(Substitute.For<IQueueRotationStrategyFactory>());

        var userGroups = Substitute.For<IUserGroupsService>();
        userGroups.ReadAllAsync(1, Arg.Any<int>())
            .Returns(new PaginatedResult<KHostUserGroup> { Items = [], TotalCount = 0, PageNumber = 1, PageSize = 1000 });
        Services.AddSingleton(userGroups);
    }

    // Closing KHost asks Close or Restart each time, so the venue no longer has a say.
    [Fact]
    public void QueueBehaviour_HasNoClosingSettings()
    {
        var model = new EditVenueModel();
        var cut = Render<EditVenueQueueBehaviour>(parameters => parameters
            .Add(p => p.Model, model)
            .AddCascadingValue(new Microsoft.AspNetCore.Components.Forms.EditContext(model)));

        Assert.Empty(cut.FindAll("#venue-clear-queue, #venue-clear-queued-songs, #venue-remove-unsung-singers"));
        Assert.DoesNotContain("when closing", cut.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("never sang", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The idle-singer wait is one dropdown: Off, then the venue's minutes, each worded.</summary>
    [Fact]
    public void IdleSingerWait_OffersOffAndTheMinutes_AndSetsTheChoice()
    {
        var model = new EditVenueModel();
        var cut = Render<EditVenueQueueBehaviour>(parameters => parameters
            .Add(p => p.Model, model)
            .AddCascadingValue(new Microsoft.AspNetCore.Components.Forms.EditContext(model)));

        var select = cut.Find("#venue-remove-idle-singers");
        Assert.Equal(
            ["Off", "1 minute", "5 minutes", "10 minutes", "15 minutes", "20 minutes", "25 minutes", "30 minutes"],
            select.QuerySelectorAll("option").Select(o => o.TextContent.Trim()));
        Assert.Equal("0", select.GetAttribute("value"));

        select.Change("10");

        Assert.Equal(10, model.RemoveIdleSingersAfterMinutes);
    }

    private IRenderedComponent<EditVenueQueueBehaviour> RenderSkipSteps(EditVenueModel model)
        => Render<EditVenueQueueBehaviour>(parameters => parameters
            .Add(p => p.Model, model)
            .AddCascadingValue(new Microsoft.AspNetCore.Components.Forms.EditContext(model)));

    /// <summary>A new venue shows the default three steps, each a select of every choice, worded.</summary>
    [Fact]
    public void SkipSteps_StartAsTheDefaultThree_EachOfferingEveryChoice()
    {
        var cut = RenderSkipSteps(new EditVenueModel());

        var steps = cut.FindAll(".kh-venue-skip-steps__step");
        Assert.Equal(3, steps.Count);
        Assert.Equal(["1st skip", "2nd skip", "3rd skip"], steps.Select(s => s.QuerySelector("label")!.TextContent.Trim()));
        Assert.Equal(["places-1", "BehindFirstWhoHasNotSung", "ToEnd"], steps.Select(s => s.QuerySelector("select")!.GetAttribute("value")));
        Assert.Equal(
            ["Down 1 place", "Down 2 places", "Down 3 places", "Down 4 places", "Down 5 places",
             "Behind the first singer who hasn't sung tonight", "To the end", "Remove from the queue"],
            steps[0].QuerySelectorAll("option").Select(o => o.TextContent.Trim()));
    }

    [Fact]
    public void SkipStep_Changed_SetsTheStep()
    {
        var model = new EditVenueModel();
        var cut = RenderSkipSteps(model);

        cut.Find("#venue-skip-step-3").Change("Remove");
        cut.Find("#venue-skip-step-1").Change("places-4");

        Assert.Equal(SkipStepKind.Remove, model.SkipSteps[2].Kind);
        Assert.Equal((SkipStepKind.Places, 4), (model.SkipSteps[0].Kind, model.SkipSteps[0].Places));
    }

    /// <summary>A new step copies the last: what a skip past the end already did.</summary>
    [Fact]
    public void AddAStep_AppendsACopyOfTheLast()
    {
        var model = new EditVenueModel();
        var cut = RenderSkipSteps(model);

        cut.FindAll(".kh-venue-skip-steps__actions button").Single().Click();

        Assert.Equal(4, model.SkipSteps.Count);
        Assert.Equal(SkipStepKind.ToEnd, model.SkipSteps[3].Kind);
        Assert.NotSame(model.SkipSteps[2], model.SkipSteps[3]);
        Assert.Equal(4, cut.FindAll(".kh-venue-skip-steps__step").Count);
    }

    [Fact]
    public void RemoveAStep_TakesThatOne()
    {
        var model = new EditVenueModel();
        var cut = RenderSkipSteps(model);

        cut.Find("[aria-label='Remove step 2']").Click();

        Assert.Equal([SkipStepKind.Places, SkipStepKind.ToEnd], model.SkipSteps.Select(s => s.Kind));
    }

    /// <summary>A venue keeps at least one step: the last one's remove button is greyed out.</summary>
    [Fact]
    public void LastStep_CannotBeRemoved()
    {
        var model = new EditVenueModel { SkipSteps = [new SkipStep { Kind = SkipStepKind.ToEnd }] };
        var cut = RenderSkipSteps(model);

        var remove = cut.Find("[aria-label='Remove step 1']");
        Assert.True(remove.HasAttribute("disabled"));
        Assert.Equal("A venue keeps at least one step", remove.GetAttribute("title"));
        remove.Click();

        Assert.Single(model.SkipSteps);
    }

    [Fact]
    public void RotationButton_Clicked_OpensTheRotationDialog()
    {
        var cut = Render<EditVenueDialog>(parameters => parameters.Add(p => p.IsOpen, true));

        // One scrim already, for the venue dialog itself.
        Assert.Single(cut.FindAll(ScrimSelector));

        cut.Find(RotationButtonSelector).Click();

        // A second, for the rotation dialog now open on top of it.
        Assert.Equal(2, cut.FindAll(ScrimSelector).Count);
    }
}
