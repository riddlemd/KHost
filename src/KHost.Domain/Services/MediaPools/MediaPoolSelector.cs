using KHost.Abstractions.Models;

namespace KHost.Domain.Services.MediaPools;

/// <summary>Picks the next media from a pool tree, pure and seedable so random modes are testable.</summary>
public static class MediaPoolSelector
{
    /// <summary>Backstop for a pool graph that references itself: saving rejects a cycle.</summary>
    /// <remarks>Reaching this means rows were edited outside the app.</remarks>
    private const int MaxDepth = 16;

    /// <summary>Null when the tree holds nothing playable; tries no-repeat, then ignores it.</summary>
    public static MediaPoolEntry? SelectNext(
        MediaPool root,
        IReadOnlyDictionary<Guid, MediaPool> poolsById,
        PoolSelectionState state,
        Random random)
    {
        var picked = Select(root, poolsById, state, random, enforceNoRepeat: true, [], 0)
            ?? Select(root, poolsById, state, random, enforceNoRepeat: false, [], 0);

        if (picked is not null)
            state.Remember(IdentityOf(picked), root.NoRepeatCount);

        return picked;
    }

    /// <summary>How many distinct lines <see cref="SelectNext"/> can hand back from the tree: the
    /// playlist's own and those of every playlist it nests, a line reached twice counted once.</summary>
    /// <remarks>Counts what the pick would consider, whatever its mode, weights or no-repeat window
    /// say about reaching it.</remarks>
    internal static int CountLines(MediaPool root, IReadOnlyDictionary<Guid, MediaPool> poolsById)
    {
        var lines = new HashSet<Guid>();
        Collect(root, poolsById, lines, [], 0);
        return lines.Count;

        static void Collect(MediaPool pool, IReadOnlyDictionary<Guid, MediaPool> poolsById, HashSet<Guid> lines, HashSet<Guid> visited, int depth)
        {
            if (depth >= MaxDepth || !visited.Add(pool.Id))
                return;

            foreach (var entry in pool.Entries)
            {
                if (!IsCandidate(entry, poolsById))
                    continue;

                if (entry.ChildPoolId is { } childId)
                    Collect(poolsById[childId], poolsById, lines, visited, depth + 1);
                else
                    lines.Add(entry.Id);
            }

            visited.Remove(pool.Id);
        }
    }

    private static MediaPoolEntry? Select(
        MediaPool pool,
        IReadOnlyDictionary<Guid, MediaPool> poolsById,
        PoolSelectionState state,
        Random random,
        bool enforceNoRepeat,
        HashSet<Guid> visited,
        int depth)
    {
        if (depth >= MaxDepth || !visited.Add(pool.Id))
            return null;

        try
        {
            var candidates = pool.Entries
                .Where(e => IsCandidate(e, poolsById))
                .OrderBy(e => e.Position)
                .ToList();

            // Entries are dropped as they are ruled out, so a pool whose first pick is blocked
            // keeps trying its siblings rather than reporting the whole subtree as empty.
            while (candidates.Count > 0)
            {
                var index = PickIndex(pool, candidates, state, random);
                if (index < 0)
                    return null;

                var entry = candidates[index];

                if (!entry.IsPool)
                {
                    if (!enforceNoRepeat || !IsBlocked(IdentityOf(entry), pool.NoRepeatCount, state))
                        return entry;
                }
                else if (poolsById.TryGetValue(entry.ChildPoolId!.Value, out var child))
                {
                    var nested = Select(child, poolsById, state, random, enforceNoRepeat, visited, depth + 1);
                    if (nested is not null)
                        return nested;
                }

                candidates.RemoveAt(index);
            }

            return null;
        }
        finally
        {
            // Removed on the way out so a pool reachable down two separate branches is not
            // mistaken for a cycle the second time it is reached.
            visited.Remove(pool.Id);
        }
    }

    /// <summary>Whether the pick considers <paramref name="entry"/>: a nested playlist that exists, or
    /// a line with a picture or a sound.</summary>
    /// <remarks>The one statement for both the pick and <see cref="CountLines"/>: the ad press stops
    /// once it has tried as many lines as were counted, so the two must agree.</remarks>
    private static bool IsCandidate(MediaPoolEntry entry, IReadOnlyDictionary<Guid, MediaPool> poolsById)
        => entry.ChildPoolId is { } childId
            ? poolsById.ContainsKey(childId)
            : entry.MediaId is not null || entry.AudioMediaId is not null;

    /// <summary>The id the no-repeat window remembers, so a doubled listing does not repeat.</summary>
    /// <remarks>A line's picture and voiceover together make the ad: one venue card with two spoken
    /// specials is two ads, and keyed on the picture alone the second was a "repeat" of the first,
    /// which scrambled "In the order below". A plain media line (all of break music) is its media,
    /// so a track listed twice still counts once.</remarks>
    private static Guid IdentityOf(MediaPoolEntry entry)
        => entry is { MediaId: { } picture, AudioMediaId: { } voiceover }
            ? Combined(picture, voiceover)
            : entry.MediaId ?? entry.AudioMediaId ?? entry.Id;

    /// <summary>One id standing for the pair; order matters, and it is no row's own id.</summary>
    private static Guid Combined(Guid picture, Guid voiceover)
    {
        Span<byte> bytes = stackalloc byte[16];
        Span<byte> other = stackalloc byte[16];
        picture.TryWriteBytes(bytes);
        voiceover.TryWriteBytes(other);

        for (var i = 0; i < bytes.Length; i++)
            bytes[i] ^= other[bytes.Length - 1 - i];

        return new Guid(bytes);
    }

    private static bool IsBlocked(Guid mediaId, int noRepeatCount, PoolSelectionState state)
    {
        if (noRepeatCount <= 0)
            return false;

        var window = Math.Min(noRepeatCount, state.Recent.Count);

        for (var i = state.Recent.Count - window; i < state.Recent.Count; i++)
        {
            if (state.Recent[i] == mediaId)
                return true;
        }

        return false;
    }

    private static int PickIndex(MediaPool pool, List<MediaPoolEntry> candidates, PoolSelectionState state, Random random)
        => pool.SelectionMode switch
        {
            PoolSelectionMode.Sequential => NextSequential(pool, candidates, state),
            PoolSelectionMode.Weighted => NextWeighted(candidates, random),
            _ => random.Next(candidates.Count),
        };

    private static int NextSequential(MediaPool pool, List<MediaPoolEntry> candidates, PoolSelectionState state)
    {
        // The cursor counts picks rather than indexing the list, because entries drop out of
        // candidates as they are ruled out and an index into a shrinking list would skip around.
        var cursor = state.Cursors.TryGetValue(pool.Id, out var stored) ? stored : 0;

        state.Cursors[pool.Id] = cursor + 1;

        return cursor % candidates.Count;
    }

    private static int NextWeighted(List<MediaPoolEntry> candidates, Random random)
    {
        var total = candidates.Sum(e => Math.Max(e.Weight, 0));

        // Every weight at zero is the host excluding the lot, not an invitation to pick evenly.
        if (total <= 0)
            return -1;

        var roll = random.Next(total);

        for (var i = 0; i < candidates.Count; i++)
        {
            roll -= Math.Max(candidates[i].Weight, 0);

            if (roll < 0)
                return i;
        }

        return candidates.Count - 1;
    }
}
