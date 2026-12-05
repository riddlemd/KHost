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
/// through the room. Each pad is edited in place.</summary>
public partial class SoundBoardDialog
{
    private const string _rootClassName = "kh-sound-board";

    [Inject] private ISoundBoardService SoundBoards { get; set; } = default!;
    [Inject] private IMediaService Media { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private SoundBoard _board = new();
    private SoundBoardPad? _editing;
    private ElementReference _boardRef;
    private IJSObjectReference? _module;
    private IJSObjectReference? _handle;
    private bool _disposed;

    protected override async Task OnInitializedAsync() => _board = await SoundBoards.LoadAsync();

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
        => _editing = _board.At(slot)?.Copy() ?? new SoundBoardPad { Slot = slot };

    private void CancelEdit() => _editing = null;

    // --- moving a pad by dragging it onto another slot; the two swap ---

    /// <summary>The slot a pad is being dragged from, while one is.</summary>
    private int? _dragFrom;

    /// <summary>The slot the dragged pad is over, marked so the host sees where it lands.</summary>
    private int? _dropAt;

    private void DragStart(int slot)
    {
        // A pad's editor holds a copy of it; moving the pad under it would save it back in its old place.
        if (_editing is not null) return;

        _dragFrom = slot;
        _dropAt = null;
    }

    private void DragEnter(int slot)
    {
        if (_dragFrom is not null) _dropAt = slot;
    }

    private void DragEnd()
    {
        _dragFrom = null;
        _dropAt = null;
    }

    private async Task DropAsync(int slot)
    {
        // A drop from outside the board (a file off the desktop) carries no pad.
        if (_dragFrom is not { } from)
            return;

        DragEnd();

        if (from != slot)
            await TryAsync(() => SoundBoards.MoveAsync(from, slot));
    }

    private string? DragClass(int slot)
        => slot == _dragFrom ? $"{_rootClassName}__pad--dragging"
            : slot == _dropAt && _dragFrom is not null ? $"{_rootClassName}__pad--drop"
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

        if (string.IsNullOrWhiteSpace(pad.Name))
            pad.Name = "Sound " + SoundBoard.KeyLabel(pad.Slot);

        if (await TryAsync(() => SoundBoards.SaveButtonAsync(pad)))
            _editing = null;
    }

    private async Task ClearAsync()
    {
        if (_editing is null)
            return;

        if (await TryAsync(() => SoundBoards.ClearAsync(_editing.Slot)))
            _editing = null;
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
