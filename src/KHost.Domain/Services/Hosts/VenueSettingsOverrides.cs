using System.Text.Json;
using System.Text.Json.Nodes;
using KHost.Abstractions.Models;

namespace KHost.Domain.Services.Hosts;

/// <summary>A host's overrides laid over a venue's settings, and which settings two copies differ in:
/// one generic rule over <see cref="Venue.VenueSettings"/>'s top-level properties, so every venue
/// setting added later can be overridden with no code of its own.</summary>
/// <remarks>An override is one top-level property, kept as its JSON (System.Text.Json's default
/// shape): a grouped setting such as the screen layout or the rotation overrides as a whole. A key
/// the settings no longer have (a property renamed since) or a value that no longer reads as the
/// property's type is skipped, never an error.</remarks>
public static class VenueSettingsOverrides
{
    private static readonly JsonSerializerOptions _options = new();

    /// <summary>Every key an override may name: the settings' top-level properties.</summary>
    public static IReadOnlySet<string> Keys { get; } = new HashSet<string>(ToJson(new Venue.VenueSettings()).Select(pair => pair.Key), StringComparer.Ordinal);

    /// <summary>The settings as a JSON object, one key per top-level property.</summary>
    public static JsonObject ToJson(Venue.VenueSettings settings)
        => JsonSerializer.SerializeToNode(settings, _options)!.AsObject();

    /// <summary>A copy of <paramref name="settings"/> with every readable key of
    /// <paramref name="overrides"/> laid on top; <paramref name="settings"/> is left as it was.</summary>
    public static Venue.VenueSettings Merge(Venue.VenueSettings settings, JsonObject? overrides)
    {
        var json = ToJson(settings);

        if (overrides is null || overrides.Count == 0)
            return Read(json) ?? settings.Clone();

        // All at once first: the usual case, one read.
        var all = (JsonObject)json.DeepClone();
        foreach (var (key, value) in overrides)
        {
            if (all.ContainsKey(key))
                all[key] = value?.DeepClone();
        }

        if (Read(all) is { } merged)
            return merged;

        foreach (var (key, value) in overrides)
        {
            if (!json.ContainsKey(key))
                continue;

            var previous = json[key]?.DeepClone();
            json[key] = value?.DeepClone();

            // One bad value must not cost the host every other override.
            if (Read(json) is null)
                json[key] = previous;
        }

        return Read(json) ?? settings.Clone();
    }

    /// <summary>The top-level keys whose values differ between the two, in the settings' own order.</summary>
    public static IReadOnlyList<string> ChangedKeys(Venue.VenueSettings before, Venue.VenueSettings after)
        => ChangedKeys(ToJson(before), ToJson(after));

    /// <summary>As <see cref="ChangedKeys(Venue.VenueSettings, Venue.VenueSettings)"/>, for settings
    /// already turned into JSON.</summary>
    public static IReadOnlyList<string> ChangedKeys(JsonObject before, JsonObject after)
        => [.. after
            .Where(pair => !JsonNode.DeepEquals(before[pair.Key], pair.Value))
            .Select(pair => pair.Key)];

    /// <summary>The values <paramref name="settings"/> holds for <paramref name="keys"/>, as an
    /// overrides object; keys the settings do not have are left out.</summary>
    public static JsonObject Pick(Venue.VenueSettings settings, IEnumerable<string> keys)
    {
        var json = ToJson(settings);
        var picked = new JsonObject();

        foreach (var key in keys.Distinct(StringComparer.Ordinal))
        {
            if (json.ContainsKey(key))
                picked[key] = json[key]?.DeepClone();
        }

        return picked;
    }

    /// <summary>The keys of <paramref name="overrides"/> the settings still have; a stale key is not
    /// counted, since it changes nothing.</summary>
    public static IReadOnlyList<string> KnownKeys(JsonObject? overrides)
        => overrides is null ? [] : [.. overrides.Select(pair => pair.Key).Where(Keys.Contains)];

    private static Venue.VenueSettings? Read(JsonObject json)
    {
        try
        {
            return json.Deserialize<Venue.VenueSettings>(_options);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
