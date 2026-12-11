namespace KHost.DataAccess.Models;

/// <summary>A host's own venue settings: one row per host, beside the user, so the user model a
/// plugin sees gains no column.</summary>
internal class HostSettings
{
    /// <summary>The host's user id; deleting the user deletes the row.</summary>
    public Guid UserId { get; set; }

    /// <summary>A JSON object of the venue settings the host overrides, keyed by property name:
    /// only the keys the host changed.</summary>
    public string Overrides { get; set; } = "{}";
}
