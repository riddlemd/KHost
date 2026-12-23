using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.Models;

/// <summary>What makes an Edit Performance save empty; the saves themselves, against a real database,
/// are in KHost.IntegrationTests (Category=Database).</summary>
public class PerformanceEditTests
{
    [Fact]
    public void IsEmpty_ShortChanged_IsNotEmpty()
        => Assert.False(new PerformanceEdit { ShortChanged = true, Short = false }.IsEmpty);

    [Fact]
    public void IsEmpty_OnlyTheBackgroundChanged_IsFalse()
        => Assert.False(new PerformanceEdit { BackgroundChanged = true }.IsEmpty);
}
