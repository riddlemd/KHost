namespace KHost.DataAccess.Repositories;

/// <summary>Each host's own venue settings, stored as the JSON object of the keys they override.</summary>
/// <remarks>Host-only: no plugin reaches it. The Domain's hosts service owns what the JSON means;
/// this stores and returns it as text.</remarks>
public interface IHostSettingsRepository
{
    /// <summary>The host's overrides as stored, or null when the host has never saved any.</summary>
    Task<string?> ReadOverridesAsync(Guid userId);

    /// <summary>Stores <paramref name="overrides"/> as the host's, replacing what was there.</summary>
    Task SaveOverridesAsync(Guid userId, string overrides);
}
