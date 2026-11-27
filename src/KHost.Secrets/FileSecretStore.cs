using System.Security.Cryptography;
using System.Text;

namespace KHost.Secrets;

/// <summary>Secrets as owner-only files, one per (service, account) pair, named by a hash of the pair.</summary>
/// <remarks>
/// <para>The macOS default. A keychain item answers only the exact build that wrote it unless the
/// app carries an Apple Developer team ID, which a self-signed or ad-hoc build never does, so every
/// update or rebuild of KHost met a password prompt macOS would not let the host answer, and the
/// secret was lost. A file outlives any number of builds.</para>
/// <para>The trade: anything running as this user can read the files, as it can <c>~/.ssh</c>.
/// FileVault still covers a stolen machine. Names are a hash, never the pair itself, so a crafted
/// account cannot climb out of the folder, and a listing gives away nothing about whose they are.</para>
/// </remarks>
public sealed class FileSecretStore : ISecretStore
{
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _root;
    private readonly Lock _gate = new();

    /// <param name="root">The folder the secrets live in; made owner-only on first write.</param>
    public FileSecretStore(string root) => _root = root;

    /// <summary>The folder the secrets live in.</summary>
    public string Root => _root;

    public string? Get(string service, string account)
    {
        var path = PathFor(service, account);

        lock (_gate)
        {
            try { return File.ReadAllText(path, Encoding.UTF8); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
    }

    public void Set(string service, string account, string secret)
    {
        var path = PathFor(service, account);

        lock (_gate)
        {
            EnsureFolder();

            // Written beside the target and moved over it, so a crash leaves the old secret or the
            // new one, never half of either. Created owner-only rather than tightened after: a
            // chmod after the write leaves a moment where the umask decides who can read it.
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var file = CreateOwnerOnly(temporary))
                {
                    var bytes = Encoding.UTF8.GetBytes(secret);
                    file.Write(bytes);
                    file.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    public bool Remove(string service, string account)
    {
        var path = PathFor(service, account);

        lock (_gate)
        {
            if (!File.Exists(path)) return false;

            File.Delete(path);
            return true;
        }
    }

    /// <summary>The file a pair is kept in.</summary>
    internal string PathFor(string service, string account)
    {
        // The separator cannot appear in either half's UTF-8, so ("ab", "c") and ("a", "bc") differ.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{service}\0{account}"));
        return Path.Combine(_root, Convert.ToHexStringLower(hash) + ".secret");
    }

    private void EnsureFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_root);
            return;
        }

        Directory.CreateDirectory(_root, OwnerOnlyFolder);
        // A folder made before this ran, or by hand, is tightened too.
        File.SetUnixFileMode(_root, OwnerOnlyFolder);
    }

    private static FileStream CreateOwnerOnly(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyFile;

        return new FileStream(path, options);
    }
}
