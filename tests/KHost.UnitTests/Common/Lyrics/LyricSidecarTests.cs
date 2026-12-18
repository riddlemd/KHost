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

    [Fact]
    public async Task ReadAsync_AFileOverTheLimit_GivesNull()
    {
        var path = Touch("Song.lrc", new string('x', 101));

        Assert.Null(await LyricSidecar.ReadAsync(path, largestBytes: 100, TestContext.Current.CancellationToken));
        Assert.NotNull(await LyricSidecar.ReadAsync(path, largestBytes: 101, TestContext.Current.CancellationToken));
    }
}
