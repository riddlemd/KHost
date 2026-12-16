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

        // One statement each, never read-then-write: two quick slider commits would otherwise both
        // read "no row" and the second insert would fail on the key, or a "back to 100%" would miss
        // the row the first commit was still writing.
        if (volume is not { } level)
        {
            await context.Set<MediaSongVolume>().Where(v => v.MediaId == mediaId).ExecuteDeleteAsync();
        }
        else
        {
            await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "MediaSongVolumes" ("MediaId", "Volume") VALUES ({mediaId}, {level})
                ON CONFLICT ("MediaId") DO UPDATE SET "Volume" = excluded."Volume"
                """);
        }

        _logger.LogDebug("Saved song volume {Volume} for media {MediaId}", volume, mediaId);
    }
}
