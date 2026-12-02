using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>Importing a selected folder reads every folder below it that can be read, and says how
/// many could not be, rather than stopping at the first locked one.</summary>
public class MediaBrowserFolderImportTests : BunitContext
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "khost-media-browser-folder-import-" + Guid.NewGuid());

    private readonly IMediaImportService _importService = Substitute.For<IMediaImportService>();
    private readonly IMediaRepository _mediaRepository = Substitute.For<IMediaRepository>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly List<string> _songs = [];
    private readonly string _locked;

    public MediaBrowserFolderImportTests()
    {
        this.AddKHostTestDefaults(flash: _flash);

        // Songs sit two levels down, beside a locked folder at the first level: a breadth-first
        // walk meets the locked folder before any song.
        var library = Directory.CreateDirectory(Path.Combine(_root, "library")).FullName;
        for (var i = 0; i < 5; i++)
        {
            var album = Directory.CreateDirectory(Path.Combine(library, $"artist{i}", "album")).FullName;
            var song = Path.Combine(album, $"song{i}.mp3");
            File.WriteAllText(song, "");
            _songs.Add(song);
        }
        _locked = Directory.CreateDirectory(Path.Combine(library, "locked")).FullName;
        // Windows has no Unix modes; these tests return there before reading anything.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_locked, UnixFileMode.None);

        _importService.SupportedExtensions.Returns(new List<string> { ".mp3" });
        _importService.TypeOverrides.Returns(new Dictionary<string, MediaType>());
        _mediaRepository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
            .Returns(new HashSet<string>());

        Services.AddSingleton(_importService);
        Services.AddSingleton(_mediaRepository);
        Services.AddSingleton(Substitute.For<IMediaFileParsingService>());
        Services.AddSingleton(ReaderWithNoMusicFolder());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(_locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try { Directory.Delete(_root, recursive: true); } catch { }
        }

        base.Dispose(disposing);
    }

    [Fact]
    public async Task ImportingAFolder_WithALockedSubfolder_TakesEverySongItCanRead()
    {
        if (OperatingSystem.IsWindows()) return;
        var cut = await OpenRootAndSelectLibraryAsync();

        await ClickAsync(cut, ".kh-split-btn__primary");

        await _importService.Received(1).StartAsync(Arg.Is<IEnumerable<string>>(
            paths => _songs.All(paths.Contains) && paths.Count() == _songs.Count));
    }

    [Fact]
    public async Task ImportingAFolder_WithALockedSubfolder_SaysOneFolderWasSkipped()
    {
        if (OperatingSystem.IsWindows()) return;
        var cut = await OpenRootAndSelectLibraryAsync();

        await ClickAsync(cut, ".kh-split-btn__primary");

        _flash.Received(1).Show(Arg.Is<string>(text => text.Contains("1 folder")), FlashType.Warning);
    }

    private async Task<IRenderedComponent<MediaBrowser>> OpenRootAndSelectLibraryAsync()
    {
        var cut = Render<MediaBrowser>();
        // The default folder is asked off the circuit thread; a click landing while it answers is lost.
        cut.WaitForState(() => cut.FindAll(".kh-media-importer__loading").Count == 0);

        cut.Find("button[title='Edit path']").Click();
        cut.Find(".kh-media-importer__path-input").Input(_root);
        await cut.Find(".kh-media-importer__path-input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Contains("library", cut.Markup));
        await ClickAsync(cut, "tbody .kh-media-importer__check");
        cut.WaitForAssertion(() => Assert.Contains("bi-check-square", cut.Find("tbody .kh-media-importer__check").ClassName));
        return cut;
    }

    /// <summary>Finds and clicks in one turn of the renderer. The folder counts arrive in the
    /// background once a folder opens and redraw the rows; a click on an element found before that
    /// redraw names an event handler that no longer exists.</summary>
    private static Task ClickAsync(IRenderedComponent<MediaBrowser> cut, string selector)
        => cut.InvokeAsync(() => cut.Find(selector).ClickAsync(new MouseEventArgs()));

    /// <summary>The real reader, except that no default music folder exists: the browser opens on
    /// the drive list, so nothing is read in the background while the test drives it.</summary>
    private static IMediaFolderReader ReaderWithNoMusicFolder()
    {
        var real = new MediaFolderReader();
        var reader = Substitute.For<IMediaFolderReader>();
        reader.ExistsAsync(Arg.Any<string>()).Returns(call => real.ExistsAsync(call.Arg<string>()));
        reader.ExistsAsync(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)).Returns(false);
        reader.ReadAsync(Arg.Any<string>(), Arg.Any<IReadOnlySet<string>>())
            .Returns(call => real.ReadAsync(call.ArgAt<string>(0), call.ArgAt<IReadOnlySet<string>>(1)));
        reader.CountFilesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlySet<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => real.CountFilesAsync(call.ArgAt<IReadOnlyList<string>>(0), call.ArgAt<IReadOnlySet<string>>(1), call.ArgAt<CancellationToken>(2)));
        reader.ReadFilesBelowAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlySet<string>>())
            .Returns(call => real.ReadFilesBelowAsync(call.ArgAt<IReadOnlyList<string>>(0), call.ArgAt<IReadOnlySet<string>>(1)));
        return reader;
    }
}
