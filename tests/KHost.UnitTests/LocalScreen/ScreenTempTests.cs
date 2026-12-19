using KHost.LocalScreen;

namespace KHost.UnitTests.LocalScreen;

/// <summary>On Linux the system temp folder is the shared /tmp: another account could read the
/// screen's Chromium profile there, or plant its own preload.js beside the page. Windows and macOS
/// already give each user a private temp folder.</summary>
public class ScreenTempTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] set)
        => name => set.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void OnLinux_ThePagesAndProfilesGoInTheUsersRuntimeFolder()
    {
        var root = ScreenTemp.Root(isLinux: true, Env(("XDG_RUNTIME_DIR", "/run/user/1000")), "/home/jess", "/tmp/");

        // Path.Combine, as the code does: on Windows, where these tests also run, it joins with '\\'.
        Assert.Equal(Path.Combine("/run/user/1000", "khost-screen"), root);
    }

    [Fact]
    public void OnLinux_WithNoRuntimeFolder_TheyGoInTheUsersCache()
    {
        Assert.Equal(Path.Combine("/home/jess", ".cache", "khost-screen"), ScreenTemp.Root(isLinux: true, Env(), "/home/jess", "/tmp/"));
        Assert.Equal(Path.Combine("/data/cache", "khost-screen"),
            ScreenTemp.Root(isLinux: true, Env(("XDG_CACHE_HOME", "/data/cache")), "/home/jess", "/tmp/"));
    }

    [Fact]
    public void OnLinux_TheSharedTmpIsNeverUsed()
    {
        Assert.DoesNotContain("/tmp", ScreenTemp.Root(isLinux: true, Env(), "/home/jess", "/tmp/"));
    }

    [Fact]
    public void ElsewhereTheyStayInTheUsersOwnTemp()
    {
        Assert.Equal(Path.Combine("/var/folders/ab/T/", "khost-screen"),
            ScreenTemp.Root(isLinux: false, Env(("XDG_RUNTIME_DIR", "/run/user/1000")), "/Users/jess", "/var/folders/ab/T/"));
    }

    [Fact]
    public void OnLinux_TheFoldersAreTheUsersAlone()
    {
        if (OperatingSystem.IsWindows()) return; // Unix file modes only
        var scratch = Path.Combine(Path.GetTempPath(), $"khost-screen-temp-test-{Guid.NewGuid():N}");
        try
        {
            var folder = Path.Combine(scratch, "khost-screen", "profiles");

            ScreenTemp.CreateFolder(folder, isLinux: true);

            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Assert.Equal(ownerOnly, File.GetUnixFileMode(folder));
            Assert.Equal(ownerOnly, File.GetUnixFileMode(Path.GetDirectoryName(folder)!));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void TheProfileOfAScreen_IsUnderTheScreensTempRoot()
    {
        Assert.Equal(Path.Combine(ScreenTemp.Current, "profiles", "Screen_1"), Program.ProfileDirectory("Screen 1"));
    }
}
