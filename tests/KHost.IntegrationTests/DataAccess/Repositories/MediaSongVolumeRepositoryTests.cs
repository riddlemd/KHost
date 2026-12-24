using System.Data.Common;
using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.IntegrationTests.DataAccess.Repositories;

/// <summary>Against a database built by the migrations, so the table is exactly what an upgrade gets.</summary>
[Trait("Category", "Database")]
public class MediaSongVolumeRepositoryTests : IDisposable
{
    private readonly string _dbPath = TempSqliteFile.NewPath("khost-song-volume");
    private readonly HoldReadsUntilBothRan _gate = new();
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly MediaSongVolumeRepository _repository;
    private readonly Guid _mediaId;

    public MediaSongVolumeRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite(TempSqliteFile.ConnectionString(_dbPath))
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                   .AddInterceptors(_gate));

        _factory = services.BuildServiceProvider().GetRequiredService<IDbContextFactory<DefaultContext>>();

        using var context = _factory.CreateDbContext();
        context.Database.Migrate();
        var media = new Media { FilePath = "/music/a.mp4", Title = "A", Status = MediaStatus.Ready };
        context.Media.Add(media);
        context.SaveChanges();
        _mediaId = media.Id;

        _repository = new MediaSongVolumeRepository(_factory, NullLogger<MediaSongVolumeRepository>.Instance);
    }

    public void Dispose()
    {
        TempSqliteFile.Delete(_dbPath);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Read_NothingSaved_IsNull()
        => Assert.Null(await _repository.ReadAsync(_mediaId));

    [Fact]
    public async Task Save_ThenSaveAgain_KeepsTheLast()
    {
        await _repository.SaveAsync(_mediaId, 140);
        await _repository.SaveAsync(_mediaId, 60);

        Assert.Equal(60, await _repository.ReadAsync(_mediaId));
    }

    [Fact]
    public async Task Save_Null_RemovesTheRow()
    {
        await _repository.SaveAsync(_mediaId, 140);
        await _repository.SaveAsync(_mediaId, null);

        Assert.Null(await _repository.ReadAsync(_mediaId));
        using var context = _factory.CreateDbContext();
        Assert.Equal(0, await context.MediaSongVolumes.CountAsync());
    }

    /// <summary>A file removed from the library takes its level with it.</summary>
    [Fact]
    public async Task DeletingTheMedia_DeletesItsLevel()
    {
        await _repository.SaveAsync(_mediaId, 140);

        using (var context = _factory.CreateDbContext())
        {
            context.Media.Remove(await context.Media.AsTracking().SingleAsync(m => m.Id == _mediaId));
            await context.SaveChangesAsync();
        }

        Assert.Null(await _repository.ReadAsync(_mediaId));
    }

    /// <summary>Two quick slider commits on a song with no level saved yet: neither may fail on the key,
    /// and one of the two levels is kept.</summary>
    [Fact]
    public async Task TwoFirstSavesAtOnce_BothSucceed()
    {
        _gate.Armed = true;
        var first = _repository.SaveAsync(_mediaId, 140);
        var second = _repository.SaveAsync(_mediaId, 60);

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(20));

        _gate.Armed = false;
        Assert.Contains(await _repository.ReadAsync(_mediaId), new int?[] { 140, 60 });
    }

    /// <summary>Holds each read of the levels table until two have run, so two saves that read first
    /// both see "no row" (the window a read-then-write save would collide in).</summary>
    private sealed class HoldReadsUntilBothRan : DbCommandInterceptor
    {
        private int _reads;
        private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Armed;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("MediaSongVolumes", StringComparison.Ordinal)
                && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _reads) == 2)
                    _both.TrySetResult();
                await _both.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            }

            return result;
        }
    }
}
