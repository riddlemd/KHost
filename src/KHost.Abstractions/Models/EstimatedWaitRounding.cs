namespace KHost.Abstractions.Models;

/// <summary>How exactly the Singer Queue states a singer's estimated wait.</summary>
/// <remarks>The estimate is rough to begin with (the whole of the current song, changeovers only as
/// the venue guesses them), so a host may prefer a step that doesn't read as a promise. Steps round
/// <b>up</b>: a singer is never told a shorter wait than the estimate. Off is the zero value, so a
/// venue saved before the setting existed reads as Off with no backfill.</remarks>
public enum EstimatedWaitRounding
{
    /// <summary>No rounding: the estimate as it is, to the second.</summary>
    Off = 0,

    /// <summary>Up to the next whole minute.</summary>
    Minute = 1,

    /// <summary>Up to the next five minutes.</summary>
    FiveMinutes = 2,

    /// <summary>Up to the next ten minutes.</summary>
    TenMinutes = 3,

    /// <summary>Up to the next quarter hour.</summary>
    FifteenMinutes = 4,

    /// <summary>A rough word or figure (soon, ~10 min, ~½ hr, 1 hr+), each covering the waits up to
    /// its own figure.</summary>
    Rough = 5,
}
