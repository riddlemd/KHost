using System.Text;
using KHost.Common.Lyrics;

namespace KHost.UnitTests.Common.Lyrics;

public sealed class LyricSidecarTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("khost-sidecar-");

    public void Dispose() => _dir.Delete(recursive: true);

    private string Touch(string name, string content = "x")
    {
        var path = Path.Combine(_dir.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void ASongWithItsLyricsFileBeside_FindsIt()
    {
        var song = Touch("Song.mp3");
        var lrc = Touch("Song.lrc");

        Assert.Equal(lrc, LyricSidecar.Find(song, ".lrc"));
    }

    [Fact]
    public void AVideoSong_FindsItToo()
    {
        var song = Touch("Song.mp4");
        var vtt = Touch("Song.vtt");

        Assert.Equal(vtt, LyricSidecar.Find(song, ".vtt"));
    }

    [Fact]
    public void ASongWithNone_FindsNothing()
        => Assert.Null(LyricSidecar.Find(Touch("Song.mp3"), ".lrc"));

    [Fact]
    public void TheFirstExtensionPresent_Wins_InTheOrderGiven()
    {
        var song = Touch("Song.mp4");
        Touch("Song.ssa");
        var ass = Touch("Song.ass");

        Assert.Equal(ass, LyricSidecar.Find(song, ".ass", ".ssa"));
        Assert.EndsWith(".ssa", LyricSidecar.Find(song, ".ssa", ".ass"));
    }

    // A CD+G song's words are its picture; offering a lyrics file would show them twice.
    [Fact]
    public void TheAudioHalfOfAnMp3PlusG_FindsNothing()
    {
        var song = Touch("Song.mp3");
        Touch("Song.cdg");
        Touch("Song.lrc");

        Assert.Null(LyricSidecar.Find(song, ".lrc"));
    }

    [Theory]
    [InlineData("Song.cdg")]
    [InlineData("Song.zip")]
    [InlineData("Song.kfn")]
    [InlineData("Song.txt")]
    public void AnythingButPlainAudioOrVideo_FindsNothing(string name)
    {
        Touch("Song.lrc");

        Assert.Null(LyricSidecar.Find(Touch(name), ".lrc"));
    }

    [Fact]
    public void ABlankPath_FindsNothing()
        => Assert.Null(LyricSidecar.Find("", ".lrc"));

    // The case-rule overload is a test seam: public, it would freeze into the plugin contract.
    [Fact]
    public void OnlyTheOneFind_IsPublic()
        => Assert.Equal(
            [typeof(string), typeof(IReadOnlyList<string>)],
            Assert.Single(typeof(LyricSidecar).GetMethods(), m => m.Name == nameof(LyricSidecar.Find))
                .GetParameters().Select(p => p.ParameterType));

    [Fact]
    public void OnACaseSensitiveDisk_ANameInAnotherCase_IsFound()
    {
        var song = Touch("Song.mp3");
        // On a Linux disk only the listing finds it; Windows and macOS match the exact name in any case
        // anyway, so this holds on every machine the tests run on.
        var lrc = Touch("song.LRC");

        var found = LyricSidecar.Find(song, caseSensitiveDisk: true, ".lrc");

        Assert.NotNull(found);
        Assert.Equal(Path.GetFileName(lrc), Path.GetFileName(found), ignoreCase: true);
    }

    [Fact]
    public void OnACaseSensitiveDisk_AGraphicsFileInAnotherCase_StillBlocksIt()
    {
        var song = Touch("Song.mp3");
        Touch("song.LRC");
        Touch("SONG.CDG");

        Assert.Null(LyricSidecar.Find(song, caseSensitiveDisk: true, ".lrc"));
    }

    // Only Linux reaches the listing here; elsewhere the exact name already matches in any case.
    [Fact]
    public void AnExtensionGivenWithoutItsDot_IsFound()
    {
        var song = Touch("Song.mp3");
        Touch("song.LRC");

        Assert.NotNull(LyricSidecar.Find(song, "lrc"));
        Assert.NotNull(LyricSidecar.Find(song, caseSensitiveDisk: true, "lrc"));
    }

    // Only the last extension is the song's own.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASongNameWithDots_FindsItsOwnFileOnly(bool caseSensitiveDisk)
    {
        var song = Touch("Mr. Brightside (Live).mp3");
        Touch("Mr.lrc");
        Assert.Null(LyricSidecar.Find(song, caseSensitiveDisk, ".lrc"));

        var lrc = Touch("Mr. Brightside (Live).lrc");
        Assert.Equal(Path.GetFileName(lrc), Path.GetFileName(LyricSidecar.Find(song, caseSensitiveDisk, ".lrc")), ignoreCase: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFolderNamedLikeTheLyricsFile_IsNotIt(bool caseSensitiveDisk)
    {
        var song = Touch("Song.mp3");
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "Song.lrc"));

        Assert.Null(LyricSidecar.Find(song, caseSensitiveDisk, ".lrc"));
    }

    // A folder that can be entered but not listed has no lyrics file to offer, as on any disk.
    [Fact]
    public void OnACaseSensitiveDisk_AFolderThatCannotBeListed_GivesNull()
    {
        if (OperatingSystem.IsWindows()) return; // Unix file modes only

        var song = Touch("Song.mp3");
        File.SetUnixFileMode(_dir.FullName, UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        try
        {
            Assert.Null(LyricSidecar.Find(song, caseSensitiveDisk: true, ".lrc"));
        }
        finally
        {
            File.SetUnixFileMode(_dir.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task ReadAsync_GivesTheBytes()
    {
        var path = Touch("Song.lrc", "[00:01.00]Words");

        var bytes = await LyricSidecar.ReadAsync(path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("[00:01.00]Words", Encoding.UTF8.GetString(bytes!));
    }

    [Fact]
    public async Task ReadAsync_AnEmptyFile_GivesNull()
        => Assert.Null(await LyricSidecar.ReadAsync(Touch("Song.lrc", ""), cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public async Task ReadAsync_AMissingFile_GivesNull()
        => Assert.Null(await LyricSidecar.ReadAsync(Path.Combine(_dir.FullName, "gone.lrc"), cancellationToken: TestContext.Current.CancellationToken));

    // A link whose file was deleted looks present until it is opened: the same as a file that goes
    // between the size check and the read.
    [Fact]
    public async Task ReadAsync_AFileGoneByTheTimeItIsRead_GivesNull()
    {
        if (OperatingSystem.IsWindows()) return; // links need extra rights there

        var link = Path.Combine(_dir.FullName, "Song.lrc");
        File.CreateSymbolicLink(link, Path.Combine(_dir.FullName, "deleted.lrc"));
        Assert.True(new FileInfo(link).Exists);

        Assert.Null(await LyricSidecar.ReadAsync(link, cancellationToken: TestContext.Current.CancellationToken));
    }

    // As documented: there but not readable is not "missing", so the host's log can say why.
    [Fact]
    public async Task ReadAsync_AnUnreadableFile_Throws()
    {
        if (OperatingSystem.IsWindows()) return; // Unix file modes only

        var path = Touch("Song.lrc", "[00:01.00]Words");
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => LyricSidecar.ReadAsync(path, cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task ReadAsync_AFileOverTheLimit_GivesNull()
    {
        var path = Touch("Song.lrc", new string('x', 101));

        Assert.Null(await LyricSidecar.ReadAsync(path, largestBytes: 100, TestContext.Current.CancellationToken));
        Assert.NotNull(await LyricSidecar.ReadAsync(path, largestBytes: 101, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_WithNoLimitGiven_ReadsUpToTheDefault()
    {
        var path = Touch("Song.lrc", new string('x', (int)LyricSidecar.DefaultLargestBytes));
        Assert.NotNull(await LyricSidecar.ReadAsync(path, cancellationToken: TestContext.Current.CancellationToken));

        File.AppendAllText(path, "x");
        Assert.Null(await LyricSidecar.ReadAsync(path, cancellationToken: TestContext.Current.CancellationToken));
    }

    // A const, or a constant as a parameter's default, is copied into every plugin built against it,
    // so the host could never change the limit for them.
    [Fact]
    public void TheDefaultLimit_IsNotCompiledIntoPlugins()
    {
        Assert.Null(typeof(LyricSidecar).GetField(nameof(LyricSidecar.DefaultLargestBytes)));

        var largestBytes = typeof(LyricSidecar).GetMethod(nameof(LyricSidecar.ReadAsync))!
            .GetParameters().Single(p => p.Name == "largestBytes");
        Assert.Null(largestBytes.DefaultValue);
    }
}
