using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Riftway;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Browse beside the path box: the OS's own file dialog, offered only in the console window.</summary>
public class AddMediaFileDialogTests : BunitContext
{
    private const string BrowseButton = "button[title=\"Browse for the file\"]";

    private readonly INativeFilePicker _picker = Substitute.For<INativeFilePicker>();
    private readonly KHostTestServices _services;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("khost-add-file-");

    public AddMediaFileDialogTests()
    {
        _services = this.AddKHostTestDefaults();
        Services.AddSingleton(Substitute.For<IMediaFileParsingService>());
        Services.AddSingleton(Substitute.For<IMediaRepository>());
        Services.AddSingleton(_picker);
    }

    [Fact]
    public void InTheConsoleWindow_OffersBrowse()
    {
        // Given the dialog rendered in the console window
        SetRendererInfo(new RendererInfo(INativeFilePicker.ConsoleWindowRenderer, isInteractive: true));

        // When it opens
        var cut = RenderOpen();

        // Then Browse sits beside the path
        Assert.Single(cut.FindAll(BrowseButton));
    }

    /// <summary>A tab may be on another machine; the dialog would open on the host's screen.</summary>
    [Fact]
    public void InABrowserTab_OffersNoBrowse()
    {
        // Given the dialog rendered in a browser tab's circuit
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));

        // When it opens
        var cut = RenderOpen();

        // Then there is only the box to type in
        Assert.Empty(cut.FindAll(BrowseButton));
        Assert.Single(cut.FindAll("#add-media-path"));
    }

    [Fact]
    public void Browsing_PutsThePickedPathInTheBox()
    {
        // Given a console window whose dialog picks a file
        var cut = RenderInConsole();
        _picker.PickFileAsync(Arg.Any<OpenDialogOptions>()).Returns(@"C:\Music\house-bed.mp3");

        // When Browse is clicked
        cut.Find(BrowseButton).Click();

        // Then the path box holds the picked file
        cut.WaitForAssertion(() => Assert.Equal(@"C:\Music\house-bed.mp3", cut.Find("#add-media-path").GetAttribute("value")));
    }

    [Fact]
    public void CancelingBrowse_KeepsTheTypedPath()
    {
        // Given a typed path and a dialog that is canceled
        var cut = RenderInConsole();
        cut.Find("#add-media-path").Input("/typed/bed.mp3");
        _picker.PickFileAsync(Arg.Any<OpenDialogOptions>()).Returns((string?)null);

        // When Browse is clicked
        cut.Find(BrowseButton).Click();

        // Then the typed path stays
        cut.WaitForAssertion(() => _picker.ReceivedWithAnyArgs(1).PickFileAsync(default!));
        Assert.Equal("/typed/bed.mp3", cut.Find("#add-media-path").GetAttribute("value"));
    }

    [Fact]
    public void Browsing_OffersTheChosenTypesFiles()
    {
        // Given Image chosen as the type
        var cut = RenderInConsole();
        cut.Find("#add-media-type").Change(MediaType.Image.ToString());

        // When Browse is clicked
        cut.Find(BrowseButton).Click();

        // Then the dialog leads with the image extensions
        cut.WaitForAssertion(() => _picker.Received(1).PickFileAsync(Arg.Is<OpenDialogOptions>(o => o.Filters[0].Name == "Images")));
    }

    [Fact]
    public void Browsing_StartsWhereTheTypedPathPoints()
    {
        // Given a typed path in a folder that exists
        var folder = Directory.CreateTempSubdirectory("khost-add-file-");
        try
        {
            var cut = RenderInConsole();
            cut.Find("#add-media-path").Input(Path.Combine(folder.FullName, "missing.mp3"));

            // When Browse is clicked
            cut.Find(BrowseButton).Click();

            // Then the dialog opens in that folder
            cut.WaitForAssertion(() => _picker.Received(1).PickFileAsync(Arg.Is<OpenDialogOptions>(o => o.DefaultPath == folder.FullName)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Browsing_ClearsTheLastError()
    {
        // Given an Add refused for an empty path
        var cut = RenderInConsole();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").Click();
        Assert.Single(cut.FindAll(".kh-add-media-dialog__error"));
        _picker.PickFileAsync(Arg.Any<OpenDialogOptions>()).Returns("/music/bed.mp3");

        // When a file is browsed for
        cut.Find(BrowseButton).Click();

        // Then the refusal is gone
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".kh-add-media-dialog__error")));
    }

    [Fact]
    public void ADialogThatFails_SaysWhy()
    {
        // Given a dialog that cannot open
        var cut = RenderInConsole();
        _picker.PickFileAsync(Arg.Any<OpenDialogOptions>()).Returns(Task.FromException<string?>(new InvalidOperationException("No window to open on.")));

        // When Browse is clicked
        cut.Find(BrowseButton).Click();

        // Then the dialog says so
        cut.WaitForAssertion(() => Assert.Equal("No window to open on.", cut.Find(".kh-add-media-dialog__error").TextContent.Trim()));
    }

    /// <summary>A file picked under one type would otherwise be added as another (an .mp3 as karaoke).</summary>
    [Fact]
    public void ChangingTheType_ClearsThePath()
    {
        // Given a path typed while the type is Audio
        var cut = RenderInConsole();
        cut.Find("#add-media-path").Input("/music/Song.mp3");

        // When the type changes to Karaoke
        cut.Find("#add-media-type").Change(MediaType.Karaoke.ToString());

        // Then the path box is empty
        Assert.Equal("", cut.Find("#add-media-path").GetAttribute("value"));
    }

    [Fact]
    public void ChangingTheType_ClearsTheLastError()
    {
        // Given an Add refused for an empty path
        var cut = RenderInConsole();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").Click();
        Assert.Single(cut.FindAll(".kh-add-media-dialog__error"));

        // When the type changes
        cut.Find("#add-media-type").Change(MediaType.Video.ToString());

        // Then the refusal is gone
        Assert.Empty(cut.FindAll(".kh-add-media-dialog__error"));
    }

    /// <summary>The sound of a CD+G pair as karaoke plays over a black screen: the words are in the .cdg.</summary>
    [Fact]
    public void AnAudioFileAsKaraoke_IsRefused()
    {
        // Given Karaoke chosen and an .mp3 typed after it
        var song = Path.Combine(_folder.FullName, "Song.mp3");
        File.WriteAllText(song, "sound");
        var cut = RenderInConsole();
        cut.Find("#add-media-type").Change(MediaType.Karaoke.ToString());
        cut.Find("#add-media-path").Input(song);

        // When Add is clicked
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Add").Click();

        // Then it says to add the .cdg, and nothing reaches the library
        cut.WaitForAssertion(() => Assert.Contains(".cdg", cut.Find(".kh-add-media-dialog__error").TextContent));
        _services.Media.DidNotReceiveWithAnyArgs().CreateAsync(default!);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _folder.Delete(recursive: true);
        base.Dispose(disposing);
    }

    /// <summary>A second click while the OS dialog is up would open another.</summary>
    [Fact]
    public void WhileTheDialogIsUp_BrowseIsDisabled()
    {
        // Given a dialog not yet answered
        var cut = RenderInConsole();
        var answer = new TaskCompletionSource<string?>();
        _picker.PickFileAsync(Arg.Any<OpenDialogOptions>()).Returns(answer.Task);

        // When Browse is clicked
        cut.Find(BrowseButton).Click();

        // Then Browse is disabled until it answers
        Assert.True(cut.Find(BrowseButton).HasAttribute("disabled"));
        answer.SetResult(null);
        cut.WaitForAssertion(() => Assert.False(cut.Find(BrowseButton).HasAttribute("disabled")));
    }

    [Theory]
    [InlineData(true, false, @"C:\Users\you\Music\house-bed.mp3")]
    [InlineData(false, true, "/Users/you/Music/house-bed.mp3")]
    [InlineData(false, false, "/home/you/Music/house-bed.mp3")]
    public void PathExample_IsInTheComputersOwnForm(bool windows, bool macOS, string expected)
    {
        // Given the computer KHost runs on
        // When the example path is made for it
        var example = AddMediaFileDialog.PathExample(windows, macOS);

        // Then it is a path in that computer's form
        Assert.Equal(expected, example);
    }

    [Fact]
    public void ThePathBox_ShowsThisComputersExample()
    {
        // Given the dialog in a browser tab
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));

        // When it opens
        var cut = RenderOpen();

        // Then the path box's hint is this computer's example
        Assert.Equal(
            AddMediaFileDialog.PathExample(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS()),
            cut.Find("#add-media-path").GetAttribute("placeholder"));
    }

    private IRenderedComponent<AddMediaFileDialog> RenderInConsole()
    {
        SetRendererInfo(new RendererInfo(INativeFilePicker.ConsoleWindowRenderer, isInteractive: true));
        return RenderOpen();
    }

    private IRenderedComponent<AddMediaFileDialog> RenderOpen()
        => Render<AddMediaFileDialog>(ps => ps.Add(p => p.IsOpen, true));
}

/// <summary>What Browse asks the OS dialog for.</summary>
public sealed class AddMediaFileDialogBrowseOptionsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("khost-add-file-");

    public void Dispose() => _folder.Delete(recursive: true);

    public static TheoryData<MediaType, string, string[], string[]> Types => new()
    {
        { MediaType.Audio, "Audio", ["mp3", "flac"], ["mp4", "png"] },
        { MediaType.Video, "Video", ["mp4", "mkv"], ["mp3", "cdg"] },
        { MediaType.Image, "Images", ["png", "jpg"], ["mp3", "mp4"] },
        // What the folder importer takes as a song; a loose .mp3 is the audio half of a pair, not the row.
        { MediaType.Karaoke, "Karaoke", ["cdg", "zip", "mp4"], ["mp3", "png"] },
    };

    [Theory]
    [MemberData(nameof(Types))]
    public void EachType_LeadsWithItsOwnFiles(MediaType type, string name, string[] offered, string[] notOffered)
    {
        // Given a chosen type
        // When the dialog's options are built
        var options = AddMediaFileDialog.BrowseOptions(type, "");

        // Then its own extensions come first, without dots, and any file is the fallback
        var first = options.Filters[0];
        Assert.Equal(name, first.Name);
        Assert.All(offered, e => Assert.Contains(e, first.Extensions));
        Assert.All(notOffered, e => Assert.DoesNotContain(e, first.Extensions));
        Assert.DoesNotContain(first.Extensions, e => e.StartsWith('.'));
        Assert.Equal(new FileFilter("All Files", "*").Extensions, options.Filters[1].Extensions);
        Assert.Equal(2, options.Filters.Count);
    }

    [Fact]
    public void AnEmptyPath_LeavesTheStartToTheOs()
        => Assert.Null(AddMediaFileDialog.StartIn("  "));

    [Fact]
    public void AnExistingFile_StartsOnIt()
    {
        // Given a file that is there
        var file = Path.Combine(_folder.FullName, "bed.mp3");
        File.WriteAllBytes(file, []);

        // When the start is worked out from it, quoted as Explorer's Copy as path gives it
        var start = AddMediaFileDialog.StartIn($"\"{file}\"");

        // Then the dialog starts on the file
        Assert.Equal(file, start);
    }

    [Fact]
    public void AnExistingFolder_StartsInIt()
        => Assert.Equal(_folder.FullName, AddMediaFileDialog.StartIn(_folder.FullName));

    [Fact]
    public void AMissingFileInAFolderThatIsThere_StartsInTheFolder()
        => Assert.Equal(_folder.FullName, AddMediaFileDialog.StartIn(Path.Combine(_folder.FullName, "gone.mp3")));

    [Fact]
    public void AMissingFolder_LeavesTheStartToTheOs()
        => Assert.Null(AddMediaFileDialog.StartIn(Path.Combine(_folder.FullName, "gone", "bed.mp3")));

    /// <summary>A bare file name has no folder to start in.</summary>
    [Fact]
    public void ABareFileName_LeavesTheStartToTheOs()
        => Assert.Null(AddMediaFileDialog.StartIn("bed-that-is-nowhere.mp3"));
}
