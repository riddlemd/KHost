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

        var saved = button.Copy();
        saved.Name = saved.Name.Trim();
        saved.Volume = Math.Clamp(saved.Volume, 0, 1);

        // A pad plays one sound: a library clip wins over a built-in one.
        if (saved.MediaId is not null)
            saved.Clip = null;

        return MutateAsync(board =>
        {
            board.Pads.RemoveAll(b => b.Slot == saved.Slot);
            board.Pads.Add(saved);
            board.Pads.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        });
    }

    public Task ClearAsync(int slot) => MutateAsync(board => board.Pads.RemoveAll(b => b.Slot == slot));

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
