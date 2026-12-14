using System.Text.Json.Serialization;

namespace KHost.UserInterface.Models;

/// <summary>The host's sound board: one for the whole machine, played only on this computer.</summary>
public sealed class SoundBoard
{
    public const string CacheKey = "sound-board";

    public const int Columns = 8;
    public const int Rows = 3;
    public const int Slots = Columns * Rows;

    /// <summary>The keys, by slot, matched on the key's position (<c>KeyboardEvent.code</c>), so a
    /// layout that moves the letters keeps the grid's shape.</summary>
    public static readonly IReadOnlyList<string> KeyCodes =
    [
        "Digit1", "Digit2", "Digit3", "Digit4", "Digit5", "Digit6", "Digit7", "Digit8",
        "KeyQ", "KeyW", "KeyE", "KeyR", "KeyT", "KeyY", "KeyU", "KeyI",
        "KeyA", "KeyS", "KeyD", "KeyF", "KeyG", "KeyH", "KeyJ", "KeyK",
    ];

    /// <summary>The song row's keys, by slot: the keyboard's fourth row, under the board's three.</summary>
    public static readonly IReadOnlyList<string> SongKeyCodes =
        ["KeyZ", "KeyX", "KeyC", "KeyV", "KeyB", "KeyN", "KeyM", "Comma"];

    /// <summary>Pads in the song row.</summary>
    public const int SongSlots = Columns;

    /// <summary>What a song-row slot's key reads as on a pad.</summary>
    public static string SongKeyLabel(int slot) => SongKeyCodes[slot] == "Comma" ? "," : SongKeyCodes[slot]["Key".Length..];

    /// <summary>What each slot's key reads as on a pad.</summary>
    public static string KeyLabel(int slot) => KeyCodes[slot] is var code && code.StartsWith("Digit")
        ? code["Digit".Length..]
        : KeyCodes[slot]["Key".Length..];

    /// <summary>The colors a pad can take; the first is a new pad's.</summary>
    public static readonly IReadOnlyList<string> Colors =
        ["#e0483c", "#c78a1c", "#22a06b", "#3f8f8f", "#1d9bc4", "#5267c9", "#7b5cd6", "#d64b9a"];

    public List<SoundBoardPad> Pads { get; set; } = [];

    /// <summary>The board a machine starts with: KHost's built-in sounds, grouped by row (cheers,
    /// neutral cues, groans). Replaced by the host's own board the first time they change a pad.</summary>
    public static SoundBoard Starter() => new()
    {
        Pads = [.. BuiltInSounds.All.Select(sound => new SoundBoardPad
        {
            Slot = sound.Slot,
            Name = sound.Name,
            Clip = sound.File,
            Color = Colors[sound.Color],
            Volume = sound.Volume,
        })],
    };

    /// <summary>Each song's own row of pads, shown while that song is the last one a singer sang.</summary>
    public List<SongPads> Songs { get; set; } = [];

    public SoundBoardPad? At(int slot) => Pads.FirstOrDefault(b => b.Slot == slot);

    /// <summary>The song row's pads for <paramref name="song"/> (a media id), by slot; none for a song
    /// the host never gave any.</summary>
    public IReadOnlyList<SoundBoardPad> PadsFor(Guid song) => Songs.FirstOrDefault(s => s.MediaId == song)?.Pads ?? [];

    public SoundBoardPad? SongPadAt(Guid song, int slot) => PadsFor(song).FirstOrDefault(p => p.Slot == slot);
}

/// <summary>One song's row of pads, kept by its media id: everyone who sings it gets the same row.</summary>
public sealed class SongPads
{
    public Guid MediaId { get; set; }

    /// <summary>Slots 0 to <see cref="SoundBoard.SongSlots"/> - 1, keyed Z to comma.</summary>
    public List<SoundBoardPad> Pads { get; set; } = [];
}

/// <summary>One pad: a name, a color and an audio row of the library.</summary>
public sealed class SoundBoardPad
{
    public int Slot { get; set; }

    public string Name { get; set; } = "";

    /// <summary>A clip from the media library, or null.</summary>
    public Guid? MediaId { get; set; }

    /// <summary>One of KHost's built-in sounds (<see cref="BuiltInSounds"/>), by file name, or null.
    /// A pad plays one sound: a library clip, a built-in or a sound pack's.</summary>
    public string? Clip { get; set; }

    /// <summary>The sound pack (a plugin's id) whose clip <see cref="PluginSound"/> names, or null. A pad
    /// keeps it while the pack is off or gone, so it plays again when the pack is back.</summary>
    public string? PluginId { get; set; }

    /// <summary>The pack's sound, by its id (the file's name less its extension), or null.</summary>
    public string? PluginSound { get; set; }

    /// <summary>The pack's name when the sound was picked: what the pad says it waits for once the pack
    /// itself can no longer be asked.</summary>
    public string? PluginName { get; set; }

    /// <summary>Kept in <c>sound-board.json</c> as <c>colour</c>, the key boards were saved with
    /// before the code said "color".</summary>
    [JsonPropertyName("colour")]
    public string Color { get; set; } = SoundBoard.Colors[0];

    /// <summary>0 to 1: how loud this pad plays.</summary>
    public double Volume { get; set; } = DefaultVolume;

    public const double DefaultVolume = 0.8;

    /// <summary>Whether a sound is picked, playable now or not: a pack's clip counts while the pack is
    /// off, since the pad waits for it.</summary>
    public bool HasSound => MediaId is not null || BuiltInSounds.Find(Clip) is not null || IsFromPack;

    public bool IsFromPack => !string.IsNullOrWhiteSpace(PluginId) && !string.IsNullOrWhiteSpace(PluginSound);

    public SoundBoardPad Copy() => new()
    {
        Slot = Slot, Name = Name, MediaId = MediaId, Clip = Clip, Color = Color, Volume = Volume,
        PluginId = PluginId, PluginSound = PluginSound, PluginName = PluginName,
    };
}

/// <summary>A sound that ships with KHost, in <c>wwwroot/sounds/board</c>. Where each came from and
/// its licence is in THIRD-PARTY-NOTICES.md.</summary>
/// <remarks>The files are level-matched (their loudest moments, EBU R128 momentary, at about
/// -8.4 LUFS) and loud: half volume is what a room with music playing needs, so every built-in
/// starts at <see cref="BuiltInSounds.LevelledVolume"/> with the top half left for the host.</remarks>
public sealed record BuiltInSound(string File, string Name, int Slot, int Color, double Volume = BuiltInSounds.LevelledVolume);

public static class BuiltInSounds
{
    public const string RoutePrefix = "/sounds/board/";

    /// <summary>A built-in pad's starting volume. Half: the files are mastered loud, so a host can
    /// still turn one up. A host's own clip starts higher (<see cref="SoundBoardPad.DefaultVolume"/>),
    /// since it isn't.</summary>
    public const double LevelledVolume = 0.5;

    /// <summary>By row: cheers on top (green), neutral cues in the middle (blue), groans on the
    /// bottom (red).</summary>
    public static readonly IReadOnlyList<BuiltInSound> All =
    [
        new("airhorn.mp3", "Airhorn", 0, 2),
        new("cheer.mp3", "Cheer", 1, 2),
        new("crowd-roar.mp3", "Crowd roar", 2, 2),
        new("applause.mp3", "Applause", 3, 2),
        new("fanfare.mp3", "Fanfare", 4, 2),
        new("ta-da.mp3", "Ta-da", 5, 2),
        new("wolf-whistle.mp3", "Wolf whistle", 6, 2),
        new("boathorn.mp3", "Boathorn", 8, 4),
        new("record-scratch.mp3", "Record scratch", 9, 4),
        new("rimshot.mp3", "Rimshot", 10, 4),
        new("gong.mp3", "Gong", 11, 4),
        new("fahh.mp3", "FAHH", 16, 0),
        new("boo.mp3", "Boo", 17, 0),
        new("sad-trombone.mp3", "Sad trombone", 18, 0),
        new("crickets.mp3", "Crickets", 19, 0),
        new("buzzer.mp3", "Wrong!", 20, 0),
    ];

    public static BuiltInSound? Find(string? file) => file is null ? null : All.FirstOrDefault(s => s.File == file);

    public static string UrlFor(BuiltInSound sound) => RoutePrefix + sound.File;
}
