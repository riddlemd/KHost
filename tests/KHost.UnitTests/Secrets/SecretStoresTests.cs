using KHost.Secrets;

namespace KHost.UnitTests.Secrets;

/// <summary>Which store a machine gets.</summary>
public class SecretStoresTests
{
    /// <summary>A keychain item answers one build only, so macOS defaults to files that survive updates.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("File")]
    [InlineData("something else")]
    public void MacOS_ByDefault_KeepsSecretsInFiles(string? preference)
    {
        Assert.Equal(SecretStoreKind.Files, SecretStores.Pick(isMacOS: true, isWindows: false, isLinux: false, preference));
    }

    /// <summary>For a build signed with an Apple Developer ID, whose keychain items do survive updates.</summary>
    [Theory]
    [InlineData("Keychain")]
    [InlineData("keychain")]
    [InlineData(" Keychain ")]
    public void MacOS_AskedForTheKeychain_UsesIt(string preference)
    {
        Assert.Equal(SecretStoreKind.Keychain, SecretStores.Pick(isMacOS: true, isWindows: false, isLinux: false, preference));
    }

    /// <summary>Their stores are not tied to one build, so they stay as they were, whatever the setting.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Keychain")]
    public void WindowsAndLinux_KeepTheirOwnStores(string? preference)
    {
        Assert.Equal(SecretStoreKind.CredentialManager, SecretStores.Pick(isMacOS: false, isWindows: true, isLinux: false, preference));
        Assert.Equal(SecretStoreKind.SecretService, SecretStores.Pick(isMacOS: false, isWindows: false, isLinux: true, preference));
    }

    [Fact]
    public void NoKnownPlatform_RefusesRatherThanDropTheSecret()
    {
        Assert.Throws<PlatformNotSupportedException>(
            () => SecretStores.Pick(isMacOS: false, isWindows: false, isLinux: false, null));
    }

    /// <summary>The default on this machine, built for real, keeps a secret in the folder it was given.</summary>
    [Fact]
    public void ForThisMachine_OnMacOS_BuildsTheFileStoreAtTheRootGiven()
    {
        if (!OperatingSystem.IsMacOS()) return;

        var root = Path.Combine(Path.GetTempPath(), "khost-secret-stores-tests", Guid.NewGuid().ToString("N"));

        Assert.Equal(root, Assert.IsType<FileSecretStore>(SecretStores.ForThisMachine(root)).Root);
    }
}
