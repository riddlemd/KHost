using KHost.Abstractions.Models.Plugins;
using KHost.UserInterface.Endpoints;

namespace KHost.UserInterface.Models;

/// <summary>Sound Board clips that plugins ship (sound packs): where one is played from, and whether a
/// pad's sound can play now.</summary>
public static class PluginSounds
{
    /// <summary>The route a pack's clip is played from.</summary>
    public static string UrlFor(string pluginId, string soundId) => $"/plugins/{pluginId}/sounds/{soundId}";

    /// <summary>What the pad editor's Sound list uses for a pack's clip.</summary>
    public static string KeyFor(string pluginId, string soundId) => $"plugin:{pluginId}/{soundId}";

    /// <summary>The pack and sound <paramref name="key"/> names (from <see cref="KeyFor"/>), or null.</summary>
    public static (string PluginId, string SoundId)? ParseKey(string? key)
    {
        if (key is null || !key.StartsWith("plugin:", StringComparison.Ordinal)) return null;

        var rest = key["plugin:".Length..];
        var slash = rest.IndexOf('/');

        return slash > 0 && slash < rest.Length - 1 ? (rest[..slash], rest[(slash + 1)..]) : null;
    }

    /// <summary>The file to serve for a pack's clip: only a sound the pack declared and the loader kept, and
    /// only while the pack is loaded.</summary>
    public static string? PathFor(IEnumerable<DiscoveredPlugin> plugins, string pluginId, string soundId)
        => Find(plugins, pluginId) is { Status: PluginStatus.Loaded } pack
            ? pack.Sounds.FirstOrDefault(s => s.Id == soundId)?.Path
            : null;

    /// <summary>Every plugin that ships sounds, loaded or not, by name: the pad editor lists them all.</summary>
    public static IReadOnlyList<DiscoveredPlugin> Packs(IEnumerable<DiscoveredPlugin> plugins)
        => plugins.Where(p => p.Manifest is not null && p.Sounds.Count > 0)
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public static DiscoveredPlugin? Find(IEnumerable<DiscoveredPlugin> plugins, string? pluginId)
        => pluginId is null ? null
            : plugins.FirstOrDefault(p => p.Manifest is not null && string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the console can play a clip at <paramref name="path"/>: the same audio types a sound pack may
    /// ship. The library also takes .wma, which the console's browser has no decoder for.</summary>
    public static bool CanPlay(string path) => PluginSoundFile.ContentTypes.ContainsKey(Path.GetExtension(path));

    /// <summary>Whether <paramref name="pad"/> can play now, from where, and if not why.</summary>
    /// <remarks>A pad whose sound is out of reach is disabled, never cleared: it keeps its link and plays
    /// again by itself once the pack is back on, or the file back in place.</remarks>
    /// <param name="unplayableMedia">Library clips in a format the console cannot play, with that format's
    /// extension (<see cref="CanPlay"/>).</param>
    public static PadSound Resolve(SoundBoardPad pad, IEnumerable<DiscoveredPlugin> plugins, IReadOnlySet<Guid> missingMedia,
        IReadOnlyDictionary<Guid, string>? unplayableMedia = null)
    {
        if (pad.MediaId is { } mediaId)
        {
            if (missingMedia.Contains(mediaId))
                return new(null, PadSoundState.FileMissing, "The file for this sound is missing from the library: right-click to pick another sound.");
            if (unplayableMedia?.GetValueOrDefault(mediaId) is { } extension)
                return new(null, PadSoundState.CantPlay, $"The console can't play {extension} files: right-click to pick another sound.");

            return new(SoundBoardEndpoints.PathFor(mediaId), PadSoundState.Ready, null);
        }

        if (BuiltInSounds.Find(pad.Clip) is { } builtIn)
            return new(BuiltInSounds.UrlFor(builtIn), PadSoundState.Ready, null);

        if (!pad.IsFromPack)
            return new(null, PadSoundState.None, null);

        var pack = Find(plugins, pad.PluginId);
        var packName = pack?.DisplayName ?? (string.IsNullOrWhiteSpace(pad.PluginName) ? "Its sound pack" : pad.PluginName);

        if (pack is not { Status: PluginStatus.Loaded })
            return new(null, PadSoundState.PackOff, $"{packName} is off or not installed: turn it on in Plugins and this pad works again.", packName);

        if (!pack.Sounds.Any(s => s.Id == pad.PluginSound))
            return new(null, PadSoundState.NotInPack, $"{pad.Name} is no longer in {packName}: right-click to pick another sound.", packName);

        return new(UrlFor(pack.Id, pad.PluginSound!), PadSoundState.Ready, null);
    }
}

public enum PadSoundState
{
    /// <summary>No sound picked.</summary>
    None,
    Ready,
    /// <summary>The pad's pack is switched off, waiting on a restart, or not installed.</summary>
    PackOff,
    /// <summary>The pack is loaded but no longer ships the pad's clip.</summary>
    NotInPack,
    /// <summary>The library clip's file is gone.</summary>
    FileMissing,
    /// <summary>The library clip is in a format the console cannot play (.wma).</summary>
    CantPlay,
}

/// <summary>A pad's sound as the board plays it: the URL when it can play now, else why not.</summary>
/// <param name="PackName">The sound pack a pack's clip comes from, when it can't play.</param>
public sealed record PadSound(string? Url, PadSoundState State, string? Why, string? PackName = null)
{
    public bool IsUnavailable => State is PadSoundState.PackOff or PadSoundState.NotInPack or PadSoundState.FileMissing or PadSoundState.CantPlay;
}
