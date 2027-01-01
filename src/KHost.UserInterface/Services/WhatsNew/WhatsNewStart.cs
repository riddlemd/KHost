namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>Decides, once at startup, whether this start follows an update.</summary>
public static class WhatsNewStart
{
    /// <summary>What a start does about "What's new".</summary>
    /// <param name="Show">The versions to show, or null for none.</param>
    /// <param name="Record">A version to write down as seen right away, or null to leave the record alone.</param>
    public sealed record Decision(WhatsNewRange? Show, string? Record);

    /// <param name="current">The version running now.</param>
    /// <param name="lastSeen">The newest version whose notes this copy has shown (or started on
    /// fresh), or null when nothing is written down.</param>
    /// <param name="hasVenue">Whether this data already holds a venue: the setup wizard has run.</param>
    public static Decision Decide(string current, string? lastSeen, bool hasVenue)
    {
        // An unknown version (a build with no version at all) can't be ordered: say nothing.
        if (!ReleaseVersion.TryParse(current, out var now))
            return new Decision(null, null);

        if (!ReleaseVersion.TryParse(lastSeen, out var before))
        {
            // Nothing written down: a fresh install starts its record here, and the wizard tells it
            // the rest. A copy with a venue already ran a KHost from before this record existed, so
            // it was updated, from a version nobody wrote down.
            // MIGRATION: no "what's new" record but a venue exists (a copy from before the record, 2.7 and earlier) -> counted as updated;
            //   remove when no supported update path starts before 2.8.0
            return hasVenue
                ? new Decision(new WhatsNewRange(null, now.ToString()), null)
                : new Decision(null, now.ToString());
        }

        // Same version, or older (a test build gone back to stable): nothing new, and the record keeps
        // the newer version so going forward again doesn't repeat what was already shown.
        return now > before
            ? new Decision(new WhatsNewRange(before.ToString(), now.ToString()), null)
            : new Decision(null, null);
    }
}
