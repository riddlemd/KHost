using KHost.UserInterface.Services;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Services;

/// <summary>The per-open tokens a page proves itself with: unguessable, bound to one plugin's one page, alive
/// while used, and never more than a bounded number at once.</summary>
public sealed class PluginPageTokensTests
{
    private const string Id = "5a3e0000-0000-4000-8000-00000000a9e1";
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero));
    private readonly PluginPageTokens _tokens;

    public PluginPageTokensTests() => _tokens = new PluginPageTokens(_time);

    [Fact]
    public void Issue_EveryOpenGetsADifferentUrlSafeToken()
    {
        var tokens = Enumerable.Range(0, 50).Select(_ => _tokens.Issue(Id, "main")).ToList();

        Assert.Equal(50, tokens.Distinct().Count());
        Assert.All(tokens, token => Assert.Matches("^[A-Za-z0-9_-]{43}$", token));
    }

    [Fact]
    public void IsValid_TheTokenIssuedForThePage_IsValid()
        => Assert.True(_tokens.IsValid(Id, "main", _tokens.Issue(Id, "main")));

    [Fact]
    public void IsValid_ThePluginIdIgnoresCase()
        => Assert.True(_tokens.IsValid(Id.ToUpperInvariant(), "main", _tokens.Issue(Id, "main")));

    [Theory]
    [InlineData("6a3e0000-0000-4000-8000-00000000a9e1", "main")]
    [InlineData(Id, "other")]
    [InlineData(Id, "MAIN")]
    public void IsValid_ATokenForAnotherPage_IsNot(string pluginId, string key)
        => Assert.False(_tokens.IsValid(pluginId, key, _tokens.Issue(Id, "main")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void IsValid_ATokenNeverIssued_IsNot(string? token)
    {
        _tokens.Issue(Id, "main");

        Assert.False(_tokens.IsValid(Id, "main", token));
    }

    [Fact]
    public void IsValid_ATokenUnusedForItsLifetime_Expires()
    {
        var token = _tokens.Issue(Id, "main");

        _time.Advance(PluginPageTokens.IdleLifetime + TimeSpan.FromSeconds(1));

        Assert.False(_tokens.IsValid(Id, "main", token));
    }

    /// <summary>A page left open all night polls its API, and every call keeps its token alive.</summary>
    [Fact]
    public void IsValid_ATokenInUse_StaysAlivePastItsLifetime()
    {
        var token = _tokens.Issue(Id, "main");

        for (var hour = 0; hour < 30; hour++)
        {
            _time.Advance(TimeSpan.FromHours(1));
            Assert.True(_tokens.IsValid(Id, "main", token));
        }
    }

    [Fact]
    public void Issue_PastTheCap_DropsTheLeastRecentlyUsed()
    {
        var oldest = _tokens.Issue(Id, "main");
        _time.Advance(TimeSpan.FromSeconds(1));
        var kept = _tokens.Issue(Id, "main");

        for (var i = 0; i < PluginPageTokens.MaxLive - 2; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            _tokens.Issue(Id, "main");
        }

        // Used now, so the newest of all; the oldest is the one that goes.
        Assert.True(_tokens.IsValid(Id, "main", kept));
        _time.Advance(TimeSpan.FromSeconds(1));
        _tokens.Issue(Id, "main");

        Assert.False(_tokens.IsValid(Id, "main", oldest));
        Assert.True(_tokens.IsValid(Id, "main", kept));
    }
}
