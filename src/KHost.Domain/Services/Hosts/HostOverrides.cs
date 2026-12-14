using System.Text.Json.Nodes;

namespace KHost.Domain.Services.Hosts;

/// <summary>The one way a host's own settings change.</summary>
public static class HostOverrides
{
    /// <summary>Changes some of a host's own settings, starting from what is stored now: each of
    /// <paramref name="changed"/> becomes theirs at its value, each of <paramref name="released"/>
    /// follows the venue again, and everything else they keep stays as stored.</summary>
    /// <remarks>Read at save time, never from what a dialog or the dashboard read earlier, so a setting
    /// changed from another console in between is not undone. Nothing is written when nothing would
    /// change.</remarks>
    public static async Task UpdateOverridesAsync(this IHostsService hosts, Guid hostId, JsonObject changed, IEnumerable<string>? released = null)
    {
        var stored = await hosts.ReadOverridesAsync(hostId);
        var now = (JsonObject)stored.DeepClone();

        foreach (var key in released ?? [])
            now.Remove(key);
        foreach (var (key, value) in changed)
            now[key] = value?.DeepClone();

        if (!JsonNode.DeepEquals(stored, now))
            await hosts.SaveOverridesAsync(hostId, now);
    }
}
