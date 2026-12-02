using KHost.Domain.Services;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

public class ShowNightClockTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly TestOptionsMonitor<ShowNightClock.ServiceOptions> _options = new(new());
    private readonly ShowNightClock _clock;

    public ShowNightClockTests()
    {
        // A fixed offset with no summer time: what is being tested is the setting, not the zone.
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-6), "Test", "Test"));
        _clock = new ShowNightClock(_options, _time);
    }

    private void SetLocalNow(int day, int hour, int minute = 0)
        => _time.SetUtcNow(new DateTimeOffset(2026, 5, day, hour, minute, 0, TimeSpan.FromHours(-6)));

    private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 5, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void TonightStartedAtUtc_WithNothingSet_CountsFromFourAm()
    {
        SetLocalNow(16, 1, 30);

        Assert.Equal(Utc(15, 10), _clock.TonightStartedAtUtc());
    }

    [Fact]
    public void TonightStartedAtUtc_CountsFromTheSetCutOff()
    {
        _options.Set(new() { NightEndsAt = "06:00" });
        SetLocalNow(16, 5);

        Assert.Equal(Utc(15, 12), _clock.TonightStartedAtUtc());
    }

    [Fact]
    public void TonightStartedAtUtc_AnUnreadableSetting_CountsFromFourAm()
    {
        _options.Set(new() { NightEndsAt = "late" });
        SetLocalNow(16, 5);

        Assert.Equal(Utc(16, 10), _clock.TonightStartedAtUtc());
    }

    [Fact]
    public void TonightStartedAtUtc_MovesOnAtTheCutOff_WhileKHostRuns()
    {
        SetLocalNow(16, 3, 59);
        var before = _clock.TonightStartedAtUtc();

        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(Utc(15, 10), before);
        Assert.Equal(Utc(16, 10), _clock.TonightStartedAtUtc());
    }

    [Fact]
    public void IsTonight_TheEveningBeforeAfterMidnight_IsTonight()
    {
        SetLocalNow(16, 1, 30);

        Assert.True(_clock.IsTonight(Utc(16, 4)));
        Assert.True(_clock.IsTonight(Utc(15, 10)));
    }

    [Fact]
    public void IsTonight_BeforeTheNightStartedOrAfterItEnds_IsNot()
    {
        SetLocalNow(16, 1, 30);

        Assert.False(_clock.IsTonight(Utc(15, 9, 59)));
        Assert.False(_clock.IsTonight(Utc(16, 10)));
    }

    [Theory]
    [InlineData("04:00", 4, 0)]
    [InlineData("4:30", 4, 30)]
    [InlineData("23:15:00", 23, 15)]
    [InlineData(null, 4, 0)]
    [InlineData("", 4, 0)]
    [InlineData("25:00", 4, 0)]
    public void ReadNightEndsAt_ReadsATimeOfDay_ElseFourAm(string? configured, int hour, int minute)
        => Assert.Equal(new TimeOnly(hour, minute), ShowNightClock.ReadNightEndsAt(configured));

    [Fact]
    public void WriteNightEndsAt_IsReadBackTheSame()
        => Assert.Equal(new TimeOnly(6, 30), ShowNightClock.ReadNightEndsAt(ShowNightClock.WriteNightEndsAt(new TimeOnly(6, 30))));
}
