using System.Text.Json;
using KHost.LocalScreen.SystemAudio;
using Microsoft.Extensions.Logging;

namespace KHost.UnitTests.LocalScreen.SystemAudio;

/// <summary>When the screen listens to this computer's sound: only while the host allows it, the page
/// asks and no song plays; a capture that fails falls back to the page's own motion, never a crash.</summary>
public class SystemAudioFeedTests : IDisposable
{
    private static readonly SystemAudioFormat Stereo48k = new(48000, 2, SystemAudioEncoding.Float32);

    private readonly FakeSystemAudioCapture _capture = new();
    private readonly RecordingLogger _logger = new();
    private readonly List<string> _page = [];
    private readonly SystemAudioFeed _feed;

    public SystemAudioFeedTests()
    {
        // Run in line, so each call has settled by the time it returns.
        _feed = new SystemAudioFeed(_capture, _logger, work => work()) { SendToPage = _page.Add };
    }

    public void Dispose()
    {
        _feed.Dispose();
        GC.SuppressFinalize(this);
    }

    private void AllowedAndAsked()
    {
        _feed.SetAllowed(true);
        _feed.Listen(true);
    }

    private IEnumerable<bool> Availability() => _page
        .Select(m => JsonDocument.Parse(m).RootElement)
        .Where(m => m.GetProperty("type").GetString() == "system-audio")
        .Select(m => m.GetProperty("available").GetBoolean());

    private static byte[] FloatFrames(int frames) => new byte[frames * Stereo48k.BytesPerFrame];

    // ---- Given the host allows it ----

    [Fact]
    public void Listen_WhileAllowed_StartsTheCapture()
    {
        AllowedAndAsked();

        Assert.True(_capture.Running);
    }

    [Fact]
    public void Listen_WhileAllowed_LogsTheDeviceOnce()
    {
        _capture.Device = "Speakers (Realtek)";

        AllowedAndAsked();
        _feed.Listen(true);

        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("Speakers (Realtek)"));
    }

    [Fact]
    public void Listen_AskedTwice_StartsOneCapture()
    {
        AllowedAndAsked();

        _feed.Listen(true);

        Assert.Equal(1, _capture.Starts);
    }

    [Fact]
    public void Listen_LettingGo_StopsTheCapture()
    {
        AllowedAndAsked();

        _feed.Listen(false);

        Assert.False(_capture.Running);
    }

    [Fact]
    public void SetAllowed_TellsThePageItMayAsk()
    {
        _feed.SetAllowed(true);

        Assert.Equal([true], Availability());
    }

    // ---- Given the host does not allow it ----

    [Fact]
    public void Listen_WhileNotAllowed_StartsNothing()
    {
        _feed.Listen(true);

        Assert.Equal(0, _capture.Starts);
    }

    [Fact]
    public void SetAllowed_TurnedOffWhileListening_StopsTheCapture()
    {
        AllowedAndAsked();

        _feed.SetAllowed(false);

        Assert.False(_capture.Running);
    }

    [Fact]
    public void SetAllowed_TurnedOnWhileThePageAsks_StartsTheCapture()
    {
        _feed.Listen(true);

        _feed.SetAllowed(true);

        Assert.True(_capture.Running);
    }

    // ---- Given a song or the page moves ----

    [Fact]
    public void SongPlaying_StopsTheCapture()
    {
        AllowedAndAsked();

        _feed.SongPlaying();

        Assert.False(_capture.Running);
    }

    [Fact]
    public void SongPlaying_ThePageMustAskAgain_BeforeItListensAfterTheSong()
    {
        AllowedAndAsked();
        _feed.SongPlaying();

        _feed.SetAllowed(true);

        Assert.Equal(1, _capture.Starts);
    }

    [Fact]
    public void PageReset_StopsTheCapture()
    {
        AllowedAndAsked();

        _feed.PageReset();

        Assert.False(_capture.Running);
    }

    [Fact]
    public void PageReset_TellsTheNewPageWhatItMayAsk()
    {
        _feed.SetAllowed(true);

        _feed.PageReset();

        Assert.Equal([true, true], Availability());
    }

    // ---- Given this computer cannot be listened to ----

    [Fact]
    public void Listen_OnAComputerThatCannot_StartsNothing()
    {
        using var unsupported = new SystemAudioFeed(new UnsupportedSystemAudioCapture(), _logger, work => work()) { SendToPage = _page.Add };

        unsupported.SetAllowed(true);
        unsupported.Listen(true);

        Assert.False(unsupported.Capturing);
    }

    [Fact]
    public void SetAllowed_OnAComputerThatCannot_TellsThePageItMayNot()
    {
        using var unsupported = new SystemAudioFeed(new UnsupportedSystemAudioCapture(), _logger, work => work()) { SendToPage = _page.Add };

        unsupported.SetAllowed(true);

        Assert.Equal([false], Availability());
    }

    [Fact]
    public void SetAllowed_OnAComputerThatCannot_LogsNothing()
    {
        using var unsupported = new SystemAudioFeed(new UnsupportedSystemAudioCapture(), _logger, work => work());

        unsupported.SetAllowed(true);
        unsupported.Listen(true);

        Assert.Empty(_logger.Entries);
    }

    // ---- Given the capture fails ----

    [Fact]
    public void Listen_WhenTheCaptureCannotStart_TellsThePageItMayNotAsk()
    {
        _capture.StartFailure = new InvalidOperationException("No output device");

        AllowedAndAsked();

        Assert.Equal([true, false], Availability());
    }

    [Fact]
    public void Listen_WhenTheCaptureCannotStart_WarnsOnce()
    {
        _capture.StartFailure = new InvalidOperationException("No output device");
        AllowedAndAsked();
        _capture.ChangeDefaultDevice();

        _feed.Listen(true);

        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public void Listen_WhenTheCaptureCannotStart_DoesNotThrow()
    {
        _capture.StartFailure = new InvalidOperationException("No output device");

        var thrown = Record.Exception(AllowedAndAsked);

        Assert.Null(thrown);
    }

    [Fact]
    public void Failed_AfterSoundArrived_ListensAgain()
    {
        AllowedAndAsked();
        _capture.Deliver(FloatFrames(480), Stereo48k);

        _capture.Fail(new InvalidOperationException("Device invalidated"));

        Assert.Equal((2, true), (_capture.Starts, _capture.Running));
    }

    [Fact]
    public void Failed_BeforeAnySound_GivesUpUntilAnotherDevice()
    {
        AllowedAndAsked();

        _capture.Fail(new InvalidOperationException("Device invalidated"));

        Assert.Equal((1, false), (_capture.Starts, _feed.Available));
    }

    [Fact]
    public void DefaultDeviceChanged_AfterAFailure_TellsThePageItMayAskAgain()
    {
        _capture.StartFailure = new InvalidOperationException("No output device");
        AllowedAndAsked();
        _capture.StartFailure = null;

        _capture.ChangeDefaultDevice();

        Assert.Equal([true, false, true], Availability());
    }

    [Fact]
    public void DefaultDeviceChanged_WhileListening_MovesTheCaptureToIt()
    {
        AllowedAndAsked();

        _capture.ChangeDefaultDevice();

        Assert.Equal((2, true), (_capture.Starts, _capture.Running));
    }

    [Fact]
    public void DefaultDeviceChanged_WhileNotListening_StartsNothing()
    {
        _feed.SetAllowed(true);

        _capture.ChangeDefaultDevice();

        Assert.Equal(0, _capture.Starts);
    }

    // ---- Given sound arrives ----

    [Fact]
    public void DataAvailable_WhileListening_SendsThePageChunks()
    {
        AllowedAndAsked();

        _capture.Deliver(FloatFrames(1920), Stereo48k);

        Assert.Single(_page, m => m.Contains("\"system-audio-chunk\""));
    }

    [Fact]
    public void DataAvailable_AfterLettingGo_SendsNothing()
    {
        AllowedAndAsked();
        _feed.Listen(false);

        _capture.Deliver(FloatFrames(1920), Stereo48k);

        Assert.DoesNotContain(_page, m => m.Contains("\"system-audio-chunk\""));
    }

    // ---- Given the page's messages ----

    [Theory]
    [InlineData("""{"type":"system-audio-listen","listen":true}""", true)]
    [InlineData("""{"type":"system-audio-listen","listen":false}""", false)]
    public void HandlePageMessage_Listen_StartsOrStops(string message, bool running)
    {
        _feed.SetAllowed(true);
        _feed.Listen(!running);

        using var document = JsonDocument.Parse(message);
        _feed.HandlePageMessage(document.RootElement);

        Assert.Equal(running, _capture.Running);
    }

    [Fact]
    public void HandlePageMessage_SomeoneElses_IsNotTaken()
    {
        using var document = JsonDocument.Parse("""{"type":"state","position":0}""");

        Assert.False(_feed.HandlePageMessage(document.RootElement));
    }

    // ---- Given the screen closes ----

    [Fact]
    public void Dispose_StopsAndClosesTheCapture()
    {
        AllowedAndAsked();

        _feed.Dispose();

        Assert.Equal((false, true), (_feed.Capturing, _capture.Disposed));
    }

    internal sealed record LogEntry(LogLevel Level, string Message);

    internal sealed class RecordingLogger : ILogger
    {
        private readonly List<LogEntry> _entries = [];

        public IReadOnlyList<LogEntry> Entries { get { lock (_entries) return [.. _entries]; } }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                lock (_entries) _entries.Add(new LogEntry(logLevel, formatter(state, exception)));
        }
    }
}
