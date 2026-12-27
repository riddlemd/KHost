namespace KHost.DataAccess.Models;

/// <summary>One thing that happened during a show: a song sung, a singer joining, a tip. The night
/// log is these rows in time order.</summary>
/// <remarks>Host-only, never a plugin contract. Names and song details are copied in when the row is
/// written, so the log still reads right after a singer is renamed or a song leaves the library;
/// the ids are kept beside them, without foreign keys, for the same reason as a performance's.
/// Every night is kept: the console shows tonight's, and older nights are there for later.</remarks>
public class NightEvent
{
    public Guid Id { get; set; }

    /// <summary>When it happened, UTC. For a song, when it started.</summary>
    public DateTime OccurredAt { get; set; }

    public NightEventKind Kind { get; set; }

    /// <summary>The venue selected when it happened, if any.</summary>
    public Guid? VenueId { get; set; }

    public Guid? SingerId { get; set; }

    /// <summary>The singer's name when it happened (the name sung under, for a song).</summary>
    public string? SingerName { get; set; }

    public Guid? MediaId { get; set; }

    public string? SongTitle { get; set; }

    public string? SongArtist { get; set; }

    /// <summary>How long a song played, in seconds.</summary>
    public int? PlayedSeconds { get; set; }

    /// <summary>The song's full length, in seconds, when known.</summary>
    public int? SongSeconds { get; set; }

    /// <summary>For a song: seconds from when it was queued to when it started.</summary>
    public int? WaitSeconds { get; set; }

    /// <summary>A tip's amount, in whole cents.</summary>
    public int? AmountInCents { get; set; }

    /// <summary>How many places a singer moved, or the key change of a song (semitones).</summary>
    public int? Places { get; set; }

    /// <summary>For a singer joining: they had never sung before.</summary>
    public bool FirstTime { get; set; }

    /// <summary>Anything else worth reading: a reason, a provider, a dedication, an ad's name.</summary>
    public string? Note { get; set; }
}

/// <summary>What a <see cref="NightEvent"/> records. Stored as its number: append only, explicit values.</summary>
public enum NightEventKind
{
    /// <summary>KHost started.</summary>
    AppStarted = 0,

    /// <summary>The host picked a venue.</summary>
    VenueSelected = 1,

    /// <summary>A singer joined the Singer Queue.</summary>
    SingerJoined = 2,

    /// <summary>A singer left the Singer Queue (the host removed them).</summary>
    SingerLeft = 3,

    /// <summary>A singer was removed for having no songs (Edit Venue → Queue behavior).</summary>
    SingerRemovedIdle = 4,

    /// <summary>A song was added to a singer's list.</summary>
    SongQueued = 5,

    /// <summary>A queued song was removed without being sung.</summary>
    SongRemoved = 6,

    /// <summary>A queued song was moved to another singer.</summary>
    SongMoved = 7,

    /// <summary>The host moved a singer up the queue.</summary>
    SingerMovedUp = 8,

    /// <summary>The host moved a singer down the queue.</summary>
    SingerMovedDown = 9,

    /// <summary>A song was sung through (or stopped after its last words).</summary>
    SongSung = 10,

    /// <summary>A song was stopped before it was over.</summary>
    SongStopped = 11,

    /// <summary>A tip was entered.</summary>
    Tip = 12,

    /// <summary>A singer was moved up around the time of a tip (the queue's coin).</summary>
    MovedUpForTip = 13,

    /// <summary>A break music track started.</summary>
    BreakMusicTrack = 14,

    /// <summary>An ad played.</summary>
    AdPlayed = 15,

    /// <summary>Remote sign-ups were locked.</summary>
    SignupsLocked = 16,

    /// <summary>Remote sign-ups were opened.</summary>
    SignupsOpened = 17,

    /// <summary>A song's download failed.</summary>
    DownloadFailed = 18,

    /// <summary>A song would not load.</summary>
    LoadFailed = 19,

    /// <summary>The whole queue was cleared.</summary>
    QueueCleared = 20,

    /// <summary>The host's Skip moved a singer (or took them out): <see cref="NightEvent.Places"/> is
    /// how many times they have been skipped since they last sang, <see cref="NightEvent.Note"/> what
    /// the skip did.</summary>
    SingerSkipped = 21,
}
