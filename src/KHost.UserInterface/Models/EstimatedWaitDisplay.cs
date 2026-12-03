using KHost.Common.Chronography;

namespace KHost.UserInterface.Models;

/// <summary>How exactly the Singer Queue states a singer's estimated wait.</summary>
/// <remarks>The estimate is rough to begin with (no changeovers, the whole of the current song), so
/// a host may prefer a step that doesn't read as a promise. Steps round <b>up</b>: a singer is never
/// told a shorter wait than the estimate.</remarks>
public enum EstimatedWaitRounding
{
    /// <summary>No rounding: the estimate as it is, to the second.</summary>
    Off,
    Minute,
    FiveMinutes,
    TenMinutes,
    FifteenMinutes,
    Rough,
}

/// <summary>Writes an estimated wait at the App Setting's precision.</summary>
public static class EstimatedWaitDisplay
{
    /// <summary>Every choice, in the order the setting lists them.</summary>
    public static readonly IReadOnlyList<EstimatedWaitRounding> Choices = Enum.GetValues<EstimatedWaitRounding>();

    /// <summary>The setting's name for a choice, with an example of what it shows.</summary>
    public static string Label(EstimatedWaitRounding rounding) => rounding switch
    {
        EstimatedWaitRounding.Minute => "Up to the minute (24 min)",
        EstimatedWaitRounding.FiveMinutes => "Up to 5 minutes (25 min)",
        EstimatedWaitRounding.TenMinutes => "Up to 10 minutes (30 min)",
        EstimatedWaitRounding.FifteenMinutes => "Up to 15 minutes (30 min)",
        EstimatedWaitRounding.Rough => "Rough (~\u00BD hr)",
        _ => "Off",
    };

    /// <summary>The wait as the queue row shows it.</summary>
    public static string Format(TimeSpan wait, EstimatedWaitRounding rounding) => rounding switch
    {
        EstimatedWaitRounding.Minute => $"{RoundUpMinutes(wait, 1)} min",
        EstimatedWaitRounding.FiveMinutes => $"{RoundUpMinutes(wait, 5)} min",
        EstimatedWaitRounding.TenMinutes => $"{RoundUpMinutes(wait, 10)} min",
        EstimatedWaitRounding.FifteenMinutes => $"{RoundUpMinutes(wait, 15)} min",
        EstimatedWaitRounding.Rough => Rough(wait),
        _ => wait.ToTotalMinutesAndSeconds(),
    };

    /// <summary>The row's hover text: the shown figure, and the exact estimate beside a rounded one.</summary>
    public static string Describe(TimeSpan wait, EstimatedWaitRounding rounding)
    {
        var exact = wait.ToTotalMinutesAndSeconds();
        var shown = Format(wait, rounding);
        return shown == exact ? $"Estimated wait: {exact}" : $"Estimated wait: {shown} ({exact})";
    }

    // Whole steps, upward: 20:00 is 20 at a 10-minute step, 20:01 is 30.
    private static int RoundUpMinutes(TimeSpan wait, int step)
    {
        var stepTicks = TimeSpan.FromMinutes(step).Ticks;
        return (int)((wait.Ticks + stepTicks - 1) / stepTicks) * step;
    }

    // Upward buckets too: each word covers the waits up to and including its own figure.
    private static string Rough(TimeSpan wait) => wait.TotalMinutes switch
    {
        <= 5 => "soon",
        <= 10 => "~10 min",
        <= 15 => "~15 min",
        <= 30 => "~\u00BD hr",
        <= 45 => "~45 min",
        <= 60 => "~1 hr",
        _ => "1 hr+",
    };
}
