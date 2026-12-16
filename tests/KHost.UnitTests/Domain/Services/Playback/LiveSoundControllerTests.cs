using KHost.Domain.Services.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Playback;

/// <summary>The rebuild settle's cancellation source is cancelled and disposed only by whoever took it
/// out of the controller, so a rebuild finishing as a new change (or a stop) lands never disposes a
/// source the other is about to cancel.</summary>
public class LiveSoundControllerTests
{
    /// <summary>Records when it was disposed, and whether it had been cancelled by then.</summary>
    private sealed class WatchedSource : CancellationTokenSource
    {
        public int Disposals;
        public bool CancelledWhenDisposed;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref Disposals);
                CancelledWhenDisposed = IsCancellationRequested;
            }

            base.Dispose(disposing);
        }
    }

    private readonly List<WatchedSource> _sources = [];
    private readonly TaskCompletionSource _rebuildStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _releaseRebuild = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A controller whose first rebuild holds until the test lets it go.</summary>
    private LiveSoundController MakeController()
    {
        var rebuilds = 0;

        return new LiveSoundController(null!, null!, null!, NullLogger.Instance,
            () => TimeSpan.Zero, () => null, () => null,
            async () =>
            {
                if (Interlocked.Increment(ref rebuilds) != 1) return;
                _rebuildStarted.TrySetResult();
                await _releaseRebuild.Task;
            })
        {
            NewSettle = () =>
            {
                var source = new WatchedSource();
                lock (_sources) _sources.Add(source);
                return source;
            },
        };
    }

    [Fact]
    public async Task ScheduleRebuild_ANewChangeWhileARebuildRuns_TheFinishingRebuildLeavesTheOldSourceAlone()
    {
        var sound = MakeController();
        sound.ScheduleRebuild();
        var firstSettle = sound.Settling;
        await _rebuildStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        sound.ScheduleRebuild();
        var secondSettle = sound.Settling;
        var first = _sources[0];
        Assert.Equal(1, first.Disposals);
        Assert.True(first.CancelledWhenDisposed);

        _releaseRebuild.SetResult();
        await Task.WhenAll(firstSettle, secondSettle).WaitAsync(TimeSpan.FromSeconds(5));

        // Took the first source out, so the new change cancelled and disposed it; the rebuild
        // finishing afterwards must not dispose it a second time (or before the cancel).
        Assert.Equal(1, first.Disposals);
    }

    [Fact]
    public async Task CancelPendingRebuild_WhileARebuildRuns_DisposesWhatItTookOutAndTheRebuildLeavesItAlone()
    {
        var sound = MakeController();
        sound.ScheduleRebuild();
        var settle = sound.Settling;
        await _rebuildStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        sound.CancelPendingRebuild();
        var first = _sources[0];
        Assert.Equal(1, first.Disposals);
        Assert.True(first.CancelledWhenDisposed);

        _releaseRebuild.SetResult();
        await settle.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, first.Disposals);
    }

    [Fact]
    public async Task ScheduleRebuild_ARebuildThatFinishesUndisturbed_DisposesItsOwnSource()
    {
        var sound = MakeController();
        sound.ScheduleRebuild();
        await _rebuildStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _releaseRebuild.SetResult();
        await sound.Settling.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _sources[0].Disposals);

        // Nothing else took it out, so the finished rebuild is the one to tidy it; a later
        // cancel finds nothing pending.
        sound.CancelPendingRebuild();
        Assert.Equal(1, _sources[0].Disposals);
    }
}
