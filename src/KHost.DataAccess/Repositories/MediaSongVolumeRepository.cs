using KHost.DataAccess.Contexts;
using KHost.DataAccess.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KHost.DataAccess.Repositories;

/// <summary>Not a <see cref="BaseRepository{T}"/>: a row is keyed by its file, has no id of its own,
/// and is never listed or searched.</summary>
internal sealed class MediaSongVolumeRepository : IMediaSongVolumeRepository
{
    private readonly IDbContextFactory<DefaultContext> _contextFactory;
    private readonly ILogger<MediaSongVolumeRepository> _logger;

    public MediaSongVolumeRepository(IDbContextFactory<DefaultContext> contextFactory, ILogger<MediaSongVolumeRepository> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    public async Task<int?> ReadAsync(Guid mediaId)
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        return await context.Set<MediaSongVolume>()
            .Where(v => v.MediaId == mediaId)
            .Select(v => (int?)v.Volume)
            .FirstOrDefaultAsync();
    }

    public async Task SaveAsync(Guid mediaId, int? volume)
    {
        using var context = await _contextFactory.CreateDbContextAsync();

        // Tracked, unlike the context's default: an untracked load would make the save write nothing.
        var row = await context.Set<MediaSongVolume>().AsTracking().FirstOrDefaultAsync(v => v.MediaId == mediaId);

        if (volume is not { } level)
        {
            if (row is null) return;
            context.Remove(row);
        }
        else if (row is null)
        {
            context.Set<MediaSongVolume>().Add(new MediaSongVolume { MediaId = mediaId, Volume = level });
        }
        else
        {
            row.Volume = level;
        }

        await context.SaveChangesAsync();

        _logger.LogDebug("Saved song volume {Volume} for media {MediaId}", volume, mediaId);
    }
}
