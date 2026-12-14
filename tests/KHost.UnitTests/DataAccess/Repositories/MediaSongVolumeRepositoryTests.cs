using KHost.Abstractions.Models;
using KHost.DataAccess.Contexts;
using KHost.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.DataAccess.Repositories;

/// <summary>Against a database built by the migrations, so the table is exactly what an upgrade gets.</summary>
public class MediaSongVolumeRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"khost-song-volume-{Guid.NewGuid():N}.db");
    private readonly IDbContextFactory<DefaultContext> _factory;
    private readonly MediaSongVolumeRepository _repository;
    private readonly Guid _mediaId;

    public MediaSongVolumeRepositoryTests()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DefaultContext>(options =>
            options.UseSqlite($"Data Source={_dbPath};Pooling=False")
                   .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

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
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch (IOException) { }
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
}
