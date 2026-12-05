using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Services;

/// <summary>Reads and saves the machine's sound board, kept in the JSON cache.</summary>
public interface ISoundBoardService
{
    Task<SoundBoard> LoadAsync();

    /// <summary>Puts <paramref name="button"/> in its slot, replacing what was there.</summary>
    Task SaveButtonAsync(SoundBoardPad button);

    Task ClearAsync(int slot);

    /// <summary>Moves the pad in <paramref name="from"/> to <paramref name="to"/>, swapping with the
    /// pad there if there is one.</summary>
    Task MoveAsync(int from, int to);

    /// <summary>Puts <paramref name="pad"/> in <paramref name="song"/>'s row, replacing what was there.</summary>
    Task SaveSongPadAsync(Guid song, SoundBoardPad pad);

    Task ClearSongPadAsync(Guid song, int slot);

    /// <summary>Moves a pad within <paramref name="song"/>'s row, swapping with the pad there if any.</summary>
    Task MoveSongPadAsync(Guid song, int from, int to);

    /// <summary>Copies the board pad in <paramref name="from"/> into an empty slot of
    /// <paramref name="song"/>'s row; the board keeps it.</summary>
    Task CopyToSongAsync(int from, Guid song, int to);
}

/// <inheritdoc />
/// <remarks>A read-change-save: an unreadable saved board is refused rather than written over, so
/// the pads a host set up can still be recovered.</remarks>
public sealed class SoundBoardService(ICacheService cache, ILogger<SoundBoardService> logger) : ISoundBoardService
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<SoundBoard> LoadAsync()
        => (await cache.LoadEntryAsync<SoundBoard>(SoundBoard.CacheKey)).Value ?? SoundBoard.Starter();

    public Task SaveButtonAsync(SoundBoardPad button)
    {
        if (button.Slot is < 0 or >= SoundBoard.Slots)
            throw new ArgumentOutOfRangeException(nameof(button), button.Slot, "No such pad.");

        var saved = Tidied(button);

        return MutateAsync(board =>
        {
            board.Pads.RemoveAll(b => b.Slot == saved.Slot);
            board.Pads.Add(saved);
            board.Pads.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        });
    }

    public Task ClearAsync(int slot) => MutateAsync(board => board.Pads.RemoveAll(b => b.Slot == slot));

    /// <remarks>A pad takes its new slot's key: keys belong to places on the board, not to pads.</remarks>
    public async Task MoveAsync(int from, int to)
    {
        if (from is < 0 or >= SoundBoard.Slots) throw new ArgumentOutOfRangeException(nameof(from), from, "No such pad.");
        if (to is < 0 or >= SoundBoard.Slots) throw new ArgumentOutOfRangeException(nameof(to), to, "No such pad.");

        // Nothing to move, so nothing to write: a drop where it started, or from an empty slot.
        if (from == to || (await LoadAsync()).At(from) is null) return;

        await MutateAsync(board =>
        {
            var moving = board.Pads.FirstOrDefault(p => p.Slot == from);
            if (moving is null) return;

            var there = board.Pads.FirstOrDefault(p => p.Slot == to);
            moving.Slot = to;
            if (there is not null) there.Slot = from;

            board.Pads.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        });
    }

    public Task SaveSongPadAsync(Guid song, SoundBoardPad pad)
    {
        CheckSongSlot(pad.Slot, nameof(pad));
        var saved = Tidied(pad);

        return MutateAsync(board => Put(board, song, saved));
    }

    public Task ClearSongPadAsync(Guid song, int slot) => MutateAsync(board =>
    {
        if (board.Songs.FirstOrDefault(s => s.MediaId == song) is not { } row) return;

        row.Pads.RemoveAll(p => p.Slot == slot);
        // A song with no pads left is forgotten, so the file holds only songs that have some.
        if (row.Pads.Count == 0) board.Songs.Remove(row);
    });

    public async Task MoveSongPadAsync(Guid song, int from, int to)
    {
        CheckSongSlot(from, nameof(from));
        CheckSongSlot(to, nameof(to));

        if (from == to || (await LoadAsync()).SongPadAt(song, from) is null) return;

        await MutateAsync(board =>
        {
            if (board.Songs.FirstOrDefault(s => s.MediaId == song) is not { } row
                || row.Pads.FirstOrDefault(p => p.Slot == from) is not { } moving) return;

            var there = row.Pads.FirstOrDefault(p => p.Slot == to);
            moving.Slot = to;
            if (there is not null) there.Slot = from;

            row.Pads.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        });
    }

    /// <remarks>Only onto an empty slot: a copy never writes over a pad the host gave the song.</remarks>
    public async Task CopyToSongAsync(int from, Guid song, int to)
    {
        if (from is < 0 or >= SoundBoard.Slots) throw new ArgumentOutOfRangeException(nameof(from), from, "No such pad.");
        CheckSongSlot(to, nameof(to));

        var board = await LoadAsync();
        if (board.At(from) is null || board.SongPadAt(song, to) is not null) return;

        await MutateAsync(saved =>
        {
            if (saved.At(from) is not { } pad || saved.SongPadAt(song, to) is not null) return;

            var copy = pad.Copy();
            copy.Slot = to;
            Put(saved, song, copy);
        });
    }

    private static void Put(SoundBoard board, Guid song, SoundBoardPad pad)
    {
        var row = board.Songs.FirstOrDefault(s => s.MediaId == song);
        if (row is null)
        {
            row = new SongPads { MediaId = song };
            board.Songs.Add(row);
        }

        row.Pads.RemoveAll(p => p.Slot == pad.Slot);
        row.Pads.Add(pad);
        row.Pads.Sort((a, b) => a.Slot.CompareTo(b.Slot));
    }

    private static void CheckSongSlot(int slot, string name)
    {
        if (slot is < 0 or >= SoundBoard.SongSlots)
            throw new ArgumentOutOfRangeException(name, slot, "No such pad in the song row.");
    }

    /// <summary>A pad as saved: name trimmed, volume in range, one sound (a library clip wins, then a
    /// built-in, then a sound pack's).</summary>
    private static SoundBoardPad Tidied(SoundBoardPad pad)
    {
        var saved = pad.Copy();
        saved.Name = saved.Name.Trim();
        saved.Volume = Math.Clamp(saved.Volume, 0, 1);
        if (saved.MediaId is not null)
            saved.Clip = null;

        if (saved.MediaId is not null || BuiltInSounds.Find(saved.Clip) is not null || !saved.IsFromPack)
        {
            saved.PluginId = null;
            saved.PluginSound = null;
            saved.PluginName = null;
        }

        return saved;
    }

    private async Task MutateAsync(Action<SoundBoard> change)
    {
        await _lock.WaitAsync();

        try
        {
            var entry = await cache.LoadEntryAsync<SoundBoard>(SoundBoard.CacheKey);
            if (entry.Status == CacheEntryStatus.Unreadable)
            {
                logger.LogError("Refused to save the sound board: the saved sound-board.json in the cache folder cannot be read");

                throw new KHostException(
                    "KHost couldn't read the saved sound board, so it didn't save this change over it.",
                    "Repair or remove sound-board.json in KHost's cache folder, then try again.",
                    "KH-SOUND-BOARD-UNREADABLE");
            }

            // The first change is made to the starter board, so the built-in pads stay.
            var board = entry.Value ?? SoundBoard.Starter();
            change(board);

            await cache.SaveAsync(SoundBoard.CacheKey, board);
        }
        finally
        {
            _lock.Release();
        }
    }
}
