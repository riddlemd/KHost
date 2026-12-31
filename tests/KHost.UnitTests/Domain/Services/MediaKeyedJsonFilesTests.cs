using KHost.Domain.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace KHost.UnitTests.Domain.Services;

/// <summary>One JSON file per song, kept for short mode and mixer help.</summary>
public sealed class MediaKeyedJsonFilesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-song-files-{Guid.NewGuid():N}");
    private readonly MediaKeyedJsonFiles<Note> _files;

    public MediaKeyedJsonFilesTests()
        => _files = new(_directory, new JsonSerializerOptions(JsonSerializerDefaults.Web), NullLogger.Instance);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Write_ThenRead_IsTheSame()
    {
        var song = Guid.NewGuid();

        Assert.True(await _files.WriteAsync(song, new Note("War Pigs", 3)));

        Assert.Equal(new Note("War Pigs", 3), _files.Read(song));
        Assert.Equal([Path.Combine(_directory, $"{song:N}.json")], Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Write_Again_ReplacesTheFile_AndLeavesNothingElse()
    {
        var song = Guid.NewGuid();
        await _files.WriteAsync(song, new Note("War Pigs", 3));

        Assert.True(await _files.WriteAsync(song, new Note("Paranoid", 4)));

        Assert.Equal(new Note("Paranoid", 4), _files.Read(song));
        Assert.Equal([Path.Combine(_directory, $"{song:N}.json")], Directory.GetFiles(_directory));
    }

    [Fact]
    public void Read_NoFile_IsNull()
        => Assert.Null(_files.Read(Guid.NewGuid()));

    [Fact]
    public void Read_AHalfWrittenFile_IsNull()
    {
        var song = Guid.NewGuid();
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, $"{song:N}.json"), "{\"title\":");

        Assert.Null(_files.Read(song));
    }

    [Fact]
    public async Task Write_RefusedByTheDisk_IsFalse_AndLeavesNoTemporaryFile()
    {
        // Judged as off Windows, so the refusal is not waited out as a hold.
        BriefFileHolds.AsOnWindows.Value = false;

        var song = Guid.NewGuid();
        var path = Path.Combine(_directory, $"{song:N}.json");
        Directory.CreateDirectory(path);

        Assert.False(await _files.WriteAsync(song, new Note("War Pigs", 3)));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    /// <summary>On Windows a virus scan or the indexer holds the file a moment after a write; the write
    /// waits that out. A folder in the file's place, taken away shortly, stands in for the hold.</summary>
    [Fact]
    public async Task Write_OverAFileHeldForAMoment_LandsOnceItIsLetGo()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var song = Guid.NewGuid();
        var path = Path.Combine(_directory, $"{song:N}.json");
        Directory.CreateDirectory(path);
        var letGo = Task.Run(async () =>
        {
            await Task.Delay(150);
            Directory.Delete(path);
        });

        Assert.True(await _files.WriteAsync(song, new Note("War Pigs", 3)));
        await letGo;

        Assert.Equal(new Note("War Pigs", 3), _files.Read(song));
        Assert.Equal([path], Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Songs_AreTheFilesNamedForAMediaId()
    {
        var song = Guid.NewGuid();
        await _files.WriteAsync(song, new Note("War Pigs", 3));
        File.WriteAllText(Path.Combine(_directory, "notes.json"), "{}");

        Assert.Equal([song], _files.Songs());
    }

    [Fact]
    public void Songs_NoFolderYet_IsEmpty()
        => Assert.Empty(_files.Songs());

    public sealed record Note(string Title, int Count);
}
