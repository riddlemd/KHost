using System.Buffers;
using KHost.Secrets.Interop;
using KHost.Secrets.Interop.Windows;

namespace KHost.Secrets;

/// <summary>Windows Credential Manager, via the ported WindowsCredentialManager.</summary>
/// <remarks>Chosen over raw DPAPI: the entry is somewhere a person can find, inspect and revoke.</remarks>
public sealed class WindowsSecretStore : ISecretStore
{
    /// <summary>Scheme and authority the service name hangs off, so the store below gets the URL
    /// it expects. "khost" rather than "https" so nothing reads a vault entry as a real address.
    /// </summary>
    internal const string TargetPrefix = "khost://secret/";

    private static readonly SearchValues<char> UnsafeInAccount = SearchValues.Create("/?#%\\");

    private readonly ICredentialStore _credentials = new WindowsCredentialManager();

    public string? Get(string service, string account)
        => _credentials.Get(TargetFor(service), AccountFor(account))?.Password;

    public void Set(string service, string account, string secret)
        => _credentials.AddOrUpdate(TargetFor(service), AccountFor(account), secret);

    public bool Remove(string service, string account) => _credentials.Remove(TargetFor(service), AccountFor(account));

    /// <summary>Carries an arbitrary service name across to a store that only speaks URLs.</summary>
    /// <remarks><see cref="ISecretStore"/> takes any string — a plugin's secrets are filed under
    /// "KHost plugin &lt;id&gt;" — while the ported <see cref="WindowsCredentialManager"/> is from
    /// Git Credential Manager, where a service is always a URL and the target name is built by
    /// parsing it. Handed a name with a space in it, it threw before writing anything, so every
    /// secret this machine was asked to keep was silently dropped. Escaped because the name goes
    /// in the path, and a raw space makes a target name that will not parse back.</remarks>
    internal static string TargetFor(string service) => TargetPrefix + Uri.EscapeDataString(service);

    /// <summary>Carries a plugin's key into the target name, where the ported store puts the account
    /// as the URL's user part (<c>khost://key@secret/...</c>).</summary>
    /// <remarks>A key with <c>/</c>, <c>?</c> or <c>#</c> ended the URL's authority early, so the target
    /// never matched itself: written, never read back. Only such keys (and <c>%</c> and <c>\</c>, so no
    /// two keys meet under one escaped name) are escaped; every other key keeps the name it was
    /// stored under.</remarks>
    internal static string AccountFor(string account)
        => account.AsSpan().IndexOfAny(UnsafeInAccount) < 0 ? account : Uri.EscapeDataString(account);
}
