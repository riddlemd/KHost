using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>"Tonight" counts from the selected venue's own cut-off (Edit Venue → General → Night
/// ends at), 4:00 am where the venue names none.</summary>
public class ShowNightClockTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly ShowNightClock _clock;

    public ShowNightClockTests()
    {
        // A fixed offset with no summer time: what is being tested is the setting, not the zone.
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-6), "Test", "Test"));
        _clock = new ShowNightClock(_time, _venues, _broker);
    }

    private void SetLocalNow(int day, int hour, int minute = 0)
        => _time.SetUtcNow(new DateTimeOffset(2026, 5, day, hour, minute, 0, TimeSpan.FromHours(-6)));

    private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 5, day, hour, minute, 0, DateTimeKind.Utc);

    private void SelectedVenueEndsAt(TimeOnly? endsAt)
        => _venues.ReadSelectedVenueAsync().Returns(new Venue { Name = "Bar", Settings = new Venue.VenueSettings { NightEndsAt = endsAt } });

    [Fact]
    public void TonightStartedAtUtc_WithNothingSet_CountsFromFourAm()
    {
        SetLocalNow(16, 1, 30);

        Assert.Equal(Utc(15, 10), _clock.TonightStartedAtUtc());
    }

    [Fact]
    public async Task TonightStartedAtUtc_CountsFromTheSelectedVenuesCutOff()
    {
        SelectedVenueEndsAt(new TimeOnly(6, 0));
        await _clock.RefreshAsync();
        SetLocalNow(16, 5);

        Assert.Equal(Utc(15, 12), _clock.TonightStartedAtUtc());
    }

    [Fact]
    public async Task TonightStartedAtUtc_AVenueNamingNoCutOff_CountsFromFourAm()
    {
        SelectedVenueEndsAt(new TimeOnly(6, 0));
        await _clock.RefreshAsync();
        SelectedVenueEndsAt(null);
        await _clock.RefreshAsync();
        SetLocalNow(16, 5);

        Assert.Equal(Utc(16, 10), _clock.TonightStartedAtUtc());
    }

    [Fact]
    public async Task TonightStartedAtUtc_WithNoVenueSelected_CountsFromFourAm()
    {
        SelectedVenueEndsAt(new TimeOnly(6, 0));
        await _clock.RefreshAsync();
        _venues.ReadSelectedVenueAsync().Returns((Venue?)null);
        await _clock.RefreshAsync();
        SetLocalNow(16, 5);

        Assert.Equal(Utc(16, 10), _clock.TonightStartedAtUtc());
    }

    /// <summary>Another venue selected, or the selected one saved with a new cut-off: both announce
    /// SelectedVenueChanged, and the night is counted from the new time at once.</summary>
    [Fact]
    public async Task ASelectedVenueChange_IsCountedFromAtOnce()
    {
        SetLocalNow(16, 5);
        Assert.Equal(Utc(16, 10), _clock.TonightStartedAtUtc());

        SelectedVenueEndsAt(new TimeOnly(6, 0));
        await _broker.PublishAsync(new SelectedVenueChanged());

        Assert.Equal(Utc(15, 12), _clock.TonightStartedAtUtc());
    }

    /// <summary>A venue that cannot be read just now costs nothing: the night stays where it was.</summary>
    [Fact]
    public async Task AVenueThatCannotBeRead_KeepsTheCutOffItHad()
    {
        SelectedVenueEndsAt(new TimeOnly(6, 0));
        await _clock.RefreshAsync();
        _venues.ReadSelectedVenueAsync().Returns<Task<Venue?>>(_ => throw new InvalidOperationException("database is locked"));

        await _clock.RefreshAsync();
        SetLocalNow(16, 5);

        Assert.Equal(Utc(15, 12), _clock.TonightStartedAtUtc());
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
}
