using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services.SilentIntros;

/// <summary>Where a song should start so a silent intro does not leave the screens looking stuck.</summary>
public interface ISilentIntros
{
    /// <summary>The point to open <paramref name="media"/> at: zero when turned off, not yet measured,
    /// or there is no silence worth cutting.</summary>
    Task<TimeSpan> StartForAsync(Media media, CancellationToken cancellationToken = default);
}

/// <summary>Reads how far into a song its sound starts.</summary>
public interface ISilentIntroReader
{
    /// <summary>Seconds of silence at the song's start; zero when it starts at once; null when it is
    /// silent for all of what was read. Throws when the song can't be read just now.</summary>
    Task<double?> SoundStartsAtAsync(Media media, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISilentIntros" />
/// <remarks>
/// <para>Each song is measured once, in the background, ahead of its turn: every queued song that is
/// ready is measured when the queue or the downloads change. A song loaded before it was measured
/// plays from the top, and is measured for next time; nothing waits on ffmpeg while the room does.</para>
/// <para>Kept in <c>silent-intros</c> in the cache, one file per song, with the song file's size: a
/// different file is measured again. Only the silence is kept; the run-up before the words is worked
/// out when the song loads, so a change to the lead-in grace applies at once.</para>
/// </remarks>
public sealed class SilentIntroService : ISilentIntros, IStartsWithTheHost, IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>How long one song may take to read before it is given up on for now.</summary>
    internal static readonly TimeSpan MeasureDeadline = TimeSpan.FromMinutes(2);

    private readonly ILogger<SilentIntroService> _logger;
    private readonly IOptionsMonitor<PlaybackService.ServiceOptions> _options;
    private readonly ISilentIntroReader _reader;
    private readonly ISongTiming _timing;
    private readonly IServiceProvider _services;
    private readonly MediaKeyedJsonFiles<Kept> _files;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Kept> _kept = new();

    // One song at a time, behind the show's own encode; the last sweep started, for tests to wait on.
    private readonly SemaphoreSlim _work = new(1, 1);
    private readonly Lock _gate = new();
    private Task _pending = Task.CompletedTask;

    /// <param name="directory">Defaults to <c>silent-intros</c> in the cache. A test passes its own.</param>
    public SilentIntroService(
        ILogger<SilentIntroService> logger,
        IOptionsMonitor<PlaybackService.ServiceOptions> options,
        ISilentIntroReader reader,
        ISongTiming timing,
        IMessageBroker broker,
        IServiceProvider services,
        string? directory = null)
    {
        _logger = logger;
        _options = options;
        _reader = reader;
        _timing = timing;
        _services = services;
        _files = new(directory ?? Path.Combine(KHost.Common.Storage.AppPaths.Cache, "silent-intros"), Json, logger);

        _subscriptions.Add(broker.Subscribe<KHost.Abstractions.Messaging.Messages.PerformancesChanged>(_ => MeasureQueued()));
        _subscriptions.Add(broker.Subscribe<KHost.Abstractions.Messaging.Messages.DownloadsChanged>(_ => MeasureQueued()));
    }

    public async Task<TimeSpan> StartForAsync(Media media, CancellationToken cancellationToken = default)
    {
        var options = _options.CurrentValue;
        if (!options.TrimSilentIntros) return TimeSpan.Zero;

        if (Read(media) is not { } kept)
        {
            Queue(() => MeasureAsync(media));
            return TimeSpan.Zero;
        }

        if (kept.SoundStartsAt is not { } silence || silence <= 0) return TimeSpan.Zero;

        var start = SilentIntroRules.StartAt(silence, await FirstWordsAtAsync(media, cancellationToken), options.LeadInGraceSeconds);
        if (start > 0)
            _logger.LogInformation("Opening '{Title}' at {Start:0.0} s: its first {Silence:0.0} s are silent", media.Title, start, kept.SoundStartsAt);

        return TimeSpan.FromSeconds(start);
    }

    /// <summary>The first words as the song's own timing places them; null when it has none the host
    /// draws, or they can't be read just now.</summary>
    private async Task<double?> FirstWordsAtAsync(Media media, CancellationToken cancellationToken)
    {
        try
        {
            if (await _timing.GetTimingAsWrittenAsync(media.FilePath, cancellationToken) is not { Pages.Count: > 0 } lyrics)
                return null;

            var syllables = lyrics.Pages.SelectMany(page => page.Lines).SelectMany(line => line.Syllables).ToList();
            return syllables.Count > 0 ? syllables.Min(s => s.StartSeconds) : lyrics.Pages.Min(page => page.ShowFromSeconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Silent intro: the words of '{Title}' could not be read; the run-up is kept before its music", media.Title);
            return null;
        }
    }

    /// <summary>Measures <paramref name="media"/> unless it already is. Never throws: a song that
    /// can't be read now is tried again the next time it is asked about.</summary>
    internal async Task MeasureAsync(Media media)
    {
        await _work.WaitAsync();
        try
        {
            if (Read(media) is not null) return;

            using var deadline = new CancellationTokenSource(MeasureDeadline);
            var soundStartsAt = await _reader.SoundStartsAtAsync(media, deadline.Token).WaitAsync(deadline.Token);

            var kept = new Kept(SilentIntroRules.Version, LengthOf(media.FilePath), soundStartsAt, DateTime.UtcNow);
            _kept[media.Id] = kept;
            _files.Write(media.Id, kept);

            _logger.LogInformation("Silent intro: '{Title}' measured, its sound starts at {Start} s", media.Title, soundStartsAt?.ToString("0.0") ?? "(silent throughout)");
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "Silent intro: '{Title}' could not be measured now; it plays from the top", media.Title);
        }
        finally
        {
            _work.Release();
        }
    }

    /// <summary>Every queued song that is ready and not yet measured.</summary>
    private void MeasureQueued() => Queue(async () =>
    {
        if (!_options.CurrentValue.TrimSilentIntros) return;

        var performances = _services.GetService(typeof(KHost.Abstractions.Services.IPerformanceService)) as KHost.Abstractions.Services.IPerformanceService;
        var library = _services.GetService(typeof(KHost.Abstractions.Services.IMediaService)) as KHost.Abstractions.Services.IMediaService;
        if (performances is null || library is null) return;

        foreach (var mediaId in (await performances.ReadQueuedAsync()).Select(p => p.MediaId).Distinct().ToList())
        {
            if (_kept.ContainsKey(mediaId)) continue;
            if (await library.ReadAsync(mediaId) is not { Status: MediaStatus.Ready } media) continue;

            await MeasureAsync(media);
        }
    });

    private void Queue(Func<Task> work)
    {
        lock (_gate)
            _pending = _pending.ContinueWith(_ => SafelyAsync(work), TaskScheduler.Default).Unwrap();
    }

    private async Task SafelyAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { _logger.LogWarning(ex, "Silent intro: measuring the queue failed"); }
    }

    /// <summary>Completes once the measuring started so far is done.</summary>
    internal Task SettledAsync()
    {
        lock (_gate) return _pending;
    }

    /// <summary>The song's measurement when it was taken from this file, by these rules.</summary>
    private Kept? Read(Media media)
    {
        var length = LengthOf(media.FilePath);

        if (!_kept.TryGetValue(media.Id, out var kept) && _files.Read(media.Id) is { } stored)
            _kept[media.Id] = kept = stored;

        if (kept is { Version: SilentIntroRules.Version } && kept.FileLength == length) return kept;

        _kept.TryRemove(media.Id, out _);
        return null;
    }

    private static long LengthOf(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (IOException) { return 0; }
    }

    public void Dispose() => _subscriptions.Dispose();

    /// <param name="FileLength">The song file's size when measured: a different file is measured again.</param>
    /// <param name="SoundStartsAt">Seconds of silence it opens with; null when silent throughout what was read.</param>
    internal sealed record Kept(int Version, long FileLength, double? SoundStartsAt, DateTime MeasuredUtc);
}
