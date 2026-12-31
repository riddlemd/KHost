using System.Security.Cryptography;
using System.Text;
using KHost.IPC.SignalR.Contracts;
using KHost.Secrets;
using Microsoft.Extensions.Logging;
using KHost.Common.Storage;

namespace KHost.Domain.Services.Displays.LocalScreen;

/// <summary>Per-screen keys as files, named by a hash of the screen id, never the id itself.</summary>
/// <remarks>A crafted id with path separators could otherwise escape the directory.</remarks>
public sealed class FileScreenKeyStore : IScreenKeyStore
{
    private const int KeyBytes = 32;

    private readonly string _root;
    private readonly ILogger<FileScreenKeyStore> _logger;

    public FileScreenKeyStore(ILogger<FileScreenKeyStore> logger)
        : this(Path.Combine(AppPaths.Cache, "screens"), logger)
    {
    }

    internal FileScreenKeyStore(string root, ILogger<FileScreenKeyStore> logger)
    {
        _root = root;
        _logger = logger;
    }

    public async Task<string> ProvisionAsync(string screenId, CancellationToken cancellationToken = default)
    {
        var path = PathFor(screenId);
        var key = Encoding.ASCII.GetBytes(Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes)));

        // Owner-only where the platform honors it: a key another local user can read is a key.
        // The temporary file is created that way rather than tightened after the write (a chmod
        // afterwards leaves a moment where the umask decides who can read it), and saved whole over
        // the target, which takes its mode, so a relaunch replacing an older key file gets it too.
        await WholeFiles.SaveAsync(path, (file, token) => file.WriteAsync(key, token).AsTask(), OwnerOnlyFiles.Create,
            cancellationToken: cancellationToken);

        return path;
    }

    public byte[]? GetKey(string screenId)
    {
        var path = PathFor(screenId);
        if (!File.Exists(path)) return null;

        try
        {
            return Convert.FromBase64String(File.ReadAllText(path).Trim());
        }
        catch (FormatException)
        {
            _logger.LogWarning("Screen key file for '{ScreenId}' is not valid base64", screenId);
            return null;
        }
    }

    public void Revoke(string screenId)
    {
        var path = PathFor(screenId);

        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not remove screen key for '{ScreenId}'", screenId);
        }
    }

    private string PathFor(string screenId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(screenId));
        return Path.Combine(_root, Convert.ToHexStringLower(hash) + ".key");
    }
}
