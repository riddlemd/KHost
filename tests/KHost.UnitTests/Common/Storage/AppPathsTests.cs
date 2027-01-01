using KHost.Common.Storage;

namespace KHost.UnitTests.Common.Storage;

public sealed class AppPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "khost-apppaths-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    // MIGRATION: test of the four-argument Resolve kept for older KHost.Common callers; remove at contracts 2.0
    [Fact]
    public void Resolve_OnMacOS_IsApplicationSupport()
        => Assert.Equal(
            Path.Combine("/Users/someone", "Library", "Application Support", "KHost"),
            AppPaths.Resolve(null, isMacOS: true, "/Applications/KHost.app/Contents/MacOS/", "/Users/someone"));

    // MIGRATION: test of the four-argument Resolve kept for older KHost.Common callers; remove at contracts 2.0
    [Fact]
    public void Resolve_ElsewhereThanMacOS_IsBesideTheExecutable()
        => Assert.Equal("/opt/khost/", AppPaths.Resolve(null, isMacOS: false, "/opt/khost/", "/home/someone"));

    // MIGRATION: test of the four-argument Resolve kept for older KHost.Common callers; remove at contracts 2.0
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Resolve_Overridden_IsTheOverrideOnEveryOs(bool isMacOS)
        => Assert.Equal(Path.GetFullPath("/tmp/khost-data"), AppPaths.Resolve("/tmp/khost-data", isMacOS, "/opt/khost/", "/home/someone"));

    [Fact]
    public void Given_Windows_When_TheDataRootIsResolved_Then_ItIsKHostUnderLocalAppDataNotTheAppFolder()
    {
        // Given
        const string appFolder = @"C:\Users\someone\AppData\Local\KHost.App\current\";
        const string localAppData = @"C:\Users\someone\AppData\Local";

        // When
        var root = AppPaths.Resolve(null, isMacOS: false, isWindows: true, appFolder, @"C:\Users\someone", localAppData);

        // Then
        Assert.Equal(Path.Combine(localAppData, "KHost"), root);
    }

    [Fact]
    public void Given_Linux_When_TheDataRootIsResolved_Then_ItIsBesideTheExecutable()
    {
        // Given
        const string appFolder = "/opt/khost/";

        // When
        var root = AppPaths.Resolve(null, isMacOS: false, isWindows: false, appFolder, "/home/someone", "");

        // Then
        Assert.Equal(appFolder, root);
    }

    [Fact]
    public void Given_MacOS_When_TheDataRootIsResolved_Then_ItIsApplicationSupport()
    {
        // Given
        const string home = "/Users/someone";

        // When
        var root = AppPaths.Resolve(null, isMacOS: true, isWindows: false, "/Applications/KHost.app/Contents/MacOS/", home, "");

        // Then
        Assert.Equal(Path.Combine(home, "Library", "Application Support", "KHost"), root);
    }

    [Fact]
    public void Given_AnOverrideOnWindows_When_TheDataRootIsResolved_Then_TheOverrideWins()
    {
        // Given
        const string overrideRoot = "/tmp/khost-data";

        // When
        var root = AppPaths.Resolve(overrideRoot, isMacOS: false, isWindows: true, @"C:\app\", @"C:\Users\someone", @"C:\Users\someone\AppData\Local");

        // Then
        Assert.Equal(Path.GetFullPath(overrideRoot), root);
    }

    // MIGRATION: test of AdoptLegacyData (Windows data beside the executable); remove with it (no supported update path before 2.0.0)
    [Fact]
    public void AdoptLegacyData_NewDataRoot_CopiesTheCacheAndPlugins()
    {
        var legacy = Path.Combine(_root, "legacy");
        var data = Path.Combine(_root, "data");
        Write(Path.Combine(legacy, "cache", "khost.db"), "library");
        Write(Path.Combine(legacy, "plugins", "lrclib", "plugin.dll"), "plugin");
        Write(Path.Combine(legacy, "logs", "host.log"), "log");

        Assert.True(AppPaths.AdoptLegacyData(legacy, data));

        Assert.Equal("library", File.ReadAllText(Path.Combine(data, "cache", "khost.db")));
        Assert.Equal("plugin", File.ReadAllText(Path.Combine(data, "plugins", "lrclib", "plugin.dll")));
        Assert.False(Directory.Exists(Path.Combine(data, "logs")));
    }

    // MIGRATION: test of AdoptLegacyData (Windows data beside the executable); remove with it (no supported update path before 2.0.0)
    /// <summary>A rebuilt dev bundle carries the old copy again: it must not replace the live library.</summary>
    [Fact]
    public void AdoptLegacyData_DataRootAlreadyHoldsData_CopiesNothing()
    {
        var legacy = Path.Combine(_root, "legacy");
        var data = Path.Combine(_root, "data");
        Write(Path.Combine(legacy, "cache", "khost.db"), "old");
        Write(Path.Combine(data, "cache", "khost.db"), "live");

        Assert.False(AppPaths.AdoptLegacyData(legacy, data));

        Assert.Equal("live", File.ReadAllText(Path.Combine(data, "cache", "khost.db")));
    }

    // MIGRATION: test of AdoptLegacyData (Windows data beside the executable); remove with it (no supported update path before 2.0.0)
    /// <summary>Windows and Linux keep their data beside the executable: there is nowhere to move it, even before the
    /// first run has made a library.</summary>
    [Fact]
    public void AdoptLegacyData_SameFolder_CopiesNothing()
    {
        Write(Path.Combine(_root, "plugins", "lrclib", "plugin.dll"), "plugin");

        Assert.False(AppPaths.AdoptLegacyData(_root, _root));
    }

    // MIGRATION: test of AdoptLegacyData (Windows data beside the executable); remove with it (no supported update path before 2.0.0)
    [Fact]
    public void AdoptLegacyData_NothingToAdopt_ReportsNothing()
        => Assert.False(AppPaths.AdoptLegacyData(Path.Combine(_root, "empty"), Path.Combine(_root, "data")));

    // MIGRATION: test of AdoptLegacyData (Windows data beside the executable); remove with it (no supported update path before 2.0.0)
    /// <summary>A copy cut off part-way (a kill, a full disk, a file it cannot read) leaves no partial
    /// cache to be taken for the library, so the next start copies the whole of it.</summary>
    [Fact]
    public void AdoptLegacyData_ACopyCutOffPartWay_IsCopiedWholeOnTheNextStart()
    {
        var legacy = Path.Combine(_root, "legacy");
        var data = Path.Combine(_root, "data");
        Write(Path.Combine(legacy, "cache", "settings.json"), "settings");
        Write(Path.Combine(legacy, "cache", "khost.db"), "library");
        Write(Path.Combine(legacy, "plugins", "lrclib", "plugin.dll"), "plugin");

        using (new FileStream(Path.Combine(legacy, "cache", "khost.db"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => AppPaths.AdoptLegacyData(legacy, data));

        Assert.True(AppPaths.AdoptLegacyData(legacy, data));

        Assert.Equal("library", File.ReadAllText(Path.Combine(data, "cache", "khost.db")));
        Assert.Equal("settings", File.ReadAllText(Path.Combine(data, "cache", "settings.json")));
        Assert.Equal("plugin", File.ReadAllText(Path.Combine(data, "plugins", "lrclib", "plugin.dll")));
        Assert.Equal(["cache", "plugins"], Directory.GetDirectories(data).Select(Path.GetFileName).Order());
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
