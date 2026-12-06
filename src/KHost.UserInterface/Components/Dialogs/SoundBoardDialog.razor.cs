using System.Globalization;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The sound board: 8 pads to a row that play short clips on this computer only, never
/// through the room. Each pad is edited in place. Under the board, a fourth row belongs to the last
/// singer's song (<see cref="ISoundBoardSong"/>): each song keeps its own pads.</summary>
public partial class SoundBoardDialog
{
    private const string _rootClassName = "kh-sound-board";

    [Inject] private ISoundBoardService SoundBoards { get; set; } = default!;
    [Inject] private IMediaService Media { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private ISoundBoardSong Song { get; set; } = default!;
    [Inject] private IPluginsService Plugins { get; set; } = default!;

    private SoundBoard _board = new();
    private SoundBoardPad? _editing;

    /// <summary>Library clips on the board whose file is gone: their pads are disabled, not cleared.</summary>
    private HashSet<Guid> _missingMedia = [];

    /// <summary>Library clips on the board in a format the console cannot play, with that format's extension.</summary>
    private Dictionary<Guid, string> _unplayableMedia = [];

    /// <summary>The song whose row holds the pad being edited, or null for a board pad. Kept from when
    /// the editor opened: the song may move on before Done, and the pad belongs to the one it was for.</summary>
    private SongOnBoard? _editingSong;
    private ElementReference _boardRef;
    private IJSObjectReference? _module;
    private IJSObjectReference? _handle;
    private bool _disposed;

    protected override async Task OnInitializedAsync()
    {
        Song.Changed += OnSongChanged;
        await LoadBoardAsync();
    }

    private async Task LoadBoardAsync()
    {
        _board = await SoundBoards.LoadAsync();

        // Read once per load, not per draw: the library is a database, the draw is many times a second
        // while a clip plays. One query for every clip on the board and its song rows.
        var ids = _board.Pads.Concat(_board.Songs.SelectMany(s => s.Pads)).Select(p => p.MediaId).OfType<Guid>().Distinct().ToList();
        var rows = ids.Count == 0
            ? []
            : (await Media.ReadManyAsync(ids)).Where(row => File.Exists(row.FilePath)).ToList();
        var present = rows.Select(row => row.Id).ToHashSet();

        _missingMedia = [.. ids.Where(id => !present.Contains(id))];
        _unplayableMedia = rows
            .Where(row => !PluginSounds.CanPlay(row.FilePath))
            .ToDictionary(row => row.Id, row => Path.GetExtension(row.FilePath).ToLowerInvariant());
    }

    private void OnSongChanged() => _ = InvokeAsync(StateHasChanged);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        var module = await JS.InvokeAsync<IJSObjectReference>("import", "/js/sound-board.js");

        // Closed while the module was still loading: nothing is left to listen for.
        if (_disposed)
        {
            await module.DisposeAsync();
            return;
        }

        _module = module;
        var handle = await module.InvokeAsync<IJSObjectReference>("init", _boardRef);

        // Closed while init was answering: DisposeAsync found no handle to stop, so its key listener
        // would go on playing this board's pads.
        if (_disposed)
        {
            await DisposeHandleAsync(handle);
            return;
        }

        _handle = handle;
    }

    private void Edit(int slot)
    {
        _editing = _board.At(slot)?.Copy() ?? new SoundBoardPad { Slot = slot };
        _editingSong = null;
    }

    private void EditSong(int slot)
    {
        // Before any song there is no row to fill.
        if (Song.Current is not { } song) return;

        _editing = _board.SongPadAt(song.MediaId, slot)?.Copy() ?? new SoundBoardPad { Slot = slot };
        _editingSong = song;
    }

    private void EditAt(int slot, bool song)
    {
        if (song) EditSong(slot);
        else Edit(slot);
    }

    private void CancelEdit()
    {
        _editing = null;
        _editingSong = null;
    }

    private bool IsEditing(int slot, bool song) => _editing?.Slot == slot && (_editingSong is not null) == song;

    /// <summary>The saved pad the editor was opened on, or null for an empty slot.</summary>
    private SoundBoardPad? SavedPadFor(SoundBoardPad editing)
        => _editingSong is { } song ? _board.SongPadAt(song.MediaId, editing.Slot) : _board.At(editing.Slot);

    private string SongState(SongOnBoard song)
        => _board.PadsFor(song.MediaId).Count == 0 ? "No pads yet: click one to add" : "Stays until the next song";

    // --- moving a pad by dragging it onto another slot ---
    // Board pads swap on the board, or are copied down into an empty slot of the song's row; song pads
    // move only within their row.

    /// <summary>The slot a pad is being dragged from, while one is, and whether it's in the song row.</summary>
    private int? _dragFrom;
    private bool _dragFromSong;

    /// <summary>The slot the dragged pad is over, marked so the host sees where it lands.</summary>
    private int? _dropAt;
    private bool _dropInSong;

    private void DragStart(int slot, bool song)
    {
        // A pad's editor holds a copy of it; moving the pad under it would save it back in its old place.
        if (_editing is not null) return;

        _dragFrom = slot;
        _dragFromSong = song;
        _dropAt = null;
    }

    private void DragEnter(int slot, bool song)
    {
        if (_dragFrom is null) return;

        _dropAt = slot;
        _dropInSong = song;
    }

    private void DragEnd()
    {
        _dragFrom = null;
        _dropAt = null;
    }

    private async Task DropAsync(int slot, bool song)
    {
        // A drop from outside the board (a file off the desktop) carries no pad.
        if (_dragFrom is not { } from)
            return;

        var fromSong = _dragFromSong;
        DragEnd();

        if (!CanDrop(from, fromSong, slot, song))
            return;

        if (!song)
            await TryAsync(() => SoundBoards.MoveAsync(from, slot));
        else if (Song.Current is { } current)
            await TryAsync(() => fromSong
                ? SoundBoards.MoveSongPadAsync(current.MediaId, from, slot)
                : SoundBoards.CopyToSongAsync(from, current.MediaId, slot));
    }

    /// <summary>Where a dragged pad may land: anywhere in its own row set (where it started is no
    /// move), and a board pad also onto an empty slot of the song's row; never a song pad onto the board.</summary>
    private bool CanDrop(int from, bool fromSong, int to, bool toSong)
    {
        if (fromSong != toSong)
            return !fromSong && Song.Current is { } song && _board.SongPadAt(song.MediaId, to) is null;

        return from != to && (!toSong || Song.Current is not null);
    }

    /// <summary>How a slot looks mid-drag: the pad being dragged, or a slot it may land on.</summary>
    private string? DragClass(int slot, bool song)
        => _dragFromSong == song && slot == _dragFrom ? $"{_rootClassName}__pad--dragging"
            : _dropInSong == song && slot == _dropAt && _dragFrom is { } from && CanDrop(from, _dragFromSong, slot, song) ? $"{_rootClassName}__pad--drop"
            : null;

    /// <summary>Esc shuts a pad's editor first, like a menu, without its changes; the board after.</summary>
    private Task EscapeAsync()
    {
        if (_editing is null)
            return CloseAsync();

        CancelEdit();
        return Task.CompletedTask;
    }

    private async Task OnSoundPickedAsync(Guid? mediaId)
    {
        if (_editing is null)
            return;

        _editing.MediaId = mediaId;
        ForgetPack(_editing);

        // A pad with no name yet takes the clip's.
        if (mediaId is { } id && string.IsNullOrWhiteSpace(_editing.Name) && await Media.ReadAsync(id) is { } row)
            _editing.Name = row.Title;
    }

    private async Task SaveAsync()
    {
        if (_editing is not { HasSound: true } pad)
            return;

        var song = _editingSong;
        if (string.IsNullOrWhiteSpace(pad.Name))
            pad.Name = "Sound " + (song is null ? SoundBoard.KeyLabel(pad.Slot) : SoundBoard.SongKeyLabel(pad.Slot));

        if (await TryAsync(() => song is null ? SoundBoards.SaveButtonAsync(pad) : SoundBoards.SaveSongPadAsync(song.MediaId, pad)))
            CancelEdit();
    }

    private async Task ClearAsync()
    {
        if (_editing is null)
            return;

        var slot = _editing.Slot;
        var song = _editingSong;
        if (await TryAsync(() => song is null ? SoundBoards.ClearAsync(slot) : SoundBoards.ClearSongPadAsync(song.MediaId, slot)))
            CancelEdit();
    }

    private async Task<bool> TryAsync(Func<Task> change)
    {
        try
        {
            await change();
            await LoadBoardAsync();
            return true;
        }
        catch (KHostException ex)
        {
            Flash.Show(ex.Message, FlashType.Warning);
            return false;
        }
    }

    /// <summary>Whether a pad can play now, from where, and if not why (<see cref="PluginSounds.Resolve"/>).</summary>
    private PadSound SoundOf(SoundBoardPad pad) => PluginSounds.Resolve(pad, Plugins.Plugins, _missingMedia, _unplayableMedia);

    /// <summary>A pad's hover text: its name and key, then what it's for or why it can't play.</summary>
    private static string PadTitle(SoundBoardPad pad, string key, PadSound sound, string? forSong)
    {
        var start = $"{pad.Name} ({key}).";
        if (sound.Why is { } why)
            return sound.State == PadSoundState.PackOff ? $"{start} {why} Right-click to edit." : $"{start} {why}";

        return forSong is null
            ? $"{start} Drag to move, right-click to edit."
            : $"{start} For {forSong} only. Drag to move, right-click to edit.";
    }

    /// <summary>The sound packs the editor lists, loaded or not.</summary>
    private IReadOnlyList<KHost.Abstractions.Models.Plugins.DiscoveredPlugin> Packs => PluginSounds.Packs(Plugins.Plugins);

    private static bool IsLoaded(KHost.Abstractions.Models.Plugins.DiscoveredPlugin pack)
        => pack.Status == KHost.Abstractions.Models.Plugins.PluginStatus.Loaded;

    /// <summary>The Sound list's value for the pad being edited: its built-in, its pack's clip, or the library.</summary>
    private static string SourceValue(SoundBoardPad pad)
        => pad.Clip is { } clip ? clip
            : pad.IsFromPack ? PluginSounds.KeyFor(pad.PluginId!, pad.PluginSound!)
            : "";

    /// <summary>Whether the pad's pack clip is in none of the lists the editor shows (its pack is gone, or no
    /// longer ships it), so it needs an entry of its own to stay shown as the pad's choice.</summary>
    private bool PackSoundUnlisted(SoundBoardPad pad)
        => pad.IsFromPack
            && PluginSounds.Find(Plugins.Plugins, pad.PluginId)?.Sounds.Any(s => s.Id == pad.PluginSound) != true;

    /// <summary>What the editor says under the Sound list when the pad can't play.</summary>
    private static string UnavailableNote(SoundBoardPad pad, PadSound sound) => sound.State switch
    {
        PadSoundState.PackOff => $"{sound.PackName} is off or not installed. This pad keeps the sound and works again when the pack is back, or pick another sound.",
        PadSoundState.NotInPack => $"{pad.Name} is no longer in {sound.PackName}. Pick another sound.",
        PadSoundState.FileMissing => "The file for this sound is missing from the library. Pick another sound.",
        PadSoundState.CantPlay => "The console can't play this file's format. Pick another sound.",
        _ => "",
    };

    private static void ForgetPack(SoundBoardPad pad)
    {
        pad.PluginId = null;
        pad.PluginSound = null;
        pad.PluginName = null;
    }

    private static int Percent(double volume) => (int)Math.Round(Math.Clamp(volume, 0, 1) * 100);

    private static string VolumeText(double volume) => Math.Clamp(volume, 0, 1).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The Sound list changed: the library (blank), a built-in, or a sound pack's clip.</summary>
    private void OnSourcePicked(ChangeEventArgs e)
    {
        if (_editing is null)
            return;

        var value = e.Value?.ToString();
        var oldName = BuiltInSounds.Find(_editing.Clip)?.Name ?? PackSoundName(_editing);

        if (PluginSounds.ParseKey(value) is { } picked)
        {
            if (PluginSounds.Find(Plugins.Plugins, picked.PluginId) is not { } pack
                || pack.Sounds.FirstOrDefault(s => s.Id == picked.SoundId) is not { } sound)
                return;

            _editing.Clip = null;
            _editing.MediaId = null;
            _editing.PluginId = pack.Id;
            _editing.PluginSound = sound.Id;
            _editing.PluginName = pack.DisplayName;
            FollowName(sound.Name, oldName);
            return;
        }

        var builtIn = BuiltInSounds.Find(value);
        _editing.Clip = builtIn?.File;
        ForgetPack(_editing);

        if (builtIn is null)
            return;

        _editing.MediaId = null;
        FollowName(builtIn.Name, oldName);
    }

    /// <summary>A blank name, or the last picked sound's own, follows the sound picked.</summary>
    private void FollowName(string name, string? oldName)
    {
        if (_editing is not null && (string.IsNullOrWhiteSpace(_editing.Name) || _editing.Name == oldName))
            _editing.Name = name;
    }

    private string? PackSoundName(SoundBoardPad pad)
        => pad.IsFromPack ? PluginSounds.Find(Plugins.Plugins, pad.PluginId)?.Sounds.FirstOrDefault(s => s.Id == pad.PluginSound)?.Name : null;

    private void OnVolumeInput(ChangeEventArgs e)
    {
        if (_editing is not null
            && double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
            _editing.Volume = Math.Clamp(percent / 100, 0, 1);
    }

    /// <summary>Plays the sound being edited at the volume being set, before it's saved.</summary>
    private async Task TryItAsync()
    {
        if (_editing is not null && SoundOf(_editing).Url is { } url && _handle is not null)
            await _handle.InvokeVoidAsync("preview", url, _editing.Volume);
    }

    private async Task StopAllAsync()
    {
        if (_handle is not null)
            await _handle.InvokeVoidAsync("stopAll");
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Song.Changed -= OnSongChanged;

        if (_handle is not null)
            await DisposeHandleAsync(_handle);

        try
        {
            if (_module is not null)
                await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The page is gone, and the listeners with it.
        }
    }

    /// <summary>Removes the handle's key listener, then lets it go.</summary>
    private static async Task DisposeHandleAsync(IJSObjectReference handle)
    {
        try
        {
            await handle.InvokeVoidAsync("dispose");
            await handle.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The page is gone, and the listeners with it.
        }
    }

    public record DialogRequest(Action? OnClose) : BaseDialogRequest(OnClose);
}
