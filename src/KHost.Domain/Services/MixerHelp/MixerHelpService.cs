using System.Collections.Concurrent;
using System.Text.Json;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services.MixerHelp;

/// <summary>A song's mixer help changed: measured, or failed to be; <see cref="Guid.Empty"/> when the
/// Beta switch was flipped. Host-only: not a plugin message.</summary>
public sealed record MixerHelpChanged(Guid MediaId);

/// <summary>Where a song's measurement stands.</summary>
public enum MixerHelpStatus
{
    /// <summary>Not asked for yet, or mixer help is off.</summary>
    Unknown,

    /// <summary>Being measured.</summary>
    Measuring,

    /// <summary>Measured; <see cref="IMixerHelp.AdviceFor"/> answers.</summary>
    Ready,

    /// <summary>Could not be measured (no FFmpeg, nothing the host can open, or the read failed).</summary>
    Unavailable,
}

/// <summary>Measures each singer's song once and suggests music-channel moves at the mixer (Beta:
/// mixer help).</summary>
public interface IMixerHelp
{
    /// <summary>App Settings → Beta → Mixer help. Off: nothing is shown or measured.</summary>
    bool Enabled { get; }

    MixerHelpStatus StatusOf(Guid mediaId);

    /// <summary>The song's moves against tonight's songs; null until it has been measured.</summary>
    MixerAdvice? AdviceFor(Guid mediaId);
}

/// <summary>Measures a song's music track as the room hears it; null when it can't.</summary>
public interface ISongToneReader
{
    Task<SongTone?> MeasureAsync(Media media, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IMixerHelp" />
/// <remarks>Starts with the host and measures each singer's song as it loads, one at a time, keeping
/// the figures in <c>&lt;cache&gt;/mixer-help/&lt;media id&gt;.json</c> so a song is measured once.
/// Break music and ads are never measured or counted. Tonight's songs are held in memory: after a
/// restart the gain compares with every song measured so far until a song plays.</remarks>
public sealed class MixerHelpService : IMixerHelp, IStartsWithTheHost, IDisposable
{
    /// <summary>Bound to <c>Beta</c>, where App Settings writes the switch.</summary>
    public sealed class ServiceOptions
    {
        public const string SectionName = "Beta";

        public bool MixerHelp { get; set; }
    }

    /// <summary>How long one song's measurement may take before it counts as failed, so a renderer
    /// or ffmpeg that hangs can't hold every later song.</summary>
    internal static readonly TimeSpan MeasureDeadline = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly ILogger<MixerHelpService> _logger;
    private readonly IOptionsMonitor<ServiceOptions> _options;
    private readonly ISongToneReader _reader;
    private readonly IMessageBroker _broker;
    private readonly IShowNightClock _night;
    private readonly TimeProvider _time;
    private readonly string _directory;

    // Resolved on use: playback is built from the display providers, and asking for it in the
    // constructor closes a ring.
    private readonly IServiceProvider _services;

    private readonly SubscriptionSet _subscriptions = new();
    private readonly IDisposable? _optionsSubscription;

    private readonly ConcurrentDictionary<Guid, MixerHelpStatus> _status = new();
    private readonly ConcurrentDictionary<Guid, Kept> _kept = new();
    private readonly Lock _gate = new();
    private readonly List<(Guid MediaId, DateTime AtUtc)> _played = [];
    private bool _loadedAll;

    /// <summary>One song at a time: the show's own encode comes first.</summary>
    private readonly SemaphoreSlim _work = new(1, 1);

    /// <param name="directory">Defaults to <c>mixer-help</c> in the cache. A test passes its own.</param>
    public MixerHelpService(
        ILogger<MixerHelpService> logger,
        IOptionsMonitor<ServiceOptions> options,
        ISongToneReader reader,
        IMessageBroker broker,
        IShowNightClock night,
        IServiceProvider services,
        TimeProvider time,
        string? directory = null)
    {
        _logger = logger;
        _options = options;
        _reader = reader;
        _broker = broker;
        _night = night;
        _services = services;
        _time = time;
        _directory = directory ?? Path.Combine(AppPaths.Cache, "mixer-help");

        _subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => OnPlayback()));

        // FFmpeg found or installed: what it was missing for is measured, the song on now at once.
        _subscriptions.Add(broker.Subscribe<FFmpegChanged>(_ =>
        {
            ForgetUnavailable();
            OnPlayback();
        }));

        // Switched on or off: the button shows or goes, and the song on now is measured without
        // waiting for the next. Switching it back on is the host asking again, so a song that
        // could not be measured is tried again too.
        _optionsSubscription = options.OnChange((_, _) =>
        {
            ForgetUnavailable();
            _broker.Announce(new MixerHelpChanged(Guid.Empty));
            OnPlayback();
        });
    }

    public bool Enabled => _options.CurrentValue.MixerHelp;

    public MixerHelpStatus StatusOf(Guid mediaId)
    {
        if (_status.TryGetValue(mediaId, out var status)) return status;

        return Read(mediaId) is not null ? MixerHelpStatus.Ready : MixerHelpStatus.Unknown;
    }

    public MixerAdvice? AdviceFor(Guid mediaId)
    {
        if (!Enabled || Read(mediaId) is not { } kept) return null;

        // Tonight's songs other than this one, each once however often it played.
        List<Guid> tonight;
        lock (_gate)
        {
            tonight = _played
                .Where(p => p.MediaId != mediaId && _night.IsTonight(p.AtUtc))
                .Select(p => p.MediaId)
                .Distinct()
                .ToList();
        }

        var tonightTones = tonight.Select(Read).OfType<Kept>().ToList();
        if (tonightTones.Count > 0)
            return MixerHelpRules.Advise(kept.Tone, MixerBaseline.Tonight, tonightTones.Average(t => t.Lufs), tonightTones.Count);

        LoadAll();
        var library = _kept.Where(k => k.Key != mediaId).Select(k => k.Value).ToList();
        if (library.Count > 0)
            return MixerHelpRules.Advise(kept.Tone, MixerBaseline.Library, library.Average(t => t.Lufs), library.Count);

        return MixerHelpRules.Advise(kept.Tone, MixerBaseline.None, null, 0);
    }

    /// <summary>A singer's song is on: count it for tonight and measure it if it's new.</summary>
    internal void OnPlayback()
    {
        if (!Enabled) return;

        var playback = _services.GetService<IPlaybackService>();
        if (playback is null || playback.IsPlayingAd || playback.CurrentPerformance is null
            || playback.CurrentMedia is not { } media)
            return;

        lock (_gate)
        {
            // PlaybackChanged fires for every pause, seek and tick of state: one entry per song start.
            if (_played.Count == 0 || _played[^1].MediaId != media.Id)
                _played.Add((media.Id, _time.GetUtcNow().UtcDateTime));
        }

        Request(media);
    }

    /// <summary>Lets every song that could not be measured be tried again when it is next on.</summary>
    /// <remarks>Unavailable otherwise holds for the run, so a pause or seek never starts another read.</remarks>
    private void ForgetUnavailable()
    {
        foreach (var entry in _status)
        {
            if (entry.Value == MixerHelpStatus.Unavailable)
                _status.TryRemove(entry);
        }
    }

    private void Request(Media media)
    {
        var status = StatusOf(media.Id);
        if (status is MixerHelpStatus.Measuring or MixerHelpStatus.Unavailable) return;
        // Kept unless the file was replaced by a different one. A file that is gone keeps it: a
        // single-use KaraFun song is deleted once played, and can't be read again anyway.
        if (status == MixerHelpStatus.Ready
            && (!File.Exists(media.FilePath) || Read(media.Id)?.FileLength == LengthOf(media.FilePath)))
            return;

        _status[media.Id] = MixerHelpStatus.Measuring;
        _broker.Announce(new MixerHelpChanged(media.Id));

        Pending = Task.Run(() => MeasureAsync(media), CancellationToken.None);
    }

    /// <summary>The latest measurement started, for a test to wait on.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal async Task MeasureAsync(Media media)
    {
        await _work.WaitAsync();
        try
        {
            var started = _time.GetTimestamp();

            // Waited on as well as told: a renderer may ignore the token.
            using var deadline = new CancellationTokenSource(MeasureDeadline, _time);
            var tone = await _reader.MeasureAsync(media, deadline.Token).WaitAsync(deadline.Token);

            if (tone is null)
            {
                _status[media.Id] = MixerHelpStatus.Unavailable;
            }
            else
            {
                var kept = new Kept(MixerHelpRules.Version, LengthOf(media.FilePath), tone.Lufs, tone.Low, tone.Mid, tone.High,
                    _time.GetUtcNow().UtcDateTime);
                Write(media.Id, kept);
                _status[media.Id] = MixerHelpStatus.Ready;

                _logger.LogInformation(
                    "Measured '{Title}' for mixer help in {Elapsed} ms: {Lufs:0.0} LUFS, low {Low:0.0}, mid {Mid:0.0}, high {High:0.0} dB",
                    media.Title, (int)_time.GetElapsedTime(started).TotalMilliseconds, tone.Lufs, tone.Low, tone.Mid, tone.High);
            }
        }
        catch (Exception ex)
        {
            // Decoration: the song plays the same either way.
            _logger.LogWarning(ex, "Could not measure '{Title}' for mixer help", media.Title);
            _status[media.Id] = MixerHelpStatus.Unavailable;
        }
        finally
        {
            _work.Release();
        }

        _broker.Announce(new MixerHelpChanged(media.Id));
    }

    private Kept? Read(Guid mediaId)
    {
        if (_kept.TryGetValue(mediaId, out var held)) return held;

        var kept = ReadFile(PathOf(mediaId));
        if (kept is not null) _kept[mediaId] = kept;

        return kept;
    }

    private Kept? ReadFile(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            // A measurement taken by older rules is taken again.
            return JsonSerializer.Deserialize<Kept>(File.ReadAllText(path), Json) is { Version: MixerHelpRules.Version } kept
                ? kept
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read the mixer help kept at {Path}; the song will be measured again", path);
            return null;
        }
    }

    /// <summary>Every song measured so far, for the gain before tonight's first song.</summary>
    private void LoadAll()
    {
        if (_loadedAll || !Directory.Exists(_directory)) return;

        foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) || _kept.ContainsKey(id)) continue;
            if (ReadFile(path) is { } kept) _kept[id] = kept;
        }

        _loadedAll = true;
    }

    private void Write(Guid mediaId, Kept kept)
    {
        _kept[mediaId] = kept;

        try
        {
            Directory.CreateDirectory(_directory);
            var path = PathOf(mediaId);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(kept, Json));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still held for this run; measured again next time.
            _logger.LogWarning(ex, "Could not keep the mixer help for media {MediaId}", mediaId);
        }
    }

    private string PathOf(Guid mediaId) => Path.Combine(_directory, $"{mediaId:N}.json");

    private static long LengthOf(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (IOException) { return 0; }
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        _optionsSubscription?.Dispose();
    }

    /// <summary>One song's measurement, as kept in its file.</summary>
    /// <param name="FileLength">The song file's size when measured: a different file is measured again.</param>
    private sealed record Kept(int Version, long FileLength, double Lufs, double Low, double Mid, double High, DateTime MeasuredUtc)
    {
        public SongTone Tone => new(Lufs, Low, Mid, High);
    }
}
