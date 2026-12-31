using KHost.Domain.Services.Displays.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

public class FileScreenKeyStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"khost-screens-{Guid.NewGuid():n}");
    private readonly FileScreenKeyStore _store;

    public FileScreenKeyStoreTests()
        => _store = new FileScreenKeyStore(_root, NullLogger<FileScreenKeyStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Provision_ThenGetKey_RoundTripsTheSameKey()
    {
        var path = await _store.ProvisionAsync("Screen 1");

        Assert.True(File.Exists(path));
        var key = _store.GetKey("Screen 1");

        Assert.NotNull(key);
        Assert.Equal(32, key!.Length);
    }

    /// <summary>Saved whole: the temporary file it was written in is gone once the key is in place.</summary>
    [Fact]
    public async Task Provision_LeavesOnlyTheKeyFile()
    {
        var path = await _store.ProvisionAsync("Screen 1");
        await _store.ProvisionAsync("Screen 1");

        Assert.Equal([path], Directory.GetFiles(_root));
    }

    [Fact]
    public void GetKey_ForAScreenWithNoKey_IsNull()
        => Assert.Null(_store.GetKey("never-provisioned"));

    [Fact]
    public async Task Provision_ReplacesAnExistingKey_SoARelaunchReKeys()
    {
        await _store.ProvisionAsync("Screen 1");
        var first = _store.GetKey("Screen 1")!;

        await _store.ProvisionAsync("Screen 1");
        var second = _store.GetKey("Screen 1")!;

        Assert.NotEqual(Convert.ToBase64String(first), Convert.ToBase64String(second));
    }

    [Fact]
    public async Task Provision_OverAnOlderReadableKeyFile_LeavesOnlyAnOwnerOnlyKey()
    {
        if (OperatingSystem.IsWindows()) return; // No Unix file modes there.

        var path = await _store.ProvisionAsync("Screen 1");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        await _store.ProvisionAsync("Screen 1");

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task Revoke_RemovesTheKey()
    {
        await _store.ProvisionAsync("Screen 1");
        _store.Revoke("Screen 1");

        Assert.Null(_store.GetKey("Screen 1"));
    }

    [Fact]
    public async Task ScreenIdWithPathTraversal_StaysInsideTheKeystore()
    {
        // A crafted screen id must not write or read outside the keystore: the path is hashed to
        // a safe filename inside the root, so it cannot escape whatever separators it carried.
        var path = Path.GetFullPath(await _store.ProvisionAsync("../../evil"));
        var rootPrefix = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;

        Assert.StartsWith(rootPrefix, path);
        Assert.Equal(Path.GetFullPath(_root), Path.GetDirectoryName(path));

        // And it still round-trips, hashed to that safe filename.
        Assert.NotNull(_store.GetKey("../../evil"));
    }
}
