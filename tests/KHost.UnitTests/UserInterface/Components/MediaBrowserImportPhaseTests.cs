using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The importer's header says what the run is doing in each phase, and Cancel is there in
/// every one of them.</summary>
public class MediaBrowserImportPhaseTests : BunitContext
{
    private readonly IMediaImportService _importService = Substitute.For<IMediaImportService>();

    public MediaBrowserImportPhaseTests()
    {
        this.AddKHostTestDefaults();

        _importService.SupportedExtensions.Returns(new List<string> { ".cdg", ".mp3" });
        _importService.TypeOverrides.Returns(new Dictionary<string, MediaType>());
        _importService.State.Returns(ImportState.Running);

        var reader = Substitute.For<IMediaFolderReader>();
        reader.ExistsAsync(Arg.Any<string>()).Returns(false);

        var repository = Substitute.For<IMediaRepository>();
        repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>()).Returns(new HashSet<string>());

        Services.AddSingleton(_importService);
        Services.AddSingleton(repository);
        Services.AddSingleton(Substitute.For<IMediaFileParsingService>());
        Services.AddSingleton(reader);
    }

    /// <summary>Files, not songs: the count takes in both halves of a karaoke pair, which become one
    /// song only once paired.</summary>
    [Fact]
    public void Finding_ShowsHowManyFilesHaveBeenFound()
    {
        _importService.Phase.Returns(ImportPhase.Finding);
        _importService.FoundCount.Returns(1234);

        var cut = RenderIdle();

        Assert.Equal("Finding songs… 1234 files found", ProgressText(cut));
    }

    [Fact]
    public void Checking_ShowsHowFarThroughTheLibraryCheckItIs()
    {
        _importService.Phase.Returns(ImportPhase.Checking);
        _importService.CheckedCount.Returns(300);
        _importService.TotalCount.Returns(10000);

        var cut = RenderIdle();

        Assert.Equal("Checking for songs already in the library… 300 / 10000", ProgressText(cut));
    }

    [Fact]
    public void Importing_ShowsHowManyAreImported()
    {
        _importService.Phase.Returns(ImportPhase.Importing);
        _importService.ImportedCount.Returns(25);
        _importService.TotalCount.Returns(9990);

        var cut = RenderIdle();

        Assert.Equal("25 / 9990 imported", ProgressText(cut));
    }

    [Theory]
    [InlineData(ImportPhase.Finding)]
    [InlineData(ImportPhase.Checking)]
    [InlineData(ImportPhase.Importing)]
    public void Cancel_IsOfferedInEveryPhase_AndAsksTheImporterToStop(ImportPhase phase)
    {
        _importService.Phase.Returns(phase);

        var cut = RenderIdle();
        cut.Find("button.kh-button--outline-danger").Click();

        _importService.Received(1).Cancel();
    }

    [Fact]
    public async Task ImportingAFolder_HandsItToTheImporterToWalk()
    {
        var root = Path.Combine(Path.GetTempPath(), "khost-media-browser-phase-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(root, "library"));
        try
        {
            _importService.State.Returns(ImportState.Idle);
            var reader = new MediaFolderReader();
            Services.AddSingleton<IMediaFolderReader>(reader);

            var cut = Render<MediaBrowser>();
            cut.WaitForState(() => cut.FindAll(".kh-media-importer__loading").Count == 0);
            // Found and fired in one renderer turn, and waited for: the folder counts redraw meanwhile.
            await cut.InvokeAsync(() => cut.Find("button[title='Edit path']")
                .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));
            cut.WaitForElement(".kh-media-importer__path-input");
            await cut.InvokeAsync(() => cut.Find(".kh-media-importer__path-input")
                .InputAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = root }));
            await cut.InvokeAsync(() => cut.Find(".kh-media-importer__path-input").KeyDownAsync(
                new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" }));
            cut.WaitForAssertion(() => Assert.Contains("library", cut.Markup));
            await cut.InvokeAsync(() => cut.Find("tbody .kh-media-importer__check")
                .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));
            cut.WaitForAssertion(() => Assert.Contains("bi-check-square", cut.Find("tbody .kh-media-importer__check").ClassName));

            await cut.InvokeAsync(() => cut.Find(".kh-split-btn__primary")
                .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));

            await _importService.Received(1).StartAsync(
                Arg.Is<IReadOnlyList<string>>(folders => folders.Count == 1 && folders[0].EndsWith("library")),
                Arg.Is<IEnumerable<string>>(files => !files.Any()));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private IRenderedComponent<MediaBrowser> RenderIdle()
    {
        var cut = Render<MediaBrowser>();
        cut.WaitForState(() => cut.FindAll(".kh-media-importer__loading").Count == 0);
        return cut;
    }

    private static string ProgressText(IRenderedComponent<MediaBrowser> cut)
        => cut.Find(".kh-media-importer__phase").TextContent.Trim();
}
