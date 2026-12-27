using System.Threading.Channels;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Models;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.NightLog;

/// <summary>A night log event was written; an open Night log re-reads.</summary>
public sealed record NightLogChanged;

/// <summary>What happened during the show, kept in the database a night at a time: songs sung and
/// stopped, singers joining and leaving, queue changes, tips, break music, ads and problems.</summary>
/// <remarks>Host-only. Every night is kept; the console shows only tonight's
/// (<see cref="ReadTonightAsync"/>). Older nights (<see cref="ReadNightAsync"/>) and the CSV export
/// (<see cref="NightLogCsv"/>) are kept for a later paid tier and not offered in the console yet.</remarks>
public interface INightLog
{
    /// <summary>Writes an event in the background. Never throws and never waits on the database:
    /// the caller is a queue change or a song's end, which a log must not slow or fail. Blank names,
    /// song details, the venue and the time are filled in on the way.</summary>
    void Record(NightEvent nightEvent);

    /// <summary>Inside the returned scope, a singer leaving or being moved up or down is recorded as
    /// <paramref name="recordAs"/> instead (null: not recorded): the idle-singer sweep removes
    /// singers through the same call as the host, a song's load moves its singer to the top, and Skip
    /// writes its own event for the move or removal it makes.</summary>
    IDisposable Scope(NightEventKind? recordAs);

    /// <summary>Tonight's events so far, oldest first, by the show night's cut-off
    /// (<see cref="IShowNightClock"/>). Waits for events still being written.</summary>
    Task<IReadOnlyList<NightEvent>> ReadTonightAsync();

    /// <summary>A past night's events, from <paramref name="nightStartedAtUtc"/> for one day.</summary>
    /// <remarks>Not offered in the console: kept for the paid tier.</remarks>
    Task<IReadOnlyList<NightEvent>> ReadNightAsync(DateTime nightStartedAtUtc);

    /// <summary>Returns once every event recorded before the call has been written.</summary>
    Task FlushAsync();
}

/// <inheritdoc cref="INightLog" />
public sealed class NightLogService : INightLog, IStartsWithTheHost, IDisposable
{
    private readonly Channel<Item> _items = Channel.CreateUnbounded<Item>(new UnboundedChannelOptions { SingleReader = true });
    private readonly INightEventsRepository _repository;
    private readonly IUsersRepository _users;
    private readonly IMediaRepository _media;
    private readonly IPerformancesRepository _performances;
    private readonly IMessageBroker _broker;
    private readonly TimeProvider _time;
    private readonly IServiceProvider _services;
    private readonly ILogger<NightLogService> _logger;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly AsyncLocal<ScopeFrame?> _scope = new();
    private readonly Task _writer;

    // The break music track last written, so a pause and resume of the same track is not a new one.
    private readonly object _trackGate = new();
    private (string Title, string Artist)? _lastTrack;

    /// <param name="services">Resolved on use (venues, the show night, break music): each of those
    /// reaches services that record here, so taking them up front closes a ring.</param>
    public NightLogService(
        INightEventsRepository repository,
        IUsersRepository users,
        IMediaRepository media,
        IPerformancesRepository performances,
        IMessageBroker broker,
        TimeProvider time,
        IServiceProvider services,
        ILogger<NightLogService> logger)
    {
        _repository = repository;
        _users = users;
        _media = media;
        _performances = performances;
        _broker = broker;
        _time = time;
        _services = services;
        _logger = logger;

        _subscriptions.Add(broker.Subscribe<SingerMovedUpByHost>(moved =>
            Record(new NightEvent { Kind = NightEventKind.SingerMovedUp, SingerId = moved.SingerId, Places = moved.Places })));
        _subscriptions.Add(broker.Subscribe<TipEntered>(tip =>
            Record(new NightEvent { Kind = NightEventKind.Tip, SingerId = tip.SingerId, AmountInCents = tip.AmountInCents })));
        _subscriptions.Add(broker.Subscribe<BreakMusicChanged>(_ => NoteBreakMusic()));

        _writer = Task.Run(WriteAsync);

        Record(new NightEvent { Kind = NightEventKind.AppStarted });
    }

    public void Record(NightEvent nightEvent)
    {
        try
        {
            if (_scope.Value is { } frame && IsQueueMove(nightEvent.Kind))
            {
                if (frame.RecordAs is not { } kind) return;
                nightEvent.Kind = kind;
            }

            if (nightEvent.OccurredAt == default)
                nightEvent.OccurredAt = _time.GetUtcNow().UtcDateTime;

            _items.Writer.TryWrite(new Item(nightEvent, null));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record a {Kind} night log event", nightEvent.Kind);
        }
    }

    /// <summary>The kinds a <see cref="Scope"/> may rename or drop.</summary>
    private static bool IsQueueMove(NightEventKind kind) => kind is NightEventKind.SingerLeft or NightEventKind.SingerMovedUp or NightEventKind.SingerMovedDown;

    public IDisposable Scope(NightEventKind? recordAs)
    {
        var outer = _scope.Value;
        _scope.Value = new ScopeFrame(recordAs);

        return new ScopeExit(() => _scope.Value = outer);
    }

    public async Task<IReadOnlyList<NightEvent>> ReadTonightAsync()
    {
        await FlushAsync();

        var start = _services.GetService<IShowNightClock>()?.TonightStartedAtUtc()
            ?? _time.GetUtcNow().UtcDateTime.AddDays(-1);

        return await _repository.ReadBetweenAsync(start, start.AddDays(1));
    }

    public async Task<IReadOnlyList<NightEvent>> ReadNightAsync(DateTime nightStartedAtUtc)
    {
        await FlushAsync();

        return await _repository.ReadBetweenAsync(nightStartedAtUtc, nightStartedAtUtc.AddDays(1));
    }

    public Task FlushAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // A writer already closed (disposed) has nothing left to wait for.
        return _items.Writer.TryWrite(new Item(null, done)) ? done.Task : Task.CompletedTask;
    }

    /// <summary>A new track while break music plays; a pause, resume or stop is not one.</summary>
    private void NoteBreakMusic()
    {
        if (_services.GetService<IBreakMusicService>() is not { State: BreakMusicState.Playing, CurrentTrack: { } track })
            return;

        var key = (track.Title, track.Artist);
        lock (_trackGate)
        {
            if (_lastTrack == key) return;
            _lastTrack = key;
        }

        Record(new NightEvent
        {
            Kind = NightEventKind.BreakMusicTrack,
            MediaId = track.MediaId,
            SongTitle = track.Title,
            SongArtist = string.IsNullOrWhiteSpace(track.Artist) ? null : track.Artist,
            SongSeconds = track.Duration is { } length ? (int)length.TotalSeconds : null,
            Note = _services.GetService<IBreakMusicService>()?.ActiveProvider?.SourceName,
        });
    }

    private async Task WriteAsync()
    {
        await foreach (var item in _items.Reader.ReadAllAsync())
        {
            if (item.Event is { } nightEvent)
            {
                try
                {
                    await FillInAsync(nightEvent);
                    await _repository.AddAsync(nightEvent);
                    _broker.Announce(new NightLogChanged());
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not write a {Kind} night log event", nightEvent.Kind);
                }
            }

            item.Done?.TrySetResult();
        }
    }

    /// <summary>What the caller left blank: the venue, the singer's name, the song, whether a
    /// joining singer has ever sung. Each read on its own, so one failing leaves the rest.</summary>
    private async Task FillInAsync(NightEvent nightEvent)
    {
        nightEvent.VenueId ??= _services.GetService<IVenuesService>()?.SelectedVenueId;

        // A failed download is about whoever queued it.
        if (nightEvent is { Kind: NightEventKind.DownloadFailed, SingerId: null, MediaId: { } failed })
            nightEvent.SingerId = await TryAsync(async () => (await _performances.ReadQueuedAsync()).FirstOrDefault(p => p.MediaId == failed)?.SingerId);

        if (nightEvent.SingerId is { } singerId)
        {
            if (string.IsNullOrWhiteSpace(nightEvent.SingerName))
                nightEvent.SingerName = await TryAsync(async () => (await _users.ReadManyAsync([singerId])).FirstOrDefault()?.Name);

            if (nightEvent.Kind == NightEventKind.SingerJoined)
                nightEvent.FirstTime = await TryAsync(async () => (await _performances.ReadLastSungBySingersAsync([singerId])).Count == 0);
        }

        if (nightEvent.MediaId is { } mediaId && string.IsNullOrWhiteSpace(nightEvent.SongTitle))
        {
            var media = await TryAsync(async () => (await _media.ReadManyAsync([mediaId])).FirstOrDefault());
            if (media is not null)
            {
                nightEvent.SongTitle = media.Title;
                nightEvent.SongArtist ??= string.IsNullOrWhiteSpace(media.Artist) ? null : media.Artist;
                nightEvent.SongSeconds ??= media.Duration is { } length ? (int)length.TotalSeconds : null;
            }
        }

        nightEvent.SingerName = Clip(nightEvent.SingerName, 255);
        nightEvent.SongTitle = Clip(nightEvent.SongTitle, 500);
        nightEvent.SongArtist = Clip(nightEvent.SongArtist, 500);
        nightEvent.Note = Clip(nightEvent.Note, 1000);
    }

    private static string? Clip(string? text, int max) => text is { Length: var n } && n > max ? text[..max] : text;

    private async Task<T?> TryAsync<T>(Func<Task<T?>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A night log detail could not be read; writing the event without it");
            return default;
        }
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        _items.Writer.TryComplete();
    }

    private sealed record Item(NightEvent? Event, TaskCompletionSource? Done);

    private sealed record ScopeFrame(NightEventKind? RecordAs);

    private sealed class ScopeExit(Action exit) : IDisposable
    {
        private Action? _exit = exit;

        public void Dispose() => Interlocked.Exchange(ref _exit, null)?.Invoke();
    }
}
