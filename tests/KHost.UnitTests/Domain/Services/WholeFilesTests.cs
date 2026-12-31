using System.Text;
using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

/// <summary>The one whole-file save: written beside the file, flushed to disk, moved over it, retried
/// over a brief hold on Windows only, and nothing left behind when it fails.</summary>
public sealed class WholeFilesTests : IDisposable
{
    private readonly string _directory = Path.Combine(TestDataRoot.Folder, $"whole-files-{Guid.NewGuid():N}");
    private readonly List<TimeSpan> _waits = [];

    public WholeFilesTests() => Directory.CreateDirectory(_directory);

    private string Target => Path.Combine(_directory, "settings.json");

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private Task WaitAsync(TimeSpan delay)
    {
        _waits.Add(delay);
        return Task.CompletedTask;
    }

    private void Wait(TimeSpan delay) => _waits.Add(delay);

    /// <summary>A file anywhere in the folder but the target: a temporary file left behind.</summary>
    private string[] Leftovers() => [.. Directory.GetFiles(_directory).Where(path => path != Target)];

    [Fact]
    public async Task SaveAsync_WritesTheFile_AndLeavesNothingBesideIt()
    {
        await WholeFiles.SaveTextAsync(Target, "new");

        Assert.Equal("new", await File.ReadAllTextAsync(Target));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task SaveAsync_OverAnOlderFile_ReplacesIt()
    {
        await File.WriteAllTextAsync(Target, "a much longer old file");

        await WholeFiles.SaveAsync(Target, "new"u8.ToArray());

        Assert.Equal("new", await File.ReadAllTextAsync(Target));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task SaveAsync_IntoAFolderNotThereYet_MakesIt()
    {
        var path = Path.Combine(_directory, "cache", "deeper", "queue.json");

        await WholeFiles.SaveTextAsync(path, "[]");

        Assert.Equal("[]", await File.ReadAllTextAsync(path));
    }

    /// <summary>As <see cref="File.WriteAllText(string, string?)"/> wrote the files this replaced.</summary>
    [Fact]
    public async Task SaveTextAsync_IsUtf8_WithNoByteOrderMark()
    {
        await WholeFiles.SaveTextAsync(Target, "Mötley");

        Assert.Equal(Encoding.UTF8.GetBytes("Mötley"), await File.ReadAllBytesAsync(Target));
    }

    /// <summary>Flushed to the disk itself before the move, so a power cut after the move never finds
    /// the new name over a file still in the OS's buffers; written beside the target, so the move never
    /// crosses a volume.</summary>
    [Fact]
    public async Task SaveAsync_FlushesTheTemporaryFileToDisk_BesideTheTarget()
    {
        RecordingFileStream? created = null;

        await WholeFiles.SaveAsync(Target, (stream, token) => stream.WriteAsync("new"u8.ToArray(), token).AsTask(),
            temporary => created = new RecordingFileStream(temporary));

        Assert.NotNull(created);
        Assert.True(created.FlushedToDiskWithTheContentIn);
        Assert.Equal(_directory, Path.GetDirectoryName(created.Name));
        Assert.StartsWith(Target + ".", created.Name);
        Assert.EndsWith(".tmp", created.Name);
        Assert.Equal("new", await File.ReadAllTextAsync(Target));
    }

    [Fact]
    public void Save_FlushesTheTemporaryFileToDisk()
    {
        RecordingFileStream? created = null;

        WholeFiles.Save(Target, stream => stream.Write("new"u8), temporary => created = new RecordingFileStream(temporary));

        Assert.True(created!.FlushedToDiskWithTheContentIn);
        Assert.Equal("new", File.ReadAllText(Target));
    }

    /// <summary>Each save writes its own temporary file, so two saves of one file at once never write
    /// into each other's.</summary>
    [Fact]
    public async Task TwoSavesOfOneFile_WriteTwoTemporaryFiles()
    {
        var names = new List<string>();

        for (var i = 0; i < 2; i++)
            await WholeFiles.SaveAsync(Target, (stream, token) => stream.WriteAsync("x"u8.ToArray(), token).AsTask(),
                temporary => { names.Add(temporary); return new FileStream(temporary, FileMode.CreateNew); });

        Assert.Equal(2, names.Distinct().Count());
    }

    [Fact]
    public async Task SaveAsync_AWriteThatFails_KeepsTheOldFile_LeavesNothingBeside_AndThrowsItsOwnError()
    {
        await File.WriteAllTextAsync(Target, "old");
        var failure = new InvalidOperationException("the serializer gave up");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => WholeFiles.SaveAsync(Target, async (stream, token) =>
        {
            await stream.WriteAsync("half a fi"u8.ToArray(), token);
            throw failure;
        }));

        Assert.Same(failure, thrown);
        Assert.Equal("old", await File.ReadAllTextAsync(Target));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void Save_AWriteThatFails_KeepsTheOldFile_LeavesNothingBeside_AndThrowsItsOwnError()
    {
        File.WriteAllText(Target, "old");
        var failure = new InvalidOperationException("the serializer gave up");

        var thrown = Assert.Throws<InvalidOperationException>(() => WholeFiles.Save(Target, stream =>
        {
            stream.Write("half a fi"u8);
            throw failure;
        }));

        Assert.Same(failure, thrown);
        Assert.Equal("old", File.ReadAllText(Target));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task SaveAsync_Canceled_KeepsTheOldFile_AndLeavesNothingBeside()
    {
        await File.WriteAllTextAsync(Target, "old");
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WholeFiles.SaveTextAsync(Target, "new", cancellationToken: canceled.Token));

        Assert.Equal("old", await File.ReadAllTextAsync(Target));
        Assert.Empty(Leftovers());
    }

    /// <summary>A virus scan or the indexer holding the file a moment on Windows is waited out. A
    /// folder in the file's place, taken away while the save waits, stands in for the hold.</summary>
    [Fact]
    public async Task SaveAsync_OnWindows_AHoldThatClears_IsWaitedOut()
    {
        BriefFileHolds.AsOnWindows.Value = true;
        Directory.CreateDirectory(Target);

        await WholeFiles.SaveTextAsync(Target, "new", wait: delay =>
        {
            Directory.Delete(Target);
            return WaitAsync(delay);
        });

        Assert.Equal([BriefFileHolds.FirstWait], _waits);
        Assert.Equal("new", await File.ReadAllTextAsync(Target));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public void Save_OnWindows_AHoldThatClears_IsWaitedOut()
    {
        BriefFileHolds.AsOnWindows.Value = true;
        Directory.CreateDirectory(Target);

        WholeFiles.SaveText(Target, "new", delay =>
        {
            Directory.Delete(Target);
            Wait(delay);
        });

        Assert.Equal([BriefFileHolds.FirstWait], _waits);
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task SaveAsync_OnWindows_AHoldThatNeverClears_IsThrownAfterTheLastTry_AndLeavesNothingBeside()
    {
        BriefFileHolds.AsOnWindows.Value = true;
        Directory.CreateDirectory(Target);

        var thrown = await Record.ExceptionAsync(() => WholeFiles.SaveTextAsync(Target, "new", wait: WaitAsync));

        Assert.True(thrown is IOException or UnauthorizedAccessException, $"Threw {thrown}");
        Assert.Equal(BriefFileHolds.Attempts - 1, _waits.Count);
        Assert.True(Directory.Exists(Target));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Save_OnWindows_AHoldThatNeverClears_IsThrownAfterTheLastTry_AndLeavesNothingBeside()
    {
        BriefFileHolds.AsOnWindows.Value = true;
        Directory.CreateDirectory(Target);

        var thrown = Record.Exception(() => WholeFiles.SaveText(Target, "new", Wait));

        Assert.True(thrown is IOException or UnauthorizedAccessException, $"Threw {thrown}");
        Assert.Equal(BriefFileHolds.Attempts - 1, _waits.Count);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>macOS and Linux replace a held file at once, so a refusal there is no hold: waiting
    /// would only hold up the caller.</summary>
    [Fact]
    public async Task SaveAsync_OffWindows_ARefusal_IsThrownAtOnce_AndLeavesNothingBeside()
    {
        BriefFileHolds.AsOnWindows.Value = false;
        Directory.CreateDirectory(Target);

        var thrown = await Record.ExceptionAsync(() => WholeFiles.SaveTextAsync(Target, "new", wait: WaitAsync));

        Assert.True(thrown is IOException or UnauthorizedAccessException, $"Threw {thrown}");
        Assert.Empty(_waits);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Save_OffWindows_ARefusal_IsThrownAtOnce()
    {
        BriefFileHolds.AsOnWindows.Value = false;
        Directory.CreateDirectory(Target);

        Assert.NotNull(Record.Exception(() => WholeFiles.SaveText(Target, "new", Wait)));

        Assert.Empty(_waits);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>A real held file on Windows: the replace is refused while it is open, and the retry
    /// lands once the holder lets go.</summary>
    [Fact]
    public async Task SaveAsync_OnWindows_OverARealHeldFile_LandsOnceItIsLetGo()
    {
        if (!OperatingSystem.IsWindows()) return; // Elsewhere a held file is replaced at once.

        await File.WriteAllTextAsync(Target, "old");
        var holder = new FileStream(Target, FileMode.Open, FileAccess.Read, FileShare.Read);

        await WholeFiles.SaveTextAsync(Target, "new", wait: delay =>
        {
            // The holder lets go while the save waits, as a virus scan does.
            holder.Dispose();
            return WaitAsync(delay);
        });

        Assert.NotEmpty(_waits);
        Assert.Equal("new", await File.ReadAllTextAsync(Target));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task ReplaceAsync_MovesTheFileOverTheTarget()
    {
        var source = Path.Combine(_directory, "stream.m3u8.tmp");
        await File.WriteAllTextAsync(Target, "old");
        await File.WriteAllTextAsync(source, "new");

        await WholeFiles.ReplaceAsync(source, Target);

        Assert.Equal("new", await File.ReadAllTextAsync(Target));
        Assert.False(File.Exists(source));
    }

    /// <summary>The file being moved is the caller's (ffmpeg's playlist, an unpacked program): a failed
    /// replace leaves it where it was.</summary>
    [Fact]
    public async Task ReplaceAsync_Refused_LeavesTheSourceWhereItWas()
    {
        BriefFileHolds.AsOnWindows.Value = false;
        var source = Path.Combine(_directory, "ffmpeg.staged");
        await File.WriteAllTextAsync(source, "new");
        Directory.CreateDirectory(Target);

        Assert.NotNull(await Record.ExceptionAsync(() => WholeFiles.ReplaceAsync(source, Target, WaitAsync)));

        Assert.Equal("new", await File.ReadAllTextAsync(source));
    }

    /// <summary>A FileStream that notes whether it was flushed to the disk itself after the content was
    /// written into it.</summary>
    private sealed class RecordingFileStream(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
    {
        public bool FlushedToDiskWithTheContentIn { get; private set; }

        public override void Flush(bool flushToDisk)
        {
            base.Flush(flushToDisk);
            if (flushToDisk && Length > 0) FlushedToDiskWithTheContentIn = true;
        }
    }
}
