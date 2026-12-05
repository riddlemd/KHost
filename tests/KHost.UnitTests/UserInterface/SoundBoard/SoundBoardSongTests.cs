using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.SoundBoards;

/// <summary>Which song the Sound Board's song row belongs to: the last singer's song, held until the
/// next singer's song starts.</summary>
public class SoundBoardSongTests
{
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly Media _warPigs = new() { Id = Guid.NewGuid(), FilePath = "/k/1.kit", Title = "War Pigs", Artist = "Black Sabbath" };
    private readonly Media _caroline = new() { Id = Guid.NewGuid(), FilePath = "/k/2.kit", Title = "Sweet Caroline", Artist = "Neil Diamond" };

    private SoundBoardSong Song()
        => new(_broker, new ServiceCollection().AddSingleton(_playback).BuildServiceProvider());

    private Task Plays(Media? media, bool ad = false)
    {
        _playback.CurrentMedia.Returns(media);
        _playback.CurrentPerformance.Returns(media is null || ad ? null : new Performance { MediaId = media.Id });
        _playback.IsPlayingAd.Returns(ad);
        return _broker.PublishAsync(new PlaybackChanged());
    }

    [Fact]
    public void BeforeAnySong_ThereIsNone()
        => Assert.Null(Song().Current);

    [Fact]
    public async Task ASingersSong_BecomesTheRowsSong()
    {
        var song = Song();

        await Plays(_warPigs);

        Assert.Equal(new SongOnBoard(_warPigs.Id, "War Pigs", "Black Sabbath"), song.Current);
    }

    /// <summary>Outro, applause and the next-singer card all come after the song: the row stays.</summary>
    [Fact]
    public async Task TheSongEnding_KeepsIt()
    {
        var song = Song();
        await Plays(_warPigs);

        await Plays(null);

        Assert.Equal(_warPigs.Id, song.Current?.MediaId);
    }

    [Fact]
    public async Task AnAd_LeavesIt()
    {
        var song = Song();
        await Plays(_warPigs);
        await Plays(null);

        await Plays(_caroline, ad: true);

        Assert.Equal(_warPigs.Id, song.Current?.MediaId);
    }

    [Fact]
    public async Task TheNextSingersSong_TakesOver_AndSaysSo()
    {
        var song = Song();
        await Plays(_warPigs);
        var changes = 0;
        song.Changed += () => changes++;

        await Plays(_warPigs);
        await Plays(_caroline);

        Assert.Equal(_caroline.Id, song.Current?.MediaId);
        Assert.Equal(1, changes);
    }

    /// <summary>Opened mid-song (or the console started after the song did): it reads playback at once.</summary>
    [Fact]
    public void ASongAlreadyPlaying_IsTheRowsSongFromTheStart()
    {
        _playback.CurrentMedia.Returns(_warPigs);
        _playback.CurrentPerformance.Returns(new Performance { MediaId = _warPigs.Id });

        Assert.Equal(_warPigs.Id, Song().Current?.MediaId);
    }
}
