using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.SoundBoards;

public class SoundBoardServiceTests
{
    private readonly ICacheService _cache = Substitute.For<ICacheService>();
    private KHost.UserInterface.Models.SoundBoard? _saved;

    public SoundBoardServiceTests()
    {
        _cache.LoadEntryAsync<KHost.UserInterface.Models.SoundBoard>(KHost.UserInterface.Models.SoundBoard.CacheKey)
            .Returns(_ => _saved is null
                ? new CacheEntry<KHost.UserInterface.Models.SoundBoard>(CacheEntryStatus.Missing, null)
                : new CacheEntry<KHost.UserInterface.Models.SoundBoard>(CacheEntryStatus.Loaded, _saved));
        _cache.SaveAsync(KHost.UserInterface.Models.SoundBoard.CacheKey, Arg.Any<KHost.UserInterface.Models.SoundBoard>())
            .Returns(call => { _saved = call.Arg<KHost.UserInterface.Models.SoundBoard>(); return Task.CompletedTask; });
    }

    private SoundBoardService Service() => new(_cache, NullLogger<SoundBoardService>.Instance);

    [Fact]
    public async Task NothingSaved_IsTheStarterBoard_OfBuiltInSounds()
    {
        var board = await Service().LoadAsync();

        Assert.Equal(BuiltInSounds.All.Count, board.Pads.Count);
        Assert.All(board.Pads, pad =>
        {
            Assert.True(pad.HasSound);
            Assert.Null(pad.MediaId);
            Assert.Equal(BuiltInSounds.All.Single(s => s.File == pad.Clip).Volume, pad.Volume);
        });
        // Every built-in starts half way: the files are loud enough that half is a live room's
        // level, leaving the top half of each bar for a host to turn one up.
        Assert.All(board.Pads, pad => Assert.Equal(0.5, pad.Volume));
        Assert.Equal("Airhorn", board.At(0)!.Name);
        Assert.Equal("Boathorn", board.At(8)!.Name);
        Assert.Equal("FAHH", board.At(16)!.Name);
    }

    [Fact]
    public async Task TheFirstChange_KeepsTheRestOfTheStarterBoard()
    {
        await Service().SaveButtonAsync(new SoundBoardPad { Slot = 23, Name = "Mine", MediaId = Guid.NewGuid() });

        Assert.Equal(BuiltInSounds.All.Count + 1, _saved!.Pads.Count);
        Assert.Equal("airhorn.mp3", _saved.At(0)!.Clip);
    }

    [Fact]
    public void EveryBuiltInSound_HasItsOwnSlot_AndItsFileShipsWithKHost()
    {
        Assert.Equal(BuiltInSounds.All.Count, BuiltInSounds.All.Select(s => s.Slot).Distinct().Count());
        Assert.All(BuiltInSounds.All, sound =>
        {
            Assert.InRange(sound.Slot, 0, KHost.UserInterface.Models.SoundBoard.Slots - 1);
            Assert.InRange(sound.Colour, 0, KHost.UserInterface.Models.SoundBoard.Colours.Count - 1);
            Assert.True(File.Exists(Path.Combine(RepoRoot(), "src", "KHost.UserInterface", "wwwroot", "sounds", "board", sound.File)), sound.File);
        });
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KHost.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("No KHost.slnx above the test run.");
    }

    [Fact]
    public async Task SavingAPad_ReplacesWhatWasInItsSlot_AndKeepsTheOthers()
    {
        _saved = new KHost.UserInterface.Models.SoundBoard(); // a host's board, emptied
        var service = Service();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await service.SaveButtonAsync(new SoundBoardPad { Slot = 3, Name = "Airhorn", MediaId = first });
        await service.SaveButtonAsync(new SoundBoardPad { Slot = 0, Name = "Cheer", MediaId = second });
        await service.SaveButtonAsync(new SoundBoardPad { Slot = 3, Name = "  Gong  ", MediaId = second });

        var board = await service.LoadAsync();
        Assert.Equal([0, 3], board.Pads.Select(p => p.Slot));
        Assert.Equal("Gong", board.At(3)!.Name);
        Assert.Equal(second, board.At(3)!.MediaId);
    }

    [Fact]
    public async Task Clearing_EmptiesOnlyThatSlot()
    {
        _saved = new KHost.UserInterface.Models.SoundBoard(); // a host's board, emptied
        var service = Service();
        await service.SaveButtonAsync(new SoundBoardPad { Slot = 1, Name = "A", MediaId = Guid.NewGuid() });
        await service.SaveButtonAsync(new SoundBoardPad { Slot = 2, Name = "B", MediaId = Guid.NewGuid() });

        await service.ClearAsync(1);

        Assert.Equal([2], (await service.LoadAsync()).Pads.Select(p => p.Slot));
    }

    [Theory]
    [InlineData(1.7, 1)]
    [InlineData(-0.2, 0)]
    [InlineData(0.35, 0.35)]
    public async Task EachPadsVolume_IsKeptBetweenSilentAndFull(double asked, double kept)
    {
        await Service().SaveButtonAsync(new SoundBoardPad { Slot = 4, Name = "A", MediaId = Guid.NewGuid(), Volume = asked });

        Assert.Equal(kept, _saved!.At(4)!.Volume);
        Assert.Equal(BuiltInSounds.LevelledVolume, _saved.At(0)!.Volume);
    }

    [Fact]
    public async Task APadGivenALibraryClip_NoLongerPlaysItsBuiltInOne()
    {
        var id = Guid.NewGuid();
        await Service().SaveButtonAsync(new SoundBoardPad { Slot = 0, Name = "Mine", MediaId = id, Clip = "airhorn.mp3" });

        Assert.Equal(id, _saved!.At(0)!.MediaId);
        Assert.Null(_saved.At(0)!.Clip);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(24)]
    public async Task ASlotOffTheBoard_IsRefused(int slot)
        => await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Service().SaveButtonAsync(new SoundBoardPad { Slot = slot, MediaId = Guid.NewGuid() }));

    [Fact]
    public async Task AnUnreadableSavedBoard_IsNeverWrittenOver()
    {
        _cache.LoadEntryAsync<KHost.UserInterface.Models.SoundBoard>(KHost.UserInterface.Models.SoundBoard.CacheKey)
            .Returns(new CacheEntry<KHost.UserInterface.Models.SoundBoard>(CacheEntryStatus.Unreadable, null));

        var error = await Assert.ThrowsAsync<KHostException>(
            () => Service().SaveButtonAsync(new SoundBoardPad { Slot = 0, Name = "A", MediaId = Guid.NewGuid() }));

        Assert.Equal("KH-SOUND-BOARD-UNREADABLE", error.ReferenceCode);
        await _cache.DidNotReceive().SaveAsync(Arg.Any<string>(), Arg.Any<KHost.UserInterface.Models.SoundBoard>());
    }

    [Theory]
    [InlineData(0, "1")]
    [InlineData(7, "8")]
    [InlineData(8, "Q")]
    [InlineData(15, "I")]
    [InlineData(16, "A")]
    [InlineData(23, "K")]
    public void EachPad_IsPlayedByTheKeyInItsPlace(int slot, string key)
        => Assert.Equal(key, KHost.UserInterface.Models.SoundBoard.KeyLabel(slot));

    // --- moving pads by dragging ---

    [Fact]
    public async Task Move_OntoAnotherPad_SwapsTheTwo()
    {
        await Service().MoveAsync(0, 8);

        Assert.Equal("Boathorn", _saved!.At(0)!.Name);
        Assert.Equal("Airhorn", _saved.At(8)!.Name);
        Assert.Equal(BuiltInSounds.All.Count, _saved.Pads.Count);
    }

    [Fact]
    public async Task Move_OntoAnEmptySlot_LeavesTheOldSlotEmpty()
    {
        await Service().MoveAsync(0, 23);

        Assert.Null(_saved!.At(0));
        Assert.Equal("Airhorn", _saved.At(23)!.Name);
    }

    /// <summary>A pad keeps everything but its place: name, sound, colour and volume move with it.</summary>
    [Fact]
    public async Task Move_KeepsThePadAsItWas()
    {
        var mine = new SoundBoardPad { Slot = 23, Name = "Mine", MediaId = Guid.NewGuid(), Colour = "#d64b9a", Volume = 0.3 };
        await Service().SaveButtonAsync(mine);

        await Service().MoveAsync(23, 4);

        var moved = _saved!.At(4)!;
        Assert.Equal((mine.Name, mine.MediaId, mine.Colour, mine.Volume), (moved.Name, moved.MediaId, moved.Colour, moved.Volume));
    }

    [Fact]
    public async Task Move_ToItsOwnSlot_SavesNothing()
    {
        await Service().MoveAsync(3, 3);

        await _cache.DidNotReceive().SaveAsync(KHost.UserInterface.Models.SoundBoard.CacheKey, Arg.Any<KHost.UserInterface.Models.SoundBoard>());
    }

    [Fact]
    public async Task Move_FromAnEmptySlot_SavesNothing()
    {
        await Service().MoveAsync(23, 0);

        await _cache.DidNotReceive().SaveAsync(KHost.UserInterface.Models.SoundBoard.CacheKey, Arg.Any<KHost.UserInterface.Models.SoundBoard>());
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 24)]
    public async Task Move_OffTheBoard_Throws(int from, int to)
        => await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service().MoveAsync(from, to));
    // --- the song row: pads kept per song, shown while that song is the last one sung ---

    private static readonly Guid WarPigs = Guid.NewGuid();
    private static readonly Guid Caroline = Guid.NewGuid();

    [Fact]
    public async Task ASongPad_IsKeptForThatSong_AndLeavesTheBoardAlone()
    {
        await Service().SaveSongPadAsync(WarPigs, new SoundBoardPad { Slot = 2, Name = " Siren ", Clip = "gong.mp3", Volume = 3 });

        var board = await Service().LoadAsync();
        var pad = Assert.Single(board.PadsFor(WarPigs));
        Assert.Equal((2, "Siren", "gong.mp3", 1.0), (pad.Slot, pad.Name, pad.Clip, pad.Volume));
        Assert.Empty(board.PadsFor(Caroline));
        Assert.Equal(BuiltInSounds.All.Count, board.Pads.Count);
    }

    [Fact]
    public async Task SavingASongPad_ReplacesWhatWasInThatSongsSlot()
    {
        await Service().SaveSongPadAsync(WarPigs, new SoundBoardPad { Slot = 0, Name = "Siren", Clip = "gong.mp3" });
        await Service().SaveSongPadAsync(WarPigs, new SoundBoardPad { Slot = 0, Name = "Boom", Clip = "boo.mp3" });
        await Service().SaveSongPadAsync(Caroline, new SoundBoardPad { Slot = 0, Name = "Bah bah bah", Clip = "cheer.mp3" });

        var board = await Service().LoadAsync();
        Assert.Equal("Boom", Assert.Single(board.PadsFor(WarPigs)).Name);
        Assert.Equal("Bah bah bah", Assert.Single(board.PadsFor(Caroline)).Name);
    }

    [Fact]
    public async Task ClearingASongsLastPad_ForgetsTheSong()
    {
        await Service().SaveSongPadAsync(WarPigs, new SoundBoardPad { Slot = 1, Name = "Siren", Clip = "gong.mp3" });

        await Service().ClearSongPadAsync(WarPigs, 1);

        Assert.Empty((await Service().LoadAsync()).Songs);
    }

    [Fact]
    public async Task MovingASongPad_SwapsWithinThatSongsRow()
    {
        await Service().SaveSongPadAsync(WarPigs, new SoundBoardPad { Slot = 0, Name = "Siren", Clip = "gong.mp3" });
        await Service().SaveSongPadAsync(WarPigs, new SoundBoardPad { Slot = 5, Name = "Boom", Clip = "boo.mp3" });

        await Service().MoveSongPadAsync(WarPigs, 0, 5);

        var pads = (await Service().LoadAsync()).PadsFor(WarPigs);
        Assert.Equal(["Boom", "Siren"], pads.Select(p => p.Name));
        Assert.Equal([0, 5], pads.Select(p => p.Slot));
    }

    [Fact]
    public async Task CopyingABoardPadToTheSong_KeepsItOnTheBoardToo()
    {
        _saved = new KHost.UserInterface.Models.SoundBoard
        {
            Pads = [new SoundBoardPad { Slot = 9, Name = "Scratch", Clip = "record-scratch.mp3", Colour = "#1d9bc4", Volume = 0.3 }],
        };

        await Service().CopyToSongAsync(9, WarPigs, 4);

        var board = await Service().LoadAsync();
        var copy = Assert.Single(board.PadsFor(WarPigs));
        Assert.Equal((4, "Scratch", "record-scratch.mp3", "#1d9bc4", 0.3), (copy.Slot, copy.Name, copy.Clip, copy.Colour, copy.Volume));
        Assert.Equal(9, Assert.Single(board.Pads).Slot);
    }

    /// <summary>A copy never writes over a pad the host already gave the song.</summary>
    [Fact]
    public async Task CopyingOntoATakenSongSlot_ChangesNothing()
    {
        _saved = new KHost.UserInterface.Models.SoundBoard
        {
            Pads = [new SoundBoardPad { Slot = 9, Name = "Scratch", Clip = "record-scratch.mp3" }],
            Songs = [new SongPads { MediaId = WarPigs, Pads = [new SoundBoardPad { Slot = 4, Name = "Siren", Clip = "gong.mp3" }] }],
        };

        await Service().CopyToSongAsync(9, WarPigs, 4);

        Assert.Equal("Siren", Assert.Single((await Service().LoadAsync()).PadsFor(WarPigs)).Name);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(8)]
    public async Task ASongSlotOffTheRow_IsRefused(int slot)
        => await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Service().SaveSongPadAsync(WarPigs, new SoundBoardPad { Slot = slot, Name = "x", Clip = "gong.mp3" }));

    // --- sound packs ---

    [Fact]
    public async Task APackPad_IsSavedWithItsLink_AndKeepsItAcrossALoad()
    {
        await Service().SaveButtonAsync(new SoundBoardPad { Slot = 12, Name = "Bell", PluginId = "p1", PluginSound = "bell", PluginName = "Pub Pack" });

        var pad = (await Service().LoadAsync()).At(12)!;

        Assert.True(pad.HasSound);
        Assert.Equal(("p1", "bell", "Pub Pack"), (pad.PluginId, pad.PluginSound, pad.PluginName));
    }

    /// <summary>A pad plays one sound: a library clip wins, then a built-in, then a pack's.</summary>
    [Fact]
    public async Task APadGivenAnotherSound_NoLongerLinksToThePack()
    {
        await Service().SaveButtonAsync(new SoundBoardPad { Slot = 12, Name = "Gong", Clip = "gong.mp3", PluginId = "p1", PluginSound = "bell", PluginName = "Pub Pack" });

        var pad = (await Service().LoadAsync()).At(12)!;

        Assert.Equal("gong.mp3", pad.Clip);
        Assert.Null(pad.PluginId);
        Assert.Null(pad.PluginSound);
        Assert.Null(pad.PluginName);
    }

    [Fact]
    public async Task CopyingAPackPadToTheSong_KeepsItsLink()
    {
        var song = Guid.NewGuid();
        await Service().SaveButtonAsync(new SoundBoardPad { Slot = 12, Name = "Bell", PluginId = "p1", PluginSound = "bell", PluginName = "Pub Pack" });

        await Service().CopyToSongAsync(12, song, 0);

        var copy = (await Service().LoadAsync()).SongPadAt(song, 0)!;
        Assert.Equal(("p1", "bell"), (copy.PluginId, copy.PluginSound));
    }

    /// <summary>A board saved before sound packs has none of their fields; it loads as it was.</summary>
    [Fact]
    public void ABoardSavedBeforeSoundPacks_ReadsAsItWas()
    {
        var board = System.Text.Json.JsonSerializer.Deserialize<KHost.UserInterface.Models.SoundBoard>(
            """{ "pads": [{ "slot": 0, "name": "Airhorn", "clip": "airhorn.mp3", "colour": "#22a06b", "volume": 0.5 }] }""",
            System.Text.Json.JsonSerializerOptions.Web)!;

        var pad = Assert.Single(board.Pads);
        Assert.True(pad.HasSound);
        Assert.Null(pad.PluginId);
    }
}
