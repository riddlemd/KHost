using KHost.DataAccess.Contexts;
using KHost.DataAccess.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Repositories;

/// <summary>Not a <see cref="BaseRepository{T}"/>: a host's row is keyed by its user, has no id of
/// its own, and is never listed or searched.</summary>
internal sealed class HostSettingsRepository : IHostSettingsRepository
{
    private readonly IDbContextFactory<DefaultContext> _contextFactory;
    private readonly ILogger<HostSettingsRepository> _logger;

    public HostSettingsRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger<HostSettingsRepository> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    public async Task<string?> ReadOverridesAsync(Guid userId)
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        return await context.Set<HostSettings>()
            .Where(h => h.UserId == userId)
            .Select(h => h.Overrides)
            .FirstOrDefaultAsync();
    }

    public async Task SaveOverridesAsync(Guid userId, string overrides)
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        // Tracked, unlike the context's default: an untracked load would make the save write nothing.
        var row = await context.Set<HostSettings>().AsTracking().FirstOrDefaultAsync(h => h.UserId == userId);

        if (row is null)
            context.Set<HostSettings>().Add(new HostSettings { UserId = userId, Overrides = overrides });
        else
            row.Overrides = overrides;

        await context.SaveChangesAsync();

        _logger.LogDebug("Saved host settings for {UserId}", userId);
    }
}
