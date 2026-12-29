using KHost.UserInterface.Services.WhatsNew;

namespace KHost.UnitTests.UserInterface.Services.WhatsNew;

public class ReleaseVersionTests
{
    private static ReleaseVersion V(string text)
    {
        Assert.True(ReleaseVersion.TryParse(text, out var version), text);
        return version;
    }

    [Theory]
    [InlineData("2.7.0", "2.7.0")]
    [InlineData("v2.7.0", "2.7.0")]
    [InlineData("2.7.0+a7a9ea8c2655015810255c22310c879403e637f5", "2.7.0")]
    [InlineData("2.8.0-beta.1", "2.8.0-beta.1")]
    [InlineData("v2.8.0-beta.2+abc", "2.8.0-beta.2")]
    // A dev build's git describe reads as the release it was built on.
    [InlineData("2.7.0-3-g1a2b3c4", "2.7.0")]
    public void TryParse_ReadsReleaseTagsAndBuildVersions(string text, string expected)
    {
        Assert.True(ReleaseVersion.TryParse(text, out var version));
        Assert.Equal(expected, version.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("_ERROR_")]
    [InlineData("2.7")]
    [InlineData("2.7.0.1")]
    [InlineData("latest")]
    public void TryParse_RefusesWhatIsNotAVersion(string? text)
        => Assert.False(ReleaseVersion.TryParse(text, out _));

    [Theory]
    [InlineData("2.6.0", "2.7.0")]
    [InlineData("2.7.0", "2.7.1")]
    [InlineData("2.9.0", "2.10.0")]
    [InlineData("1.99.99", "2.0.0")]
    [InlineData("2.8.0-beta.1", "2.8.0")]
    [InlineData("2.8.0-beta.1", "2.8.0-beta.2")]
    [InlineData("2.8.0-beta.2", "2.8.0-beta.10")]
    [InlineData("2.8.0-alpha", "2.8.0-beta")]
    [InlineData("2.8.0-beta", "2.8.0-beta.1")]
    [InlineData("2.7.0", "2.8.0-beta.1")]
    public void CompareTo_OrdersAsSemanticVersions(string older, string newer)
    {
        var a = V(older);
        var b = V(newer);

        Assert.True(a < b);
        Assert.True(b > a);
        Assert.Equal(-1, Math.Sign(a.CompareTo(b)));
        Assert.Equal(1, Math.Sign(b.CompareTo(a)));
    }

    [Fact]
    public void CompareTo_SameVersionIsEqual()
    {
        var a = V("v2.7.0");
        var b = V("2.7.0+abc");

        Assert.Equal(0, a.CompareTo(b));
        Assert.True(a <= b && a >= b);
    }
}
