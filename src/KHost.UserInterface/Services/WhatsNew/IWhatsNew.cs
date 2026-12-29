namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>"What's new" after an update: whether this start follows one, and the notes to show.</summary>
/// <remarks>Host-only (the console's), so not in Abstractions: no plugin sees it.</remarks>
public interface IWhatsNew
{
    /// <summary>The versions waiting to be shown since an update, or null when nothing is waiting.</summary>
    WhatsNewRange? Pending { get; }

    /// <summary>Raised on the thread that changed it when <see cref="Pending"/> or <see cref="IsShowing"/> changes.</summary>
    event Action? Changed;

    /// <summary>Whether a "What's new" dialog is open, so the banner doesn't sit behind it.</summary>
    bool IsShowing { get; set; }

    /// <summary>True once per run, the first time it's asked: the console opens "What's new" by
    /// itself once, not on every page or window it draws.</summary>
    bool TryOffer();

    /// <summary>What's waiting has been seen (the dialog closed, or the banner dismissed): written down,
    /// so it isn't offered again.</summary>
    void MarkSeen();

    /// <summary>The range About's "What's new" shows: what's waiting, else this version alone.</summary>
    WhatsNewRange ForThisVersion();

    /// <summary>Reads the notes of every release in the range, newest first. Throws when they can't be read.</summary>
    Task<IReadOnlyList<ReleaseNotes>> ReadAsync(WhatsNewRange range, CancellationToken cancellationToken = default);

    /// <summary>A release's page on GitHub.</summary>
    string ReleasePageUrl(string version);
}
