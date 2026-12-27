using KHost.DataAccess.Contexts;
using KHost.DataAccess.Models;
using Microsoft.EntityFrameworkCore;

namespace KHost.DataAccess.Repositories;

/// <summary>Not a <see cref="BaseRepository{T}"/>: rows are only ever added and read by time,
/// never edited, searched or paged.</summary>
internal sealed class NightEventsRepository(IDbContextFactory<DefaultContext> contextFactory) : INightEventsRepository
{
    public async Task AddAsync(NightEvent nightEvent)
    {
        using var context = await contextFactory.CreateDbContextAsync();

        if (nightEvent.Id == Guid.Empty)
            nightEvent.Id = Guid.NewGuid();

        context.Set<NightEvent>().Add(nightEvent);
        await context.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<NightEvent>> ReadBetweenAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var context = await contextFactory.CreateDbContextAsync();

        return await context.Set<NightEvent>()
            .Where(e => e.OccurredAt >= fromUtc && e.OccurredAt < toUtc)
            .OrderBy(e => e.OccurredAt)
            .ToListAsync();
    }

    public async Task<NightEvent?> ReadLastSongBySingerAsync(Guid singerId)
    {
        using var context = await contextFactory.CreateDbContextAsync();

        // A song stopped before it started was never sung, so it is not their last song.
        return await context.Set<NightEvent>()
            .Where(e => e.SingerId == singerId
                && (e.Kind == NightEventKind.SongSung || (e.Kind == NightEventKind.SongStopped && e.PlayedSeconds > 0)))
            .OrderByDescending(e => e.OccurredAt)
            .FirstOrDefaultAsync();
    }
}
