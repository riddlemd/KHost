using KHost.Common.Chronography;

namespace KHost.UnitTests.Common.Chronography;

/// <summary>Arranged in UTC against a made-up zone with US Central's rules, so the answers do not
/// depend on the machine's zone or its time zone database.</summary>
public class ShowNightTests
{
    private static readonly TimeOnly FourAm = new(4, 0);

    // UTC-6, summer time UTC-5 from 2:00 on the second Sunday of March to 2:00 on the first Sunday
    // of November: in 2026, 8 March and 1 November.
    private static readonly TimeZoneInfo Central = TimeZoneInfo.CreateCustomTimeZone(
        "Test Central", TimeSpan.FromHours(-6), "Test Central", "Test Central Standard", "Test Central Daylight",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday)),
        ]);

    private static DateTime Utc(int month, int day, int hour, int minute = 0)
        => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void StartUtc_BeforeTheCutOff_IsThePreviousEveningsNight()
    {
        // Saturday 1:30 am in summer (UTC-5) is still Friday's show.
        var start = ShowNight.StartUtc(Utc(5, 16, 6, 30), FourAm, Central);

        Assert.Equal(Utc(5, 15, 9), start);
    }

    [Fact]
    public void StartUtc_TheEveningBefore_IsTheSameNightAsAfterMidnight()
    {
        // Friday 10 pm and Saturday 1:30 am local.
        Assert.Equal(
            ShowNight.StartUtc(Utc(5, 16, 3), FourAm, Central),
            ShowNight.StartUtc(Utc(5, 16, 6, 30), FourAm, Central));
    }

    [Fact]
    public void StartUtc_AtTheCutOff_StartsANewNight()
    {
        Assert.Equal(Utc(5, 16, 9), ShowNight.StartUtc(Utc(5, 16, 9), FourAm, Central));
    }

    [Fact]
    public void StartUtc_AfterTheCutOff_IsThatMorningsCutOff()
    {
        Assert.Equal(Utc(5, 16, 9), ShowNight.StartUtc(Utc(5, 16, 9, 1), FourAm, Central));
    }

    [Fact]
    public void StartUtc_WithAMidnightCutOff_IsTheLocalDay()
    {
        // 11:30 pm and 12:30 am local fall either side of it.
        Assert.Equal(Utc(5, 15, 5), ShowNight.StartUtc(Utc(5, 16, 4, 30), TimeOnly.MinValue, Central));
        Assert.Equal(Utc(5, 16, 5), ShowNight.StartUtc(Utc(5, 16, 5, 30), TimeOnly.MinValue, Central));
    }

    [Fact]
    public void StartUtc_AnUnmarkedStoredTime_IsReadAsUtc()
    {
        var unmarked = DateTime.SpecifyKind(Utc(5, 16, 6, 30), DateTimeKind.Unspecified);

        Assert.Equal(Utc(5, 15, 9), ShowNight.StartUtc(unmarked, FourAm, Central));
    }

    [Fact]
    public void StartUtc_TheNightClocksGoForward_RunsFromTheWinterCutOffToTheSummerOne()
    {
        // Sunday 8 March: 3:30 am summer time is still Saturday's night, which began at 4:00
        // standard time; 4:00 summer time starts the next, an hour sooner in UTC.
        Assert.Equal(Utc(3, 7, 10), ShowNight.StartUtc(Utc(3, 8, 8, 30), FourAm, Central));
        Assert.Equal(Utc(3, 8, 9), ShowNight.StartUtc(Utc(3, 8, 9), FourAm, Central));
    }

    [Fact]
    public void StartUtc_TheNightClocksGoBack_RunsTwentyFiveHours()
    {
        // Sunday 1 November: 3:59 am standard time is still Saturday's night, which began at 4:00
        // summer time.
        Assert.Equal(Utc(10, 31, 9), ShowNight.StartUtc(Utc(11, 1, 9, 59), FourAm, Central));
        Assert.Equal(Utc(11, 1, 10), ShowNight.StartUtc(Utc(11, 1, 10), FourAm, Central));
        Assert.Equal(TimeSpan.FromHours(25), Utc(11, 1, 10) - Utc(10, 31, 9));
    }

    [Fact]
    public void StartUtc_ACutOffTheClocksSkip_EndsTheNightAtTheJump()
    {
        // 2:30 am never happens on 8 March: the clock goes from 1:59 standard to 3:00 summer time,
        // 8:00 UTC.
        var halfPastTwo = new TimeOnly(2, 30);

        Assert.Equal(Utc(3, 7, 8, 30), ShowNight.StartUtc(Utc(3, 8, 7, 59), halfPastTwo, Central));
        Assert.Equal(Utc(3, 8, 8), ShowNight.StartUtc(Utc(3, 8, 8), halfPastTwo, Central));
    }

    [Fact]
    public void StartUtc_ACutOffTheClocksPassTwice_EndsTheNightAtTheFirstPass()
    {
        // 1:30 am comes twice on 1 November: 6:30 UTC in summer time, then 7:30 UTC in standard
        // time. Between them the clock reads earlier than 1:30, yet the new night has begun.
        var halfPastOne = new TimeOnly(1, 30);

        Assert.Equal(Utc(10, 31, 6, 30), ShowNight.StartUtc(Utc(11, 1, 6, 15), halfPastOne, Central));
        Assert.Equal(Utc(11, 1, 6, 30), ShowNight.StartUtc(Utc(11, 1, 6, 30), halfPastOne, Central));
        Assert.Equal(Utc(11, 1, 6, 30), ShowNight.StartUtc(Utc(11, 1, 7, 15), halfPastOne, Central));
        Assert.Equal(Utc(11, 1, 6, 30), ShowNight.StartUtc(Utc(11, 1, 7, 45), halfPastOne, Central));
    }

    [Fact]
    public void EndUtc_InTheEvening_IsTheNextMorningsCutOff()
    {
        Assert.Equal(Utc(5, 16, 9), ShowNight.EndUtc(Utc(5, 16, 3), FourAm, Central));
    }

    [Fact]
    public void EndUtc_AtTheCutOff_IsTheNextDaysCutOff()
    {
        Assert.Equal(Utc(5, 17, 9), ShowNight.EndUtc(Utc(5, 16, 9), FourAm, Central));
    }

    [Fact]
    public void EndUtc_TheNightClocksGoForward_IsTheSummerCutOff()
    {
        Assert.Equal(Utc(3, 8, 9), ShowNight.EndUtc(Utc(3, 8, 8, 30), FourAm, Central));
    }
}
