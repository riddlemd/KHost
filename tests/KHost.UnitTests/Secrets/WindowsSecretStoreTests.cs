using System.Runtime.CompilerServices;
using KHost.Secrets;
using KHost.Secrets.Interop.Windows;
using KHost.Secrets.Interop.Windows.Native;

namespace KHost.UnitTests.Secrets;

/// <summary>The names the Windows store files a secret under. Runs on any OS: only the target-name
/// building and matching are exercised, never Credential Manager itself.</summary>
public class WindowsSecretStoreTests
{
    private const string Service = "KHost plugin 0a000000-0000-4000-8000-0000000000d1";

    // The constructor only reads the platform; the naming methods need nothing from it.
    private readonly WindowsCredentialManager _manager =
        (WindowsCredentialManager)RuntimeHelpers.GetUninitializedObject(typeof(WindowsCredentialManager));

    /// <summary>A plugin's second key goes into the target name; one with a slash used to make a
    /// target that never matched itself, so the secret was written but never read back.</summary>
    [Theory]
    [InlineData("oauth/refresh")]
    [InlineData("token?scope")]
    [InlineData("token#1")]
    [InlineData("100%")]
    [InlineData("a\\b")]
    [InlineData("refresh")]
    public void AKeysOwnTarget_MatchesItWhenReadBack(string key)
    {
        var service = WindowsSecretStore.TargetFor(Service);
        var account = WindowsSecretStore.AccountFor(key);
        var stored = new Win32Credential { TargetName = _manager.CreateTargetName(service, account), UserName = account };

        Assert.True(_manager.IsMatch(service, account, stored));
    }

    /// <summary>Keys that already worked keep their stored name, so no saved sign-in is lost.</summary>
    [Theory]
    [InlineData("refresh")]
    [InlineData("access_token")]
    [InlineData("user name")]
    public void AccountFor_LeavesAnOrdinaryKeyAsItIs(string key)
        => Assert.Equal(key, WindowsSecretStore.AccountFor(key));
}
