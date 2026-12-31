using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services.WhatsNew;

public sealed class WhatsNewServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "khost-whats-new-" + Guid.NewGuid().ToString("N"));
    private readonly IAppInfoService _appInfo = Substitute.For<IAppInfoService>();
    private readonly IVenuesService _venues = Substitute.For<IVenuesService>();
    private readonly IReleaseNotesFeed _feed = Substitute.For<IReleaseNotesFeed>();
    private readonly IAppSettingsService _settings = Substitute.For<IAppSettingsService>();
    private readonly WhatsNewStore _store;

    public WhatsNewServiceTests()
    {
        _store = new WhatsNewStore(_directory);
        _appInfo.Version.Returns("2.8.0");
        _settings.Current.Returns(new AppSettings());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private WhatsNewService Service() => new(_appInfo, _venues, _feed, _settings, NullLogger<WhatsNewService>.Instance, _store);

    [Fact]
    public async Task FreshInstall_HasNothingWaiting_AndWritesThisVersionDown()
    {
        _venues.HasAnyAsync().Returns(false);
        var service = Service();

        await service.InitializeAsync();

        Assert.Null(service.Pending);
        Assert.Equal("2.8.0", _store.ReadLastSeen());
    }

    [Fact]
    public async Task AfterAnUpdate_TheRangeWaits_UntilSeen()
    {
        await _store.WriteLastSeenAsync("2.7.0");
        _venues.HasAnyAsync().Returns(true);
        var service = Service();
        var changes = 0;
        service.Changed += () => changes++;

        await service.InitializeAsync();
        Assert.Equal(new WhatsNewRange("2.7.0", "2.8.0"), service.Pending);
        Assert.Equal("2.7.0", _store.ReadLastSeen());

        service.MarkSeen();
        await service.Writing;

        Assert.Null(service.Pending);
        Assert.Equal("2.8.0", _store.ReadLastSeen());
        Assert.Equal([WhatsNewStore.FileName], Directory.GetFiles(_directory).Select(Path.GetFileName));
        Assert.Equal(1, changes);

        // The next start has nothing waiting.
        var next = Service();
        await next.InitializeAsync();
        Assert.Null(next.Pending);
    }

    [Fact]
    public void MarkSeen_WithNothingWaiting_DoesNothing()
    {
        var service = Service();
        var changes = 0;
        service.Changed += () => changes++;

        service.MarkSeen();

        Assert.Equal(0, changes);
        Assert.Null(_store.ReadLastSeen());
    }

    [Fact]
    public void TryOffer_IsTrueOncePerRun()
    {
        var service = Service();

        Assert.True(service.TryOffer());
        Assert.False(service.TryOffer());
    }

    [Fact]
    public async Task ForThisVersion_IsWhatIsWaiting_ElseThisVersionAlone()
    {
        var service = Service();
        Assert.Equal(new WhatsNewRange(null, "2.8.0"), service.ForThisVersion());

        await _store.WriteLastSeenAsync("2.6.0");
        _venues.HasAnyAsync().Returns(true);
        await service.InitializeAsync();

        Assert.Equal(new WhatsNewRange("2.6.0", "2.8.0"), service.ForThisVersion());
    }

    [Theory]
    [InlineData(UpdateChannel.Stable, false)]
    [InlineData(UpdateChannel.Test, true)]
    public async Task ReadAsync_TakesTestBuilds_OnlyOnTheTestChannel(UpdateChannel channel, bool includeTestBuilds)
    {
        _settings.Current.Returns(new AppSettings { UpdateChannel = channel });
        var range = new WhatsNewRange("2.7.0", "2.8.0");

        await Service().ReadAsync(range, TestContext.Current.CancellationToken);

        await _feed.Received(1).ReadAsync(range, includeTestBuilds, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void IsShowing_RaisesChanged_OnlyWhenItChanges()
    {
        var service = Service();
        var changes = 0;
        service.Changed += () => changes++;

        service.IsShowing = true;
        service.IsShowing = true;
        service.IsShowing = false;

        Assert.Equal(2, changes);
    }
}
