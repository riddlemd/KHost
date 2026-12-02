using KHost.Abstractions.Models;
using KHost.Common.Media;

namespace KHost.UnitTests.Common.Media;

// Pairing many files of one folder against one listing must answer exactly as asking the disk
// file by file does, or the importer and the browser disagree with the player.
public class SiblingFilesTests
{
    private static readonly SiblingFiles Folder = new(
    [
        "/songs/SONG.CDG", "/songs/song.mp3", "/songs/song.m4a", "/songs/other.mp3", "/songs/clip.mp4",
    ]);

    [Fact]
    public void FindKaraokeAudio_PairsTheGraphicsWithTheEarliestAudioExtension_WithoutRegardToCase()
        => Assert.Equal("/songs/song.mp3", MediaFormats.FindKaraokeAudio("/songs/SONG.CDG", Folder));

    [Fact]
    public void FindKaraokeAudio_AnswersNothing_WhenNoAudioSharesTheName()
        => Assert.Null(MediaFormats.FindKaraokeAudio("/songs/lonely.cdg", Folder));

    [Fact]
    public void FindKaraokeGraphics_FindsTheCdgBesideTheAudio_WithoutRegardToCase()
        => Assert.Equal("/songs/SONG.CDG", MediaFormats.FindKaraokeGraphics("/songs/song.m4a", Folder));

    [Theory]
    [InlineData("/songs/song.mp3", MediaType.Karaoke)]
    [InlineData("/songs/other.mp3", MediaType.Audio)]
    [InlineData("/songs/SONG.CDG", MediaType.Karaoke)]
    [InlineData("/songs/clip.mp4", MediaType.Video)]
    [InlineData("/songs/card.png", MediaType.Image)]
    public void TypeForFile_OverAListing_AnswersAsItDoesOverTheDisk(string path, MediaType expected)
        => Assert.Equal(expected, MediaFormats.TypeForFile(path, Folder, videoIsKaraoke: false));

    [Fact]
    public void InDirectory_AFolderThatIsNotThere_IsEmpty()
        => Assert.Null(MediaFormats.FindKaraokeAudio(
            "/no/such/folder/song.cdg", SiblingFiles.InDirectory("/no/such/folder")));

    [Fact]
    public void InDirectory_AgreesWithAskingTheDiskFileByFile()
    {
        var folder = Directory.CreateTempSubdirectory("khost-siblings");

        try
        {
            var cdg = Path.Combine(folder.FullName, "Song.cdg");
            var audio = Path.Combine(folder.FullName, "song.FLAC");
            File.WriteAllBytes(cdg, [1]);
            File.WriteAllBytes(audio, [1]);
            var siblings = SiblingFiles.InDirectory(folder.FullName);

            Assert.Equal(MediaFormats.FindKaraokeAudio(cdg), MediaFormats.FindKaraokeAudio(cdg, siblings));
            Assert.Equal(MediaFormats.FindKaraokeGraphics(audio), MediaFormats.FindKaraokeGraphics(audio, siblings));
            Assert.Equal(MediaFormats.IsKaraokeTrack(audio), MediaFormats.IsKaraokeTrack(audio, siblings));
        }
        finally { folder.Delete(recursive: true); }
    }
}
