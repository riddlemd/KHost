using KHost.UserInterface.Services.WhatsNew;

namespace KHost.UnitTests.UserInterface.Services.WhatsNew;

/// <summary>Whether a start follows an update: shown after updates, never on a fresh install.</summary>
public class WhatsNewStartTests
{
    [Fact]
    public void FreshInstall_ShowsNothing_AndStartsTheRecord()
    {
        var decision = WhatsNewStart.Decide("2.8.0", lastSeen: null, hasVenue: false);

        Assert.Null(decision.Show);
        Assert.Equal("2.8.0", decision.Record);
    }

    [Fact]
    public void UpdateFromAKnownVersion_ShowsEverythingSinceIt()
    {
        var decision = WhatsNewStart.Decide("2.9.0", lastSeen: "2.7.0", hasVenue: true);

        Assert.Equal(new WhatsNewRange("2.7.0", "2.9.0"), decision.Show);
        // Written only once it has been seen.
        Assert.Null(decision.Record);
    }

    // MIGRATION: test of the no-record-but-a-venue rule; remove with it (no supported update path before 2.8.0)
    /// <summary>The first version with this record, updated from one before it.</summary>
    [Fact]
    public void NoRecordButAVenue_IsAnUpdateFromAnUnknownVersion()
    {
        var decision = WhatsNewStart.Decide("2.8.0", lastSeen: null, hasVenue: true);

        Assert.Equal(new WhatsNewRange(null, "2.8.0"), decision.Show);
        Assert.Null(decision.Record);
    }

    [Fact]
    public void SameVersionAgain_ShowsNothing()
    {
        var decision = WhatsNewStart.Decide("2.8.0", lastSeen: "2.8.0", hasVenue: true);

        Assert.Null(decision.Show);
        Assert.Null(decision.Record);
    }

    /// <summary>A test build gone back to stable: nothing new, and the newer record is kept so going
    /// forward again doesn't repeat what was already shown.</summary>
    [Fact]
    public void OlderVersionThanSeen_ShowsNothing_AndKeepsTheRecord()
    {
        var decision = WhatsNewStart.Decide("2.8.0", lastSeen: "2.9.0-beta.1", hasVenue: true);

        Assert.Null(decision.Show);
        Assert.Null(decision.Record);
    }

    [Fact]
    public void BuildMetadata_IsLeftOutOfTheRange()
    {
        var decision = WhatsNewStart.Decide("2.8.0+0123abcd", lastSeen: "2.7.0", hasVenue: true);

        Assert.Equal(new WhatsNewRange("2.7.0", "2.8.0"), decision.Show);
    }

    [Fact]
    public void AVersionThatCannotBeRead_ShowsNothing_AndWritesNothing()
    {
        var decision = WhatsNewStart.Decide("_ERROR_", lastSeen: "2.7.0", hasVenue: true);

        Assert.Null(decision.Show);
        Assert.Null(decision.Record);
    }

    [Fact]
    public void AnUnreadableRecord_CountsAsNone()
    {
        var decision = WhatsNewStart.Decide("2.8.0", lastSeen: "garbage", hasVenue: true);

        Assert.Equal(new WhatsNewRange(null, "2.8.0"), decision.Show);
    }
}
