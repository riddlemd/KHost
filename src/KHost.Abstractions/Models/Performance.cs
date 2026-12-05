namespace KHost.Abstractions.Models;

/// <summary>One turn: a singer's song, whether still queued, playing, or already sung.</summary>
public class Performance : RepositoryModel
{
    /// <summary>The <see cref="KHostUser"/> singing.</summary>
    public Guid SingerId { get; set; }

    /// <summary>The library row being performed.</summary>
    public Guid MediaId { get; set; }

    /// <summary>Which venue this happened at. Null when none was selected when it was created.</summary>
    public Guid? VenueId { get; set; }

    /// <summary>Position in the singer queue, one-based. Null once it is no longer queued.</summary>
    public int? QueuePosition { get; set; }

    /// <summary>Semitones; survives the song, as a dequeue only nulls <see cref="QueuePosition"/>.</summary>
    public int Pitch { get; set; }

    /// <summary>Percent either side of recorded speed; survives the song like <see cref="Pitch"/>.</summary>
    public int Tempo { get; set; }

    /// <summary>Lead vocal volume, for a file shipping voices apart. Zero by default.</summary>
    public int LeadVolume { get; set; }

    /// <summary>Levels for the leads of named singers, keyed by <see cref="AudioTrack.Voice"/>.</summary>
    /// <remarks>Null or missing a voice means that singer's lead sits at the default.</remarks>
    public Dictionary<string, int>? VoiceVolumes { get; set; }

    /// <summary>Backing volume; null means untouched, so the machine setting answers.</summary>
    public int? BackingVolume { get; set; }

    /// <summary>Name sung under, recorded at enqueue since a performance keeps no foreign key.</summary>
    /// <remarks>Playback resolves it at load, so a venue edited mid-song does not rename whoever is
    /// at the microphone. Never feed it back into the add-a-singer lookup: that path creates a user
    /// on no match, and a one-off name would mint a phantom singer. Null, not "", means their own
    /// name.</remarks>
    public string? SungAs { get; set; }

    /// <summary>What the singer left with the song for the host to read: a dedication, a request.
    /// Null when they left nothing.</summary>
    /// <remarks>Shown to the host, never announced or drawn on a screen.</remarks>
    public string? SingerNotes { get; set; }

    /// <summary>What this turn draws under its words; null draws the venue's visualisation playlist.</summary>
    /// <remarks>Held to the same ranges as a playlist entry on save. Fixed once the song is loaded.</remarks>
    public PerformanceBackground? Background { get; set; }

    /// <summary>Plays the song's short version: its long no-singing stretches skipped (Beta: short mode).</summary>
    /// <remarks>Honoured only while App Settings → Beta → Short mode is on, for a song that has a
    /// short-version plan, on a display that plays the stems itself. Anything else plays the song in full.</remarks>
    public bool Short { get; set; }

    /// <summary>When this turn was created, UTC.</summary>
    public DateTime CreatedDate { get; set; }
}
