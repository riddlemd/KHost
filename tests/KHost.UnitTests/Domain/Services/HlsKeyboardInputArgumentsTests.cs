using KHost.Abstractions.Models;
using KHost.Domain.Services;
using KHost.Domain.Services.BurnIn;

namespace KHost.UnitTests.Domain.Services;

/// <summary>Every song encode turns ffmpeg's keyboard handling off: run from a terminal, it would
/// otherwise read keys meant for the shell (a "q" ends the song's stream early) and leave the
/// terminal without echo when the encode is killed.</summary>
public class HlsKeyboardInputArgumentsTests
{
    private static readonly StemInput[] Stems = [new("/s/music.ogg", AudioTrackRole.Music, 100)];

    public static TheoryData<string, string> Encodes => new()
    {
        { "song", HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2)) },
        { "song from a seek", HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.FromSeconds(41), 2, 10, 2)) },
        { "song with burned-in words", HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { BurnIn = new BurnInOverlay(1280, 720, 30, BurnInBase.SourceVideo) }) },
        { "stem mix", HlsArguments.BuildStemArguments(Stems, TimeSpan.Zero, 0, 0, 2) },
        { "stem mix from a seek", HlsArguments.BuildStemArguments(Stems, TimeSpan.FromSeconds(12), 0, 0, 2) },
    };

    [Theory]
    [MemberData(nameof(Encodes))]
    public void TheEncode_IgnoresTheKeyboard(string encode, string arguments)
    {
        Assert.True(arguments.StartsWith("-hide_banner -nostdin -loglevel error ", StringComparison.Ordinal),
            $"The {encode} encode reads the keyboard: {arguments}");
    }
}
