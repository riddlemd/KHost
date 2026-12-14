using KHost.DataAccess.Repositories;
using KHost.Domain.Services.Playback;

namespace KHost.UnitTests.Domain.Services.Playback;

public class SongVolumesTests
{
    private readonly IMediaSongVolumeRepository _table = Substitute.For<IMediaSongVolumeRepository>();
    private readonly SongVolumes _volumes;

    public SongVolumesTests() => _volumes = new SongVolumes(_table);

    [Fact]
    public async Task Read_AFileNeverMoved_IsItsOwnLevel()
    {
        _table.ReadAsync(Arg.Any<Guid>()).Returns((int?)null);

        Assert.Equal(100, await _volumes.ReadAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Read_ARowOutOfRange_IsHeldToIt()
    {
        _table.ReadAsync(Arg.Any<Guid>()).Returns(999);

        Assert.Equal(200, await _volumes.ReadAsync(Guid.NewGuid()));
    }

    /// <summary>A file at its own level keeps no row.</summary>
    [Fact]
    public async Task Save_100_RemovesTheRow()
    {
        var id = Guid.NewGuid();

        await _volumes.SaveAsync(id, 100);

        await _table.Received(1).SaveAsync(id, null);
    }

    [Theory]
    [InlineData(140, 140)]
    [InlineData(300, 200)]
    [InlineData(-5, 0)]
    public async Task Save_IsHeldToTheRange(int asked, int stored)
    {
        var id = Guid.NewGuid();

        await _volumes.SaveAsync(id, asked);

        await _table.Received(1).SaveAsync(id, stored);
    }

    [Fact]
    public void For_OnlyTheLoadedFile_HasALevelOfItsOwn()
    {
        _volumes.Load("/music/a.mp4", 150);

        Assert.Equal(150, _volumes.For("/music/a.mp4"));
        Assert.Equal(100, _volumes.For("/music/b.mp4"));
        Assert.Equal(150, _volumes.Loaded);
    }

    [Fact]
    public void Load_Nothing_LeavesEveryFileAtItsOwnLevel()
    {
        _volumes.Load("/music/a.mp4", 150);
        _volumes.Load(null, 150);

        Assert.Equal(100, _volumes.For("/music/a.mp4"));
        Assert.Equal(100, _volumes.Loaded);
    }
}
