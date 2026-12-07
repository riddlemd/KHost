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
    public void Write_ThenRead_IsTheSame()
    {
        var song = Guid.NewGuid();

        Assert.True(_files.Write(song, new Note("War Pigs", 3)));

        Assert.Equal(new Note("War Pigs", 3), _files.Read(song));
        Assert.True(File.Exists(Path.Combine(_directory, $"{song:N}.json")));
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
    public void Write_RefusedByTheDisk_IsFalse_AndLeavesNoTemporaryFile()
    {
        var song = Guid.NewGuid();
        var path = Path.Combine(_directory, $"{song:N}.json");
        Directory.CreateDirectory(path);

        Assert.False(_files.Write(song, new Note("War Pigs", 3)));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Songs_AreTheFilesNamedForAMediaId()
    {
        var song = Guid.NewGuid();
        _files.Write(song, new Note("War Pigs", 3));
        File.WriteAllText(Path.Combine(_directory, "notes.json"), "{}");

        Assert.Equal([song], _files.Songs());
    }

    [Fact]
    public void Songs_NoFolderYet_IsEmpty()
        => Assert.Empty(_files.Songs());

    public sealed record Note(string Title, int Count);
}
