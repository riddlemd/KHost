using KHost.Abstractions.Services;

namespace KHost.UserInterface.Services.WhatsNew;

/// <summary>Works out once, at startup, whether this run follows an update, and keeps the record of
/// what has been shown.</summary>
/// <remarks>Decided before the console is served: once the setup wizard has run, a fresh install has a
/// venue too, and would otherwise look like a copy updated from a KHost older than the record.</remarks>
public sealed class WhatsNewService(
    IAppInfoService appInfo,
    IVenuesService venues,
    IReleaseNotesFeed feed,
    IAppSettingsService settings,
    ILogger<WhatsNewService> logger,
    WhatsNewStore? store = null) : IWhatsNew
{
    private readonly WhatsNewStore _store = store ?? new WhatsNewStore();
    private readonly Lock _gate = new();
    private int _offered;
    private bool _showing;

    public WhatsNewRange? Pending { get; private set; }

    public event Action? Changed;

    public bool IsShowing
    {
        get => _showing;
        set
        {
            if (_showing == value) return;
            _showing = value;
            Changed?.Invoke();
        }
    }

    /// <summary>The latest write of a version seen, for a test to wait on.</summary>
    internal Task Writing { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the record and decides. Call once at startup, after the database is up.</summary>
    public async Task InitializeAsync()
    {
        var lastSeen = _store.ReadLastSeen();
        var hasVenue = await venues.HasAnyAsync();
        var decision = WhatsNewStart.Decide(appInfo.Version, lastSeen, hasVenue);

        if (decision.Record is { } record)
        {
            await _store.WriteLastSeenAsync(record);
            logger.LogInformation("What's new starts from {Version}", record);
        }

        Pending = decision.Show;
        if (Pending is { } pending)
            logger.LogInformation("KHost was updated from {From} to {To}: what's new is waiting", pending.From ?? "an earlier version", pending.To);
    }

    public bool TryOffer() => Interlocked.Exchange(ref _offered, 1) == 0;

    public void MarkSeen()
    {
        WhatsNewRange seen;
        lock (_gate)
        {
            if (Pending is null) return;
            seen = Pending;
            Pending = null;
        }

        // Not waited for: called from the console, whose thread must not wait out a brief hold on Windows.
        Writing = WriteSeenAsync(seen.To);

        Changed?.Invoke();
    }

    public WhatsNewRange ForThisVersion() => Pending ?? new WhatsNewRange(null, appInfo.Version);

    public Task<IReadOnlyList<ReleaseNotes>> ReadAsync(WhatsNewRange range, CancellationToken cancellationToken = default)
        => feed.ReadAsync(range, settings.Current.UpdateChannel == UpdateChannel.Test, cancellationToken);

    public string ReleasePageUrl(string version)
        => feed.ReleasePageUrl(ReleaseVersion.TryParse(version, out var v) ? v.ToString() : version);

    private async Task WriteSeenAsync(string version)
    {
        try
        {
            await _store.WriteLastSeenAsync(version);
            logger.LogInformation("What's new in {Version} seen", version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only costs showing it again next start.
            logger.LogWarning(ex, "Could not write down that what's new in {Version} was seen", version);
        }
    }
}
