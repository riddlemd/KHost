using KHost.Abstractions.Models;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.ShortMode;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.ShortMode;

/// <summary>The loaded song's short timeline, as everything that shows or sends it reads it.</summary>
public class ShortPlaybackTests
{
    private readonly ShortPlayback _playback = new(new MessageBroker(NullLogger<MessageBroker>.Instance));
    private readonly Media _song = new() { Id = Guid.NewGuid(), Title = "War Pigs", FilePath = "/k/17570.kit", Duration = TimeSpan.FromSeconds(100) };

    /// <summary>A 100 s song jumping 40 → 60: 80 s long.</summary>
    private static readonly ShortTimeline Short = new ShortPlan
    {
        RulesVersion = 1, AudioHash = "x", DurationSeconds = 100, Cuts = [new ShortCut(40, 60, 0.9, 0)],
    }.Timeline();

    [Fact]
    public void TimelineFor_TheSongLoaded_IsItsTimeline()
    {
        _playback.Set(_song.Id, Short);

        Assert.Same(Short, _playback.TimelineFor(_song.Id));
    }

    [Fact]
    public void TimelineFor_AnotherSong_IsNull()
    {
        _playback.Set(_song.Id, Short);

        Assert.Null(_playback.TimelineFor(Guid.NewGuid()));
    }

    [Fact]
    public void TimelineFor_NothingSet_IsNull()
        => Assert.Null(_playback.TimelineFor(_song.Id));

    [Fact]
    public void PlayedDuration_ASongPlayingShort_IsTheShortLength()
    {
        _playback.Set(_song.Id, Short);

        Assert.Equal(TimeSpan.FromSeconds(80), _playback.PlayedDuration(_song));
    }

    [Fact]
    public void PlayedDuration_ASongInFull_IsItsOwnLength()
    {
        _playback.Set(Guid.NewGuid(), Short);

        Assert.Equal(TimeSpan.FromSeconds(100), _playback.PlayedDuration(_song));
    }
}
