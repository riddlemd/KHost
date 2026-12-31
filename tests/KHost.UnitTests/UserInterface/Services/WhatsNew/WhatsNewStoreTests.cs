using KHost.UserInterface.Services.WhatsNew;

namespace KHost.UnitTests.UserInterface.Services.WhatsNew;

public sealed class WhatsNewStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "khost-whats-new-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void NoFile_ReadsNull()
        => Assert.Null(new WhatsNewStore(_directory).ReadLastSeen());

    [Fact]
    public async Task AWrittenVersion_ReadsBack_InANewStore()
    {
        await new WhatsNewStore(_directory).WriteLastSeenAsync("2.7.0");

        Assert.Equal("2.7.0", new WhatsNewStore(_directory).ReadLastSeen());
        Assert.Equal([WhatsNewStore.FileName], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task WritingAgain_Replaces()
    {
        var store = new WhatsNewStore(_directory);
        await store.WriteLastSeenAsync("2.7.0");
        await store.WriteLastSeenAsync("2.8.0");

        Assert.Equal("2.8.0", store.ReadLastSeen());
    }

    [Fact]
    public void ADamagedFile_ReadsNull()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, WhatsNewStore.FileName), "{ not json");

        Assert.Null(new WhatsNewStore(_directory).ReadLastSeen());
    }
}
