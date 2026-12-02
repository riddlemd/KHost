using KHost.Abstractions.Models;

namespace KHost.UnitTests.Abstractions.Models;

public class MediaSearchOptionsTests
{
    /// <summary>"Start from the defaults and narrow" must not narrow every later host search.</summary>
    [Fact]
    public void Default_ChangedByOneCaller_IsUnchangedForTheNext()
    {
        var mine = MediaSearchOptions.Default;
        mine.Statuses = [MediaStatus.Ready];
        mine.Types = [MediaType.Video];

        Assert.Null(MediaSearchOptions.Default.Statuses);
        Assert.Equal([MediaType.Karaoke], MediaSearchOptions.Default.Types);
    }

    [Fact]
    public void AllTypes_ChangedByOneCaller_IsUnchangedForTheNext()
    {
        MediaSearchOptions.AllTypes.Types = [MediaType.Karaoke];

        Assert.Null(MediaSearchOptions.AllTypes.Types);
    }
}
