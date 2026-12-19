using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using KHost.Common.Storage;

namespace KHost.Domain.Services;

public class JsonFileCacheService : ICacheService
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ILogger<JsonFileCacheService> _logger;
    private readonly IAnalyticsService _analytics;
    private readonly string _directory;

    /// <param name="directory">Defaults to <c>cache</c> beside the executable. A test passes its own, since a
    /// shared one is deleted and rewritten under any other test run using the same build output.</param>
    public JsonFileCacheService(ILogger<JsonFileCacheService> logger, IAnalyticsService analytics, string? directory = null)
    {
        _logger = logger;
        _analytics = analytics;
        _directory = directory ?? AppPaths.Cache;
    }

    public async Task<T?> LoadAsync<T>(string key)
        => (await LoadEntryAsync<T>(key)).Value;

    /// <remarks>Read under the write lock: a read beside a save would otherwise race the rename
    /// (refused on Windows while the file is open).</remarks>
    public async Task<CacheEntry<T>> LoadEntryAsync<T>(string key)
    {
        var filePath = GetCacheLocation(key);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool hit = false;

        await _lock.WaitAsync();

        try
        {
            if (!File.Exists(filePath))
                return new CacheEntry<T>(CacheEntryStatus.Missing, default);

            var json = await File.ReadAllTextAsync(filePath);
            var result = JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web);
            hit = result is not null;
            return new CacheEntry<T>(CacheEntryStatus.Loaded, result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load cache from {FilePath}", filePath);
            return new CacheEntry<T>(CacheEntryStatus.Unreadable, default);
        }
        finally
        {
            _analytics.RecordCacheLoadDuration(sw.Elapsed.TotalMilliseconds, key, hit);
            _lock.Release();
        }
    }

    /// <remarks>Written beside the file, flushed to disk, then renamed over it, so a crash or power
    /// cut mid-save leaves the last whole copy (the queue is saved on every move) rather than a
    /// truncated one that reads back as nothing.</remarks>
    public async Task SaveAsync<T>(string key, T state)
    {
        var filePath = GetCacheLocation(key);
        var temporary = filePath + ".tmp";
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await _lock.WaitAsync();

        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(state, JsonSerializerOptions.Web);
            var directory = Path.GetDirectoryName(filePath);

            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(json);
                stream.Flush(flushToDisk: true);
            }

            // Windows refuses the replace while anything holds the file a moment (a virus scan of the
            // write just made, the indexer, a backup); the hold clears on its own.
            await BriefFileHolds.RetryAsync(() => File.Move(temporary, filePath, overwrite: true));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save cache to {FilePath}", filePath);

            try { File.Delete(temporary); }
            catch (Exception cleanup) { _logger.LogDebug(cleanup, "Could not remove {FilePath}", temporary); }
        }
        finally
        {
            _analytics.RecordCacheSaveDuration(sw.Elapsed.TotalMilliseconds, key);
            _lock.Release();
        }
    }

    /// <summary>The file a key is kept in, inside <paramref name="directory"/>.</summary>
    /// <remarks>Also read by startup (<see cref="Plugins.PluginLoader.ReadState"/>), which runs before
    /// this service exists, so the two can never name different files.</remarks>
    public static string PathFor(string directory, string key)
        => Path.Combine(directory, JsonNamingPolicy.KebabCaseLower.ConvertName(key) + ".json");

    private string GetCacheLocation(string key) => PathFor(_directory, key);

}
