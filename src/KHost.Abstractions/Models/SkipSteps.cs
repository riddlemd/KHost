namespace KHost.Abstractions.Models;

/// <summary>What Skip does to a singer, by how many times they have been skipped since they last
/// sang, kept on <see cref="Venue.VenueSettings.SkipSteps"/>. Added in contracts 1.7.0.</summary>
/// <remarks>The first step is a singer's first skip, the second their second, and so on; a skip past
/// the last step takes the last step again. A list with no steps is read as the host's default
/// (down 1 place, then behind the first singer who hasn't sung tonight, then to the end).</remarks>
public sealed class SkipSteps
{
    /// <summary>The steps, first skip first.</summary>
    public List<SkipStep> Steps { get; set; } = [];

    /// <summary>An independent copy, steps included; changing one never affects the other.</summary>
    public SkipSteps Clone() => new() { Steps = [.. Steps.Select(s => s.Clone())] };
}

/// <summary>One step of <see cref="SkipSteps"/>.</summary>
public sealed class SkipStep
{
    /// <summary>Where the step puts the skipped singer.</summary>
    public SkipStepKind Kind { get; set; }

    /// <summary>How many places down, 1 to 5, for <see cref="SkipStepKind.Places"/>; read for nothing else.</summary>
    public int Places { get; set; } = 1;

    /// <summary>An independent copy.</summary>
    public SkipStep Clone() => new() { Kind = Kind, Places = Places };
}

/// <summary>Where a step puts the skipped singer. Append-only: a plugin compiles the values.</summary>
public enum SkipStepKind
{
    /// <summary>Down <see cref="SkipStep.Places"/> places (to the end when fewer are behind).</summary>
    Places = 0,

    /// <summary>Just behind the first singer after them who hasn't sung tonight; to the end when
    /// everyone behind has.</summary>
    BehindFirstWhoHasNotSung = 1,

    /// <summary>To the end of the queue.</summary>
    ToEnd = 2,

    /// <summary>Out of the queue; the singer and their history stay.</summary>
    Remove = 3,
}
