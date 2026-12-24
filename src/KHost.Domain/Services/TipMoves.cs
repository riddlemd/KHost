using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.Domain.Services;

/// <summary>The host moved a singer up the queue by hand (▲, drag, keyboard). Rotation, joining and
/// leaving never send it. Host-only: not a plugin message.</summary>
public sealed record SingerMovedUpByHost(Guid SingerId, int Places);

/// <summary>A tip was entered for a singer (never sent for an edit to an old one).</summary>
public sealed record TipEntered(Guid SingerId, int AmountInCents);

/// <summary>Which singers' marks changed; the queue redraws.</summary>
public sealed record TipMovesChanged;

/// <summary>Why a singer sits where they do: moved up by the host around the time a tip was entered.</summary>
/// <param name="Places">How far they were moved up.</param>
/// <param name="AmountInCents">The tip, or tips, entered around that move.</param>
/// <param name="TipAt">When the (latest) tip was entered.</param>
public sealed record TipMove(int Places, int AmountInCents, DateTimeOffset TipAt);

/// <summary>Marks a singer "moved up for a tip" when the host moves them up and a tip for them is
/// entered within <see cref="TipMoves.Window"/> of each other, in either order. Tonight only: the
/// mark goes when they start singing, leave the queue, the host clears it, or the night ends
/// (<see cref="IShowNightClock"/>).</summary>
public interface ITipMoves
{
    TipMove? For(Guid singerId);

    void Clear(Guid singerId);
}

public sealed class TipMoves : ITipMoves, IStartsWithTheHost, IDisposable
{
    /// <summary>How far apart the move and the tip may be and still count as one.</summary>
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    private readonly IMessageBroker _broker;
    private readonly ISingerQueueService _queue;
    private readonly IShowNightClock _showNight;
    private readonly TimeProvider _time;
    private readonly SubscriptionSet _subscriptions = new();
    private readonly object _gate = new();

    // The latest run of moves up and of tips per singer, each kept while its last one is within the
    // window: three presses of ▲ are one move up three places, two tips one total.
    private readonly Dictionary<Guid, Recent> _moves = [];
    private readonly Dictionary<Guid, Recent> _tips = [];
    private readonly Dictionary<Guid, TipMove> _marks = [];

    // Resolved on use: playback is built from the display providers, which reach the queue.
    private readonly IServiceProvider _services;
    private readonly INightLog? _nightLog;
    private IPlaybackService? Playback => _services.GetService<IPlaybackService>();

    public TipMoves(IMessageBroker broker, ISingerQueueService queue, IShowNightClock showNight,
        IServiceProvider services, TimeProvider time, INightLog? nightLog = null)
    {
        _nightLog = nightLog;
        _broker = broker;
        _queue = queue;
        _showNight = showNight;
        _services = services;
        _time = time;

        _subscriptions.Add(broker.Subscribe<SingerMovedUpByHost>(m => MovedUp(m.SingerId, m.Places)));
        _subscriptions.Add(broker.Subscribe<TipEntered>(m => Tipped(m.SingerId, m.AmountInCents)));
        _subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => Tidy()));
        _subscriptions.Add(broker.Subscribe<SingerQueueChanged>(_ => Tidy()));
    }

    /// <summary>Null for a mark from a past night too, before the next tidy takes it off.</summary>
    public TipMove? For(Guid singerId)
    {
        TipMove? mark;
        lock (_gate) mark = _marks.GetValueOrDefault(singerId);

        return mark is not null && Tonight(mark.TipAt) ? mark : null;
    }

    /// <summary>Takes the mark off, and forgets the move and tip behind it so they can't pair again.</summary>
    public void Clear(Guid singerId)
    {
        bool had;
        lock (_gate)
        {
            had = _marks.Remove(singerId);
            _moves.Remove(singerId);
            _tips.Remove(singerId);
        }

        if (had) Announce();
    }

    internal void MovedUp(Guid singerId, int places)
    {
        if (places <= 0) return;
        Note(_moves, singerId, places);
    }

    internal void Tipped(Guid singerId, int amountInCents) => Note(_tips, singerId, amountInCents);

    private void Note(Dictionary<Guid, Recent> runs, Guid singerId, int amount)
    {
        var onTheMic = OnTheMic(singerId);

        bool marked;
        TipMove? mark = null;
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            runs[singerId] = runs.TryGetValue(singerId, out var run) && Fresh(run, now)
                ? new Recent(run.Total + amount, now)
                : new Recent(amount, now);

            // Still noted, so a tip mid-song can pair with a move up after it.
            marked = !onTheMic
                  && _moves.TryGetValue(singerId, out var move) && Fresh(move, now)
                  && _tips.TryGetValue(singerId, out var tip) && Fresh(tip, now);

            if (marked)
                _marks[singerId] = mark = new TipMove(_moves[singerId].Total, _tips[singerId].Total, _tips[singerId].At);
        }

        if (mark is not null)
        {
            _nightLog?.Record(new NightEvent
            {
                Kind = NightEventKind.MovedUpForTip, SingerId = singerId, Places = mark.Places, AmountInCents = mark.AmountInCents,
            });
            Announce();
        }
    }

    /// <summary>Within the window, and on tonight's side of the cut-off.</summary>
    private bool Fresh(Recent run, DateTimeOffset now) => now - run.At <= Window && Tonight(run.At);

    private bool Tonight(DateTimeOffset at) => _showNight.IsTonight(at.UtcDateTime);

    /// <summary>Whether their song has started and not ended (playing, paused or fading out). The mark
    /// goes when they start singing, so a singer on the mic never gains one: it would outlive the song.</summary>
    private bool OnTheMic(Guid singerId)
    {
        var playback = Playback;

        return playback?.CurrentPerformance?.SingerId == singerId
            && playback.State is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Stopping;
    }

    /// <summary>Takes the mark off anyone now singing or no longer in the queue, and any from a past night.</summary>
    internal void Tidy()
    {
        var playback = Playback;
        var singing = playback?.State == PlaybackState.Playing ? playback.CurrentPerformance?.SingerId : null;
        var waiting = _queue.Users.Select(u => u.Id).ToHashSet();

        List<Guid> gone;
        lock (_gate)
        {
            gone = [.. _marks.Where(m => m.Key == singing || !waiting.Contains(m.Key) || !Tonight(m.Value.TipAt))
                .Select(m => m.Key)];
            foreach (var id in gone)
            {
                _marks.Remove(id);
                _moves.Remove(id);
                _tips.Remove(id);
            }
        }

        if (gone.Count > 0) Announce();
    }

    private void Announce() => _broker.Announce(new TipMovesChanged());

    public void Dispose() => _subscriptions.Dispose();

    private readonly record struct Recent(int Total, DateTimeOffset At);
}
