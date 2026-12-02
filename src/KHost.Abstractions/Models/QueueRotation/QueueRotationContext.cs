namespace KHost.Abstractions.Models.QueueRotation;

/// <summary>Everything a rotation mode or modifier needs to reorder the queue for one pass.</summary>
public sealed record QueueRotationContext
{
    /// <summary>Current queue in on-screen order (index 0 sings next).</summary>
    public IReadOnlyList<RotationSinger> Queue { get; init; } = [];

    /// <summary>Set when rotating because this singer just finished performing.</summary>
    public Guid? FinishedSingerId { get; init; }

    /// <summary>Set when rotating because this singer just joined the queue.</summary>
    public Guid? JoiningSingerId { get; init; }

    /// <summary>The venue's rotation rules for this pass.</summary>
    public QueueRotationConfig Config { get; init; } = new();

    /// <summary>How many songs each singer has already sung tonight (since
    /// <see cref="TonightStartedAt"/>), keyed by singer id. A singer missing from this map has sung none.</summary>
    public IReadOnlyDictionary<Guid, int> SongsSungTonight { get; init; } = new Dictionary<Guid, int>();

    /// <summary>The moment this pass is being computed, in UTC.</summary>
    public DateTime Now { get; init; } = DateTime.UtcNow;

    /// <summary>When tonight's show began, in UTC: the host's night cut-off (4:00 am local unless
    /// changed) most recently passed, so a show running past midnight is one night.</summary>
    /// <remarks>Set by the host on every pass.</remarks>
    public DateTime TonightStartedAt { get; init; }
}
