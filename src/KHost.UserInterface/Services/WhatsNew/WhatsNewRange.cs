namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>The versions a "What's new" covers: every release after <see cref="From"/> up to and
/// including <see cref="To"/>.</summary>
/// <param name="From">The version KHost ran before the update; null when it isn't known, which shows
/// <see cref="To"/> alone.</param>
/// <param name="To">The version running now.</param>
public sealed record WhatsNewRange(string? From, string To);
