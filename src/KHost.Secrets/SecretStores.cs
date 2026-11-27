namespace KHost.Secrets;

/// <summary>Picks the store for the platform this is running on.</summary>
public static class SecretStores
{
    /// <summary>The <c>Secrets:Store</c> value that puts macOS back on the keychain.</summary>
    public const string KeychainPreference = "Keychain";

    /// <summary>Owner-only files on macOS, Credential Manager on Windows, the Secret Service on Linux.</summary>
    /// <param name="fileRoot">Where <see cref="FileSecretStore"/> keeps its files.</param>
    /// <param name="preference">The <c>Secrets:Store</c> setting: <see cref="KeychainPreference"/>
    /// keeps macOS on the keychain, for a build signed with an Apple Developer ID, whose items survive
    /// updates. Anything else, or nothing, takes the default.</param>
    /// <remarks>No store otherwise: silently dropping a credential only hides the failure.</remarks>
    public static ISecretStore ForThisMachine(string fileRoot, string? preference = null)
        => Pick(OperatingSystem.IsMacOS(), OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), preference) switch
        {
            SecretStoreKind.Files => new FileSecretStore(fileRoot),
            SecretStoreKind.Keychain => new MacOsSecretStore(),
            SecretStoreKind.CredentialManager => new WindowsSecretStore(),
            _ => new LinuxSecretStore(),
        };

    /// <summary>Which store a platform gets, decided apart from building it: each OS store refuses to
    /// be built anywhere else.</summary>
    internal static SecretStoreKind Pick(bool isMacOS, bool isWindows, bool isLinux, string? preference)
    {
        if (isMacOS)
        {
            // The keychain only on request: without a team ID its items answer one build alone, so
            // the next update meets a prompt macOS will not let the host answer, and the secret is lost.
            return string.Equals(preference?.Trim(), KeychainPreference, StringComparison.OrdinalIgnoreCase)
                ? SecretStoreKind.Keychain
                : SecretStoreKind.Files;
        }

        if (isWindows)
            return SecretStoreKind.CredentialManager;

        if (isLinux)
            return SecretStoreKind.SecretService;

        throw new PlatformNotSupportedException(
            "KHost has no secret store for this platform, and will not keep a credential without one.");
    }
}

/// <summary>The stores <see cref="SecretStores"/> chooses between.</summary>
internal enum SecretStoreKind
{
    Files = 0,
    Keychain = 1,
    CredentialManager = 2,
    SecretService = 3,
}
