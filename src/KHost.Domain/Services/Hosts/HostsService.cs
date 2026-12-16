using System.Text.Json;
using System.Text.Json.Nodes;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging;

namespace KHost.Domain.Services.Hosts;

/// <summary>The selected host is held in memory with their overrides, so the venue read every
/// reader makes costs no extra query; it is re-read whenever it can have moved.</summary>
public sealed class HostsService : BaseService, IHostsService, IDisposable
{
    private const string _cacheKey = "selected-host";

    private readonly IUserGroupsRepository _groups;
    private readonly IHostSettingsRepository _settings;
    private readonly ICacheService _cache;
    private readonly IMessageBroker _broker;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly IDisposable _usersChanged;

    private volatile HostSelection? _selected;

    public HostsService(
        IUserGroupsRepository groups, IHostSettingsRepository settings, ICacheService cache,
        IMessageBroker broker, ILogger<HostsService> logger)
        : base(logger)
    {
        _groups = groups;
        _settings = settings;
        _cache = cache;
        _broker = broker;

        // A host renamed, deleted or taken out of the group must not stay in effect.
        _usersChanged = broker.Subscribe<UsersChanged>((_, _) => RefreshSelectionAsync());
    }

    public Guid? SelectedHostId => _selected?.Id;

    public HostSelection? Selected
        => _selected is { } selected ? selected with { Overrides = (JsonObject)selected.Overrides.DeepClone() } : null;

    public async Task InitializeAsync()
    {
        var cached = await _cache.LoadAsync<Guid?>(_cacheKey);

        if (cached is not { } id)
        {
            Logger.LogInformation("No host selected");
            return;
        }

        if (await FindHostAsync(id) is null)
        {
            Logger.LogWarning("Remembered host {UserId} is no longer a host; no host selected", id);
            await SelectHostAsync(null);
            return;
        }

        await SelectHostAsync(id);
    }

    public async Task<IReadOnlyList<KHostUser>> ReadHostsAsync()
        => [.. (await _groups.GetAllUsersInGroupAsync(HostsGroup.Id))
            .OrderBy(user => user.Name, StringComparer.CurrentCultureIgnoreCase)];

    public async Task SelectHostAsync(Guid? userId)
    {
        await _lock.WaitAsync();
        try
        {
            var host = userId is { } id ? await FindHostAsync(id) : null;

            if (userId is { } refused && host is null)
                Logger.LogWarning("User {UserId} is not in the Hosts group; no host selected", refused);

            _selected = host is null ? null : new HostSelection(host.Id, host.Name, await ReadOverridesAsync(host.Id));

            await _cache.SaveAsync(_cacheKey, _selected?.Id);

            if (host is null)
                Logger.LogInformation("Host selection cleared");
            else
                Logger.LogInformation("Host selected: {UserId}", host.Id);
        }
        finally
        {
            _lock.Release();
        }

        AnnounceInEffect();
    }

    public async Task<JsonObject> ReadOverridesAsync(Guid userId)
    {
        var stored = await _settings.ReadOverridesAsync(userId);

        if (string.IsNullOrWhiteSpace(stored))
            return [];

        try
        {
            return JsonNode.Parse(stored) as JsonObject ?? [];
        }
        catch (JsonException ex)
        {
            // Unreadable is treated as none: the venue's settings are a safe night.
            Logger.LogWarning(ex, "Host {UserId}'s settings could not be read; using the venue's", userId);
            return [];
        }
    }

    public async Task SaveOverridesAsync(Guid userId, JsonObject overrides)
    {
        var kept = new JsonObject();
        foreach (var key in VenueSettingsOverrides.KnownKeys(overrides))
            kept[key] = overrides[key]?.DeepClone();

        await _settings.SaveOverridesAsync(userId, kept.ToJsonString());

        Logger.LogInformation("Saved {Count} own setting(s) for host {UserId}", kept.Count, userId);

        bool selected;
        await _lock.WaitAsync();
        try
        {
            selected = _selected is { } current && current.Id == userId;
            if (selected)
                _selected = _selected! with { Overrides = (JsonObject)kept.DeepClone() };
        }
        finally
        {
            _lock.Release();
        }

        if (selected)
            AnnounceInEffect();
    }

    public void Dispose()
    {
        _usersChanged.Dispose();
        _lock.Dispose();
    }

    /// <summary>The selected host as the group has them now: renamed, or gone (back to no host).</summary>
    internal async Task RefreshSelectionAsync()
    {
        try
        {
            if (_selected is not { } selected)
                return;

            var host = await FindHostAsync(selected.Id);

            if (host is null)
            {
                await ClearIfStillSelectedAsync(selected.Id);
                return;
            }

            if (host.Name == selected.Name)
                return;

            await _lock.WaitAsync();
            try
            {
                if (_selected?.Id == host.Id)
                    _selected = _selected with { Name = host.Name };
            }
            finally
            {
                _lock.Release();
            }

            _broker.Announce(new SelectedHostChanged());
        }
        catch (Exception ex)
        {
            // Heard from the broker: a failure here must not reach whoever changed the user.
            Logger.LogWarning(ex, "Could not re-read the selected host");
        }
    }

    /// <summary>Clears the pick only if it is still the host who left: one picked while the group was
    /// being read is a fresh choice and stays.</summary>
    private async Task ClearIfStillSelectedAsync(Guid userId)
    {
        await _lock.WaitAsync();
        try
        {
            if (_selected?.Id != userId)
                return;

            _selected = null;
            await _cache.SaveAsync<Guid?>(_cacheKey, null);
            Logger.LogInformation("Host {UserId} left the Hosts group; no host selected", userId);
        }
        finally
        {
            _lock.Release();
        }

        // Reached only when the pick was cleared (the early return skips it).
        AnnounceInEffect();
    }

    private async Task<KHostUser?> FindHostAsync(Guid userId)
        => (await _groups.GetAllUsersInGroupAsync(HostsGroup.Id)).FirstOrDefault(user => user.Id == userId);

    private void AnnounceInEffect()
    {
        _broker.Announce(new SelectedHostChanged());

        // Every reader of the venue (and the plugins that follow it) reads again.
        _broker.Announce(new SelectedVenueChanged());
    }
}
