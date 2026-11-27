using KHost.Secrets;

namespace KHost.UnitTests.Secrets;

/// <summary>Secrets kept as owner-only files: what macOS uses, since a keychain item does not
/// survive an update of an app without an Apple Developer team ID.</summary>
public class FileSecretStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "khost-file-secrets-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Get_NothingFiled_IsNull()
    {
        Assert.Null(new FileSecretStore(_root).Get("KHost plugin a", "session"));
    }

    [Fact]
    public void Set_ThenGet_RoundTrips()
    {
        var store = new FileSecretStore(_root);

        store.Set("KHost plugin a", "session", "hunter2 ✓");

        Assert.Equal("hunter2 ✓", store.Get("KHost plugin a", "session"));
    }

    /// <summary>The point of the change: a new build (a new store over the same folder) still reads it.</summary>
    [Fact]
    public void ASecret_OutlivesTheStoreThatWroteIt()
    {
        new FileSecretStore(_root).Set("KHost plugin a", "session", "kept");

        Assert.Equal("kept", new FileSecretStore(_root).Get("KHost plugin a", "session"));
    }

    [Fact]
    public void Set_Twice_Replaces()
    {
        var store = new FileSecretStore(_root);

        store.Set("KHost plugin a", "session", "first");
        store.Set("KHost plugin a", "session", "second");

        Assert.Equal("second", store.Get("KHost plugin a", "session"));
        Assert.Single(Directory.GetFiles(_root));
    }

    /// <summary>A sign-out depends on telling "it went" from "nothing was there".</summary>
    [Fact]
    public void Remove_ReportsWhetherThereWasAnything()
    {
        var store = new FileSecretStore(_root);
        store.Set("KHost plugin a", "session", "s");

        Assert.True(store.Remove("KHost plugin a", "session"));
        Assert.Null(store.Get("KHost plugin a", "session"));
        Assert.False(store.Remove("KHost plugin a", "session"));
    }

    /// <summary>Plugins are scoped by service, so one plugin's key never reads another's.</summary>
    [Fact]
    public void Pairs_NeverShareAFile()
    {
        var store = new FileSecretStore(_root);

        store.Set("ab", "c", "one");
        store.Set("a", "bc", "two");
        store.Set("KHost plugin b", "session", "three");

        Assert.Equal(("one", "two", "three"), (store.Get("ab", "c"), store.Get("a", "bc"), store.Get("KHost plugin b", "session")));
    }

    /// <summary>The name is a hash: a crafted account cannot climb out of the folder, and a listing
    /// says nothing about whose secrets they are.</summary>
    [Fact]
    public void FileNames_GiveNothingAway()
    {
        var store = new FileSecretStore(_root);

        store.Set("KHost plugin e9a7a203", "../../escape", "s");

        var file = Assert.Single(Directory.GetFiles(_root));
        Assert.Equal(_root, Path.GetDirectoryName(file));
        Assert.DoesNotContain("e9a7a203", Path.GetFileName(file));
        Assert.DoesNotContain("escape", Path.GetFileName(file));
    }

    [Fact]
    public void Set_LeavesNoTemporaryFileBehind()
    {
        var store = new FileSecretStore(_root);

        store.Set("KHost plugin a", "session", "s");
        store.Set("KHost plugin a", "session", "t");

        Assert.All(Directory.GetFiles(_root), file => Assert.EndsWith(".secret", file));
    }

    /// <summary>Another local user must not read them, and the folder must not list them.</summary>
    [Fact]
    public void FilesAndFolder_AreOwnerOnly()
    {
        var store = new FileSecretStore(_root);
        store.Set("KHost plugin a", "session", "s");

        // Windows has no Unix modes; its default store is Credential Manager, not this one.
        if (OperatingSystem.IsWindows()) return;

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_root));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Assert.Single(Directory.GetFiles(_root))));
    }

    /// <summary>A folder made before this ran, or by hand with the umask's modes, is tightened.</summary>
    [Fact]
    public void AnExistingOpenFolder_IsTightenedOnWrite()
    {
        if (OperatingSystem.IsWindows()) return;

        Directory.CreateDirectory(_root);
        File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        new FileSecretStore(_root).Set("KHost plugin a", "session", "s");

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_root));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
