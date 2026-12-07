using KHost.UserInterface.Endpoints;

namespace KHost.UnitTests.UserInterface.Endpoints;

public class SoundBoardEndpointsTests
{
    /// <summary>A library clip is served as the same type a sound pack's clip of that kind is.</summary>
    [Theory]
    [InlineData("clip.mp3", "audio/mpeg")]
    [InlineData("clip.M4A", "audio/mp4")]
    [InlineData("clip.aac", "audio/aac")]
    [InlineData("clip.flac", "audio/flac")]
    [InlineData("clip.wav", "audio/wav")]
    [InlineData("clip.ogg", "audio/ogg")]
    [InlineData("clip.opus", "audio/ogg")]
    [InlineData("clip.wma", "audio/x-ms-wma")]
    [InlineData("clip.xyz", "application/octet-stream")]
    public void ContentTypeFor_NamesTheAudioType(string file, string expected)
        => Assert.Equal(expected, SoundBoardEndpoints.ContentTypeFor(file));
}
