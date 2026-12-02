using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Display;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

/// <summary>Who sings next, and the one place <see cref="UpNextChanged"/> is announced from.</summary>
/// <remarks>Hears everything that can move the list and says so once: the queue, the performances,
/// who is at the mic, and the venue's alias rule. The producers stay unaware of it.</remarks>
public sealed class UpNextService : BaseService, IUpNextService, IStartsWithTheHost, IDisposable
{
    /// <summary>One host action announces from several services in turn — a stop is the playback,
    /// the dequeue and the rotation — and each is a step towards one list, not a list of its own.</summary>
    private static readonly TimeSpan DefaultSettle = TimeSpan.FromMilliseconds(50);

    private readonly IMessageBroker _broker;
    private readonly IVenuesService _venuesService;
    private readonly ISingerQueueService _singerQueue;
    private readonly IPerformanceService _performances;
    private readonly IMediaService _media;
    private readonly SubscriptionSet _subscriptions = new();

    // Resolved on use: playback takes every display provider, and a plugin's display taking this
    // service in its constructor would otherwise close the ring.
    private readonly IServiceProvider _services;

    private readonly TimeSpan _settle;
    private readonly ITimer _settled;
    private readonly Lock _gate = new();
    private bool _owed;
    private bool _draining;

    // What the list last depended on, so a pause, a seek or an unrelated venue edit says nothing.
    private Guid? _singing;
    private bool? _aliasesAllowed;

    private IPlaybackService? Playback => _services.GetService<IPlaybackService>();

    public UpNextService(
        ILogger<UpNextService> logger,
        IMessageBroker broker,
        IVenuesService venuesService,
        ISingerQueueService singerQueue,
        IPerformanceService performances,
        IMediaService media,
        IServiceProvider services,
        TimeProvider time,
        TimeSpan? settle = null)
        : base(logger)
    {
        _broker = broker;
        _venuesService = venuesService;
        _singerQueue = singerQueue;
        _performances = performances;
        _media = media;
        _services = services;
        _settle = settle ?? DefaultSettle;
        _settled = time.CreateTimer(_ => OnSettled(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        _subscriptions.Add(broker.Subscribe<SingerQueueChanged>(_ => Owe()));
        _subscriptions.Add(broker.Subscribe<PerformancesChanged>(_ => Owe()));
        _subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => OnPlaybackChanged()));
        _subscriptions.Add(broker.Subscribe<SelectedVenueChanged>((_, _) => OnSelectedVenueChangedAsync()));
    }

    public async Task<IReadOnlyList<UpNextEntry>> ReadAsync(int count, CancellationToken cancellationToken = default)
    {
        // The singer holding the mic is not up next. Dropped before the count is taken, so a venue
        // asking for three names still gets three.
        var singing = Playback?.CurrentPerformance?.SingerId;

        var singers = _singerQueue.Users
            .Where(singer => singer.Id != singing)
            .Take(count)
            .ToList();

        if (singers.Count == 0)
            return [];

        var aliasesAllowed = (await _venuesService.ReadSelectedVenueAsync())?.Settings.AllowAliases ?? false;
        var queued = await _performances.ReadQueuedAsync();

        // First by queue order, which is the one they are about to sing.
        var nexts = singers
            .Select(singer => queued.FirstOrDefault(performance => performance.SingerId == singer.Id))
            .ToList();

        // Every song in one read: this runs for each component drawing the list, on every change.
        var mediaIds = nexts.OfType<Performance>().Select(performance => performance.MediaId).ToList();
        var songs = mediaIds.Count == 0
            ? []
            : (await _media.ReadManyAsync(mediaIds)).ToDictionary(media => media.Id);

        var entries = new List<UpNextEntry>(singers.Count);

        for (var index = 0; index < singers.Count; index++)
        {
            var singer = singers[index];
            var next = nexts[index];
            var song = next is null ? null : songs.GetValueOrDefault(next.MediaId);
            var title = Blank(song?.Title);

            entries.Add(new UpNextEntry
            {
                Position = index + 1,
                Singer = SingerNames.DisplayedFor(next, singer, aliasesAllowed),

                // A row with no title is no song worth promising; its artist goes with it.
                Title = title,
                Artist = title is null ? null : Blank(song?.Artist),
            });
        }

        return entries;
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        _settled.Dispose();
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void OnPlaybackChanged()
    {
        var singing = Playback?.CurrentPerformance?.SingerId;

        lock (_gate)
        {
            if (singing == _singing) return;
            _singing = singing;
        }

        Owe();
    }

    private async Task OnSelectedVenueChangedAsync()
    {
        bool aliasesAllowed;

        try
        {
            aliasesAllowed = (await _venuesService.ReadSelectedVenueAsync())?.Settings.AllowAliases ?? false;
        }
        catch (Exception ex)
        {
            // Unknown is announced: a list that may have moved is worth a re-read.
            Logger.LogWarning(ex, "Could not read the venue's alias rule");
            Owe();
            return;
        }

        lock (_gate)
        {
            if (aliasesAllowed == _aliasesAllowed) return;
            _aliasesAllowed = aliasesAllowed;
        }

        Owe();
    }

    /// <summary>Owed announcements pile up for the settle window and go out as one.</summary>
    private void Owe()
    {
        lock (_gate)
        {
            _owed = true;

            if (_draining) return;
            _draining = true;
        }

        // Armed on the caller's thread: the window opens at the burst's first step, not when a pool thread gets to it.
        _settled.Change(_settle, Timeout.InfiniteTimeSpan);
    }

    private void OnSettled()
    {
        lock (_gate)
        {
            _owed = false;
        }

        _broker.Announce(new UpNextChanged());

        lock (_gate)
        {
            if (!_owed)
            {
                _draining = false;
                return;
            }
        }

        // Owed while the last went out: it waits a whole window of its own, or it splits the next burst.
        _settled.Change(_settle, Timeout.InfiniteTimeSpan);
    }
}
