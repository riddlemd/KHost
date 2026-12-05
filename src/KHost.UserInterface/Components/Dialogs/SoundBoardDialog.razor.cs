using System.Globalization;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Endpoints;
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

    private SoundBoard _board = new();
    private SoundBoardPad? _editing;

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
        _board = await SoundBoards.LoadAsync();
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
        _handle = await module.InvokeAsync<IJSObjectReference>("init", _boardRef);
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

    private string? DragClass(int slot)
        => !_dragFromSong && slot == _dragFrom ? $"{_rootClassName}__pad--dragging"
            : !_dropInSong && slot == _dropAt && _dragFrom is { } from && CanDrop(from, _dragFromSong, slot, false) ? $"{_rootClassName}__pad--drop"
            : null;

    private string? SongDragClass(int slot)
        => _dragFromSong && slot == _dragFrom ? $"{_rootClassName}__pad--dragging"
            : _dropInSong && slot == _dropAt && _dragFrom is { } from && CanDrop(from, _dragFromSong, slot, true) ? $"{_rootClassName}__pad--drop"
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
            _board = await SoundBoards.LoadAsync();
            return true;
        }
        catch (KHostException ex)
        {
            Flash.Show(ex.Message, FlashType.Warning);
            return false;
        }
    }

    /// <summary>Where the console fetches a pad's clip: the library route, or a built-in file.</summary>
    internal static string? UrlOf(SoundBoardPad pad)
        => pad.MediaId is { } id ? SoundBoardEndpoints.PathFor(id)
            : BuiltInSounds.Find(pad.Clip) is { } sound ? BuiltInSounds.UrlFor(sound)
            : null;

    private static int Percent(double volume) => (int)Math.Round(Math.Clamp(volume, 0, 1) * 100);

    private static string VolumeText(double volume) => Math.Clamp(volume, 0, 1).ToString("0.##", CultureInfo.InvariantCulture);

    private void OnBuiltInPicked(ChangeEventArgs e)
    {
        if (_editing is null)
            return;

        var sound = BuiltInSounds.Find(e.Value?.ToString());
        var oldName = BuiltInSounds.Find(_editing.Clip)?.Name;
        _editing.Clip = sound?.File;

        if (sound is null)
            return;

        _editing.MediaId = null;

        // A blank name, or the last built-in's own, follows the sound picked.
        if (string.IsNullOrWhiteSpace(_editing.Name) || _editing.Name == oldName)
            _editing.Name = sound.Name;
    }

    private void OnVolumeInput(ChangeEventArgs e)
    {
        if (_editing is not null
            && double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
            _editing.Volume = Math.Clamp(percent / 100, 0, 1);
    }

    /// <summary>Plays the sound being edited at the volume being set, before it's saved.</summary>
    private async Task TryItAsync()
    {
        if (_editing is not null && UrlOf(_editing) is { } url && _handle is not null)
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

        try
        {
            if (_handle is not null)
            {
                await _handle.InvokeVoidAsync("dispose");
                await _handle.DisposeAsync();
            }

            if (_module is not null)
                await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The page is gone, and the listeners with it.
        }
    }

    public record DialogRequest(Action? OnClose) : BaseDialogRequest(OnClose);
}
