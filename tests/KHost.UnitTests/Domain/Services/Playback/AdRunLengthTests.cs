using KHost.Abstractions.Models;
using KHost.Domain.Services.Playback;

namespace KHost.UnitTests.Domain.Services.Playback;

/// <summary>The one rule for whether an ad runs its own length.</summary>
public class AdRunLengthTests
{
    private static Media Visual(string format, double? seconds) => new()
    {
        Id = Guid.NewGuid(), FilePath = "/media/x", Title = "x", Format = format,
        Duration = seconds is { } s ? TimeSpan.FromSeconds(s) : null, Status = MediaStatus.Ready,
    };

    [Fact]
    public void AVideoOfKnownLength_RunsItsOwn()
        => Assert.Equal(TimeSpan.FromSeconds(22), AdRunLength.OwnLengthOf(Visual("MP4", 22)));

    [Theory]
    [InlineData("MP4", null)]
    [InlineData("MP4", 0.0)]
    [InlineData("PNG", 8.0)]
    [InlineData("JPG", null)]
    public void AnythingElse_RunsNoLengthOfItsOwn(string format, double? seconds)
        => Assert.Null(AdRunLength.OwnLengthOf(Visual(format, seconds)));

    [Fact]
    public void NoVisual_RunsNoLengthOfItsOwn()
        => Assert.Null(AdRunLength.OwnLengthOf(null));
}
