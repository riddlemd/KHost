using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services;

/// <summary>A singer's skip count changed; the queue and Now Playing redraw. Host-only: not a plugin message.</summary>
public sealed record SingerSkipsChanged;

/// <summary>What one press of Skip did.</summary>
/// <param name="Singer">Who was skipped.</param>
/// <param name="SkipNumber">Their skip count after this one: 1 for a first skip.</param>
/// <param name="Step">The venue's step it took.</param>
/// <param name="Behind">For <see cref="SkipStepKind.BehindFirstWhoHasNotSung"/>, whom they went behind;
/// null when nobody behind them was still to sing, so they went to the end.</param>
/// <param name="Places">How many places down they went (0 when removed or already last).</param>
public sealed record SkipOutcome(KHostUser Singer, int SkipNumber, SkipStep Step, KHostUser? Behind, int Places);

/// <summary>Skip, beside Play next: moves the singer up next down the queue, or takes them out,
/// by the venue's <see cref="Venue.VenueSettings.SkipSteps"/> (<see cref="SkipStepRules"/>) and how many times they have been
/// skipped since they last sang.</summary>
/// <remarks>The count is held in memory only: closing KHost forgets it, and it starts again from
/// zero when the singer's song starts playing. Leaving the queue keeps it, so a singer removed and
/// added back the same run carries on where they were. Host-only: not a plugin contract.</remarks>
public interface ISingerSkips
{
    /// <summary>How many times the singer has been skipped since they last sang.</summary>
    int CountFor(Guid singerId);

    /// <summary>The step the singer's next skip would take at the selected venue.</summary>
    Task<SkipStep> NextStepForAsync(Guid singerId);

    /// <summary>Skips the singer at the top of the queue. Null when nobody is behind them or the top
    /// slot is locked (their song is up): nothing moved and nothing was counted.</summary>
    Task<SkipOutcome?> SkipTopSingerAsync();
}

/// <inheritdoc cref="ISingerSkips" />
public sealed class SingerSkips : ISingerSkips, IStartsWithTheHost, IDisposable
{
    private readonly IMessageBroker _broker;
    private readonly ISingerQueueService _queue;
    private readonly IVenuesService _venues;
    private readonly IPerformanceService _performances;
    private readonly IShowNightClock _night;
    private readonly IServiceProvider _services;
    private readonly ILogger<SingerSkips> _logger;
    private readonly IDisposable _subscription;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, int> _counts = [];
    private readonly SemaphoreSlim _skipping = new(1, 1);

    public SingerSkips(IMessageBroker broker, ISingerQueueService queue, IVenuesService venues,
        IPerformanceService performances, IShowNightClock night, IServiceProvider services, ILogger<SingerSkips> logger)
    {
        _broker = broker;
        _queue = queue;
        _venues = venues;
        _performances = performances;
        _night = night;
        _services = services;
        _logger = logger;
        _subscription = broker.Subscribe<PlaybackChanged>(_ => ForgetWhoIsSinging());
    }

    // Resolved on use: playback is built from the display providers, which reach the queue.
    private IPlaybackService? Playback => _services.GetService<IPlaybackService>();

    private INightLog? NightLog => _services.GetService<INightLog>();

    public int CountFor(Guid singerId)
    {
        lock (_gate) return _counts.GetValueOrDefault(singerId);
    }

    public async Task<SkipStep> NextStepForAsync(Guid singerId)
        => SkipStepRules.StepFor(await ReadStepsAsync(), CountFor(singerId) + 1);

    public async Task<SkipOutcome?> SkipTopSingerAsync()
    {
        await _skipping.WaitAsync();
        try
        {
            // The top singer is on the mic while the slot is locked: nothing to skip, and no count.
            if (_queue.IsTopSlotLocked || _queue.Users is not [var singer, _, ..] users) return null;

            var number = CountFor(singer.Id) + 1;
            var step = SkipStepRules.StepFor(await ReadStepsAsync(), number);
            var last = users.Count - 1;

            KHostUser? behind = null;
            var target = step.Kind switch
            {
                SkipStepKind.Places => Math.Min(Math.Clamp(step.Places, 1, 5), last),
                SkipStepKind.ToEnd => last,
                _ => last,
            };

            if (step.Kind == SkipStepKind.BehindFirstWhoHasNotSung)
            {
                var rest = users.Skip(1).ToList();
                var sung = await _performances.CountSungSinceAsync(rest.Select(u => u.Id), _night.TonightStartedAtUtc());
                var first = rest.FindIndex(u => sung.GetValueOrDefault(u.Id) == 0);
                if (first >= 0)
                {
                    behind = rest[first];
                    // rest[first] sits at index first + 1; with the singer taken from the top, landing at
                    // that index puts them just after.
                    target = first + 1;
                }
            }

            lock (_gate) _counts[singer.Id] = number;

            using (NightLog?.Scope(recordAs: null))
            {
                if (step.Kind == SkipStepKind.Remove)
                    await _queue.RemoveUserAsync(singer.Id);
                else
                    await _queue.MoveUserToIndexAsync(singer.Id, target);
            }

            var places = step.Kind == SkipStepKind.Remove ? 0 : target;
            var outcome = new SkipOutcome(singer, number, step, behind, places);

            NightLog?.Record(new NightEvent
            {
                Kind = NightEventKind.SingerSkipped,
                SingerId = singer.Id,
                Places = number,
                Note = SkipText.Did(outcome),
            });

            _logger.LogInformation("Skipped {Singer} ({Number}): {Did}", singer.Name, number, SkipText.Did(outcome));
            _broker.Announce(new SingerSkipsChanged());

            return outcome;
        }
        finally
        {
            _skipping.Release();
        }
    }

    private async Task<SkipSteps?> ReadStepsAsync() => (await _venues.ReadSelectedVenueAsync())?.Settings?.SkipSteps;

    // A singer's song starting is them singing: their next skip is a first one again.
    private void ForgetWhoIsSinging()
    {
        if (Playback?.CurrentPerformance?.SingerId is not { } singing) return;

        bool removed;
        lock (_gate) removed = _counts.Remove(singing);

        if (removed)
            _broker.Announce(new SingerSkipsChanged());
    }

    public void Dispose()
    {
        _subscription.Dispose();
        _skipping.Dispose();
    }
}

/// <summary>Reading a venue's <see cref="SkipSteps"/>: the default list, and which step a skip takes.</summary>
public static class SkipStepRules
{
    /// <summary>The list a venue starts with: down 1 place, then behind the first singer who hasn't
    /// sung tonight, then to the end.</summary>
    public static SkipSteps Default() => new()
    {
        Steps =
        [
            new SkipStep { Kind = SkipStepKind.Places, Places = 1 },
            new SkipStep { Kind = SkipStepKind.BehindFirstWhoHasNotSung },
            new SkipStep { Kind = SkipStepKind.ToEnd },
        ],
    };

    /// <summary>A venue's steps, or <see cref="Default"/>'s when it has none (never saved, or emptied).</summary>
    public static IReadOnlyList<SkipStep> StepsOrDefault(SkipSteps? steps)
        => steps?.Steps is { Count: > 0 } list ? list : Default().Steps;

    /// <summary>The step a singer's <paramref name="skipNumber"/>th skip takes (1 = their first);
    /// past the last step, the last one.</summary>
    public static SkipStep StepFor(SkipSteps? steps, int skipNumber)
    {
        var list = StepsOrDefault(steps);
        return list[Math.Clamp(skipNumber, 1, list.Count) - 1];
    }
}

/// <summary>Words for skip steps and outcomes, shared by Edit Venue, Now Playing and the Log.</summary>
public static class SkipText
{
    /// <summary>The step as a choice: "Down 1 place", "Behind the first singer who hasn't sung tonight".</summary>
    public static string Of(SkipStep step) => step.Kind switch
    {
        SkipStepKind.Places => step.Places == 1 ? "Down 1 place" : $"Down {step.Places} places",
        SkipStepKind.BehindFirstWhoHasNotSung => "Behind the first singer who hasn't sung tonight",
        SkipStepKind.ToEnd => "To the end",
        SkipStepKind.Remove => "Remove from the queue",
        _ => step.Kind.ToString(),
    };

    /// <summary>What it did, lower case: "moved down 1 place", "moved behind Ann", "taken out of the queue".</summary>
    public static string Did(SkipOutcome outcome) => outcome.Step.Kind switch
    {
        SkipStepKind.Remove => "taken out of the queue",
        SkipStepKind.BehindFirstWhoHasNotSung when outcome.Behind is { } behind => $"moved behind {behind.Name}",
        _ when outcome.Places <= 0 => "already last",
        SkipStepKind.Places => outcome.Places == 1 ? "moved down 1 place" : $"moved down {outcome.Places} places",
        _ => "moved to the end",
    };
}
