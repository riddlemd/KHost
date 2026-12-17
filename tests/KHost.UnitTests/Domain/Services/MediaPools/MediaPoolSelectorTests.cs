using KHost.Abstractions.Models;
using KHost.Domain.Services.MediaPools;

namespace KHost.UnitTests.Domain.Services.MediaPools;

// Every mode is exercised against a seeded Random rather than trusted: a pick that repeats, or a
// nested pool that never gets reached, is silence or the same jingle twice in a row.
public class MediaPoolSelectorTests
{
    private static readonly Guid _trackA = Guid.NewGuid();
    private static readonly Guid _trackB = Guid.NewGuid();
    private static readonly Guid _trackC = Guid.NewGuid();

    private static MediaPool Pool(
        PoolSelectionMode mode,
        int noRepeat,
        params MediaPoolEntry[] entries) => new()
        {
            Id = Guid.NewGuid(),
            Name = "pool",
            SelectionMode = mode,
            NoRepeatCount = noRepeat,
            Entries = [.. entries],
        };

    private static MediaPoolEntry Track(Guid mediaId, int position = 0, int weight = 1)
        => new() { Id = Guid.NewGuid(), MediaId = mediaId, Position = position, Weight = weight };

    private static MediaPoolEntry Child(Guid poolId, int position = 0, int weight = 1)
        => new() { Id = Guid.NewGuid(), ChildPoolId = poolId, Position = position, Weight = weight };

    /// <summary>The media behind the picked entry, which is what every case here is about.</summary>
    private static Guid? Select(MediaPool root, PoolSelectionState state, Random random, params MediaPool[] others)
    {
        var byId = others.ToDictionary(p => p.Id);
        return MediaPoolSelector.SelectNext(root, byId, state, random)?.MediaId;
    }

    private static MediaPoolEntry? SelectEntry(MediaPool root, PoolSelectionState state, Random random, params MediaPool[] others)
        => MediaPoolSelector.SelectNext(root, others.ToDictionary(p => p.Id), state, random);

    // An audio-only ad (a radio-style spot over whatever is already on screen) carries no
    // MediaId at all, so a filter that only looks there makes the whole entry unreachable.
    [Fact]
    public void SelectNext_AnEntryWithOnlyAudio_IsStillPicked()
    {
        var audioId = Guid.NewGuid();
        var pool = Pool(PoolSelectionMode.Sequential, 0,
            new MediaPoolEntry { Id = Guid.NewGuid(), AudioMediaId = audioId });

        var picked = SelectEntry(pool, new PoolSelectionState(), new Random(1));

        Assert.Equal(audioId, picked?.AudioMediaId);
    }

    [Fact]
    public void SelectNext_AnEntryWithNeitherMediaNorPool_IsSkipped()
    {
        var pool = Pool(PoolSelectionMode.Sequential, 0,
            new MediaPoolEntry { Id = Guid.NewGuid(), Position = 0 },
            Track(_trackA, position: 1));

        Assert.Equal(_trackA, Select(pool, new PoolSelectionState(), new Random(1)));
    }

    // Two entries for the same track (a host weighting it by listing it twice) must not let it
    // play back to back, so the window remembers the media rather than the line.
    [Fact]
    public void SelectNext_TheSameTrackListedTwice_StillHonoursTheNoRepeatWindow()
    {
        var pool = Pool(PoolSelectionMode.Shuffle, noRepeat: 1,
            Track(_trackA), Track(_trackA), Track(_trackB));

        var state = new PoolSelectionState();
        var random = new Random(9);

        Guid? previous = null;
        for (var i = 0; i < 40; i++)
        {
            var pick = Select(pool, state, random);

            Assert.NotEqual(previous, pick);
            previous = pick;
        }
    }

    [Fact]
    public void SelectNext_EmptyPool_ReturnsNull()
    {
        var pool = Pool(PoolSelectionMode.Shuffle, 0);

        Assert.Null(Select(pool, new PoolSelectionState(), new Random(1)));
    }

    [Fact]
    public void SelectNext_Sequential_WalksEntriesInPositionOrder()
    {
        var pool = Pool(PoolSelectionMode.Sequential, 0,
            Track(_trackB, position: 1), Track(_trackA, position: 0), Track(_trackC, position: 2));

        var state = new PoolSelectionState();
        var random = new Random(1);

        Assert.Equal(_trackA, Select(pool, state, random));
        Assert.Equal(_trackB, Select(pool, state, random));
        Assert.Equal(_trackC, Select(pool, state, random));
    }

    [Fact]
    public void SelectNext_Sequential_WrapsAtTheEnd()
    {
        var pool = Pool(PoolSelectionMode.Sequential, 0,
            Track(_trackA, position: 0), Track(_trackB, position: 1));

        var state = new PoolSelectionState();
        var random = new Random(1);

        Select(pool, state, random);
        Select(pool, state, random);

        Assert.Equal(_trackA, Select(pool, state, random));
    }

    [Fact]
    public void SelectNext_Weighted_FavoursTheHeavierEntry()
    {
        var pool = Pool(PoolSelectionMode.Weighted, 0,
            Track(_trackA, weight: 9), Track(_trackB, weight: 1));

        var state = new PoolSelectionState();
        var random = new Random(20260824);

        var heavy = 0;
        for (var i = 0; i < 1000; i++)
        {
            if (Select(pool, state, random) == _trackA)
                heavy++;
        }

        // A 9:1 split lands near 900; the band is wide enough to survive the seed changing but
        // narrow enough that ignoring weight entirely (500) fails.
        Assert.InRange(heavy, 820, 960);
    }

    [Fact]
    public void SelectNext_Weighted_ZeroWeightEntryIsNeverPicked()
    {
        var pool = Pool(PoolSelectionMode.Weighted, 0,
            Track(_trackA, weight: 1), Track(_trackB, weight: 0));

        var state = new PoolSelectionState();
        var random = new Random(7);

        for (var i = 0; i < 200; i++)
            Assert.Equal(_trackA, Select(pool, state, random));
    }

    [Fact]
    public void SelectNext_WeightedWithEveryWeightZero_ReturnsNull()
    {
        var pool = Pool(PoolSelectionMode.Weighted, 0,
            Track(_trackA, weight: 0), Track(_trackB, weight: 0));

        Assert.Null(Select(pool, new PoolSelectionState(), new Random(1)));
    }

    // Drawn repeatedly rather than twice: with two tracks and a shuffle, one pair of picks differs
    // half the time by luck alone, so a two-call version passes with the window switched off.
    [Fact]
    public void SelectNext_NoRepeatWindowOfOne_NeverPlaysTheSameTrackTwiceRunning()
    {
        var pool = Pool(PoolSelectionMode.Shuffle, noRepeat: 1, Track(_trackA), Track(_trackB));

        var state = new PoolSelectionState();
        var random = new Random(3);

        Guid? previous = null;
        for (var i = 0; i < 50; i++)
        {
            var pick = Select(pool, state, random);

            Assert.NotEqual(previous, pick);
            previous = pick;
        }
    }

    [Fact]
    public void SelectNext_NoRepeatWindowOfTwo_KeepsATrackOutForTwoFurtherPicks()
    {
        var pool = Pool(PoolSelectionMode.Shuffle, noRepeat: 2,
            Track(_trackA), Track(_trackB), Track(_trackC));

        var state = new PoolSelectionState();
        var random = new Random(11);

        var picks = new List<Guid?>();
        for (var i = 0; i < 30; i++)
            picks.Add(Select(pool, state, random));

        for (var i = 2; i < picks.Count; i++)
            Assert.DoesNotContain(picks[i], picks.GetRange(i - 2, 2));
    }

    // A pool smaller than its own no-repeat window would have nothing eligible, and silence in
    // the room is worse than a repeat, so the window is relaxed rather than obeyed.
    [Fact]
    public void SelectNext_PoolSmallerThanItsNoRepeatWindow_StillPlays()
    {
        var pool = Pool(PoolSelectionMode.Shuffle, noRepeat: 5, Track(_trackA));

        var state = new PoolSelectionState();
        var random = new Random(4);

        Assert.Equal(_trackA, Select(pool, state, random));
        Assert.Equal(_trackA, Select(pool, state, random));
    }

    [Fact]
    public void SelectNext_NestedPool_ReturnsATrackFromTheChild()
    {
        var child = Pool(PoolSelectionMode.Sequential, 0, Track(_trackC));
        var root = Pool(PoolSelectionMode.Sequential, 0, Child(child.Id));

        Assert.Equal(_trackC, Select(root, new PoolSelectionState(), new Random(1), child));
    }

    // The child's own mode governs inside it, which is the point of nesting: a weighted root can
    // hold a sequential sub-playlist without either knowing about the other.
    [Fact]
    public void SelectNext_NestedPool_UsesTheChildsOwnSelectionMode()
    {
        var child = Pool(PoolSelectionMode.Sequential, 0,
            Track(_trackA, position: 0), Track(_trackB, position: 1));
        var root = Pool(PoolSelectionMode.Weighted, 0, Child(child.Id, weight: 1));

        var state = new PoolSelectionState();
        var random = new Random(5);

        Assert.Equal(_trackA, Select(root, state, random, child));
        Assert.Equal(_trackB, Select(root, state, random, child));
    }

    [Fact]
    public void SelectNext_EntryPointingAtAMissingPool_IsSkipped()
    {
        var root = Pool(PoolSelectionMode.Sequential, 0,
            Child(Guid.NewGuid(), position: 0), Track(_trackA, position: 1));

        Assert.Equal(_trackA, Select(root, new PoolSelectionState(), new Random(1)));
    }

    [Fact]
    public void SelectNext_EmptyNestedPool_FallsBackToASiblingTrack()
    {
        var empty = Pool(PoolSelectionMode.Shuffle, 0);
        var root = Pool(PoolSelectionMode.Sequential, 0,
            Child(empty.Id, position: 0), Track(_trackA, position: 1));

        Assert.Equal(_trackA, Select(root, new PoolSelectionState(), new Random(1), empty));
    }

    // Saving rejects a cycle, so this only happens to rows edited outside the app, but it must
    // terminate rather than hang the console mid-show.
    [Fact]
    public void SelectNext_PoolThatReachesItself_TerminatesAndReturnsTheReachableTrack()
    {
        var a = Pool(PoolSelectionMode.Sequential, 0);
        var b = Pool(PoolSelectionMode.Sequential, 0);

        a.Entries = [Child(b.Id, position: 0), Track(_trackA, position: 1)];
        b.Entries = [Child(a.Id, position: 0)];

        Assert.Equal(_trackA, Select(a, new PoolSelectionState(), new Random(1), b));
    }

    [Fact]
    public void SelectNext_TwoPoolsSharingAChild_ReachesItFromBothBranches()
    {
        var shared = Pool(PoolSelectionMode.Sequential, 0, Track(_trackC));
        var left = Pool(PoolSelectionMode.Sequential, 0, Child(shared.Id));
        var right = Pool(PoolSelectionMode.Sequential, 0, Child(shared.Id));
        var root = Pool(PoolSelectionMode.Sequential, 0,
            Child(left.Id, position: 0), Child(right.Id, position: 1));

        var state = new PoolSelectionState();
        var random = new Random(1);

        // The second descent must not mistake the shared pool for a cycle just because the first
        // branch already walked through it.
        Assert.Equal(_trackC, Select(root, state, random, left, right, shared));
        Assert.Equal(_trackC, Select(root, state, random, left, right, shared));
    }

    [Fact]
    public void SelectNext_RecordsThePickInHistory()
    {
        var pool = Pool(PoolSelectionMode.Sequential, noRepeat: 3, Track(_trackA));
        var state = new PoolSelectionState();

        Select(pool, state, new Random(1));

        Assert.Equal(_trackA, Assert.Single(state.Recent));
    }

    private static MediaPoolEntry Spot(Guid picture, Guid? voiceover, int position)
        => new() { Id = Guid.NewGuid(), MediaId = picture, AudioMediaId = voiceover, Position = position };

    private static List<int> Picks(MediaPool pool, int count, int seed = 1)
    {
        var state = new PoolSelectionState();
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => pool.Entries.IndexOf(SelectEntry(pool, state, random)!))];
    }

    // One venue card with two spoken specials is two ads, not one listed twice: "In the order
    // below" plays them in order. The window keyed on the picture alone gave 0,3,1,3,0,2,3,0.
    [Fact]
    public void SelectNext_Sequential_SameStillWithTwoVoiceovers_FollowsTheOrder()
    {
        var logo = Guid.NewGuid();
        var pool = Pool(PoolSelectionMode.Sequential, noRepeat: 1,
            Spot(logo, Guid.NewGuid(), 0), Spot(logo, Guid.NewGuid(), 1), Track(_trackA, 2), Track(_trackB, 3));

        Assert.Equal([0, 1, 2, 3, 0, 1, 2, 3], Picks(pool, 8));
    }

    // Shuffle reads the same window: the second special was blocked by the first, so after one
    // of them the other never came next.
    [Fact]
    public void SelectNext_Shuffle_SameStillWithTwoVoiceovers_AlternatesUnderAWindowOfOne()
    {
        var logo = Guid.NewGuid();
        var pool = Pool(PoolSelectionMode.Shuffle, noRepeat: 1,
            Spot(logo, Guid.NewGuid(), 0), Spot(logo, Guid.NewGuid(), 1));

        var picks = Picks(pool, 40);

        Assert.All(picks.Zip(picks.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
    }

    // Control: the same picture with the same voiceover on two lines is a doubled listing, which
    // the window still keeps apart, as for break music.
    [Fact]
    public void SelectNext_TheSameSpotListedTwice_StillHonoursTheNoRepeatWindow()
    {
        var logo = Guid.NewGuid();
        var voice = Guid.NewGuid();
        var pool = Pool(PoolSelectionMode.Shuffle, noRepeat: 1,
            Spot(logo, voice, 0), Spot(logo, voice, 1), Track(_trackA, 2));

        var picks = Picks(pool, 40, seed: 9);

        Assert.All(picks.Zip(picks.Skip(1)), pair =>
            Assert.False(pair.First != 2 && pair.Second != 2, $"the spot played twice running: {pair}"));
    }

    // Control for break music: a track listed twice in order is still one track to the window,
    // so the second listing is passed over rather than played straight after the first.
    [Fact]
    public void SelectNext_Sequential_TheSameTrackListedTwice_IsNotPlayedTwiceRunning()
    {
        var pool = Pool(PoolSelectionMode.Sequential, noRepeat: 1,
            Track(_trackA, 0), Track(_trackA, 1), Track(_trackB, 2));

        var state = new PoolSelectionState();
        var random = new Random(1);
        var picks = Enumerable.Range(0, 9).Select(_ => Select(pool, state, random)).ToList();

        Assert.All(picks.Zip(picks.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
    }

    /// <summary>What an ad press counts as "every line": each line the pick could hand back, from the
    /// playlist and the playlists it nests; a nested playlist reached twice, a line with nothing on it
    /// and a playlist that is gone add nothing.</summary>
    [Fact]
    public void CountLines_CountsEachLineThePickCanReachOnce()
    {
        var shared = Pool(PoolSelectionMode.Shuffle, 0, Track(_trackB), Track(_trackC, position: 1));
        var middle = Pool(PoolSelectionMode.Shuffle, 0, Child(shared.Id));
        var root = Pool(PoolSelectionMode.Shuffle, 3,
            Track(_trackA),
            new MediaPoolEntry { Id = Guid.NewGuid(), AudioMediaId = Guid.NewGuid(), Position = 1 },
            new MediaPoolEntry { Id = Guid.NewGuid(), Position = 2 },
            Child(shared.Id, position: 3),
            Child(middle.Id, position: 4),
            Child(Guid.NewGuid(), position: 5));

        Assert.Equal(4, MediaPoolSelector.CountLines(root, new[] { shared, middle }.ToDictionary(p => p.Id)));
    }

    /// <summary>A playlist reaching itself (rows edited outside the app) is counted once, not forever.</summary>
    [Fact]
    public void CountLines_APlaylistThatReachesItself_IsCountedOnce()
    {
        var root = Pool(PoolSelectionMode.Shuffle, 0, Track(_trackA));
        root.Entries.Add(Child(root.Id, position: 1));

        Assert.Equal(1, MediaPoolSelector.CountLines(root, new Dictionary<Guid, MediaPool> { [root.Id] = root }));
    }
}
