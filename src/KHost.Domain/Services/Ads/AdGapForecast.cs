namespace KHost.Domain.Services.Ads;

/// <summary>Says, ahead of a singer's song ending, whether an ad will take the gap after it.</summary>
/// <remarks>Playback asks as the song starts to fade, to know whether break music may come in under
/// it; the ad service answers. A go-between rather than a dependency because the ad service listens
/// to playback, so playback cannot take it in its constructor. With nobody answering, no ad is due.</remarks>
public sealed class AdGapForecast
{
    private Func<Guid?, Task<bool>>? _answer;

    /// <summary>Taken by the ad service when it starts.</summary>
    internal void AnswerWith(Func<Guid?, Task<bool>> answer) => _answer = answer;

    /// <param name="endingPerformanceId">The performance whose end makes the gap; still queued now.</param>
    public Task<bool> IsAdDueAfterAsync(Guid? endingPerformanceId)
        => _answer?.Invoke(endingPerformanceId) ?? Task.FromResult(false);
}
