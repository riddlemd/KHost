using System.Text.Json;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

/// <summary>A stop fades only for as long as the host asked, since the host waits out that fade and no more.</summary>
public class StreamMediaPlayerStopTests
{
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];

    public StreamMediaPlayerStopTests() => _player.SendToBrowser = _sentToPage.Add;

    [Fact]
    public void Stop_WithNoFade_StopsAtOnce()
    {
        _player.Stop(fadeDuration: null);

        Assert.Equal(0, LastStopFadeMilliseconds());
    }

    [Fact]
    public void Stop_WithAFade_FadesForThatLong()
    {
        _player.Stop(TimeSpan.FromSeconds(2));

        Assert.Equal(2000, LastStopFadeMilliseconds());
    }

    private double LastStopFadeMilliseconds()
    {
        var message = _sentToPage.Last(m =>
            JsonDocument.Parse(m).RootElement.GetProperty("type").GetString() == "stop");

        return JsonDocument.Parse(message).RootElement.GetProperty("fadeMs").GetDouble();
    }
}
