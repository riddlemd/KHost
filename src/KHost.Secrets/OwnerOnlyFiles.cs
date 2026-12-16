namespace KHost.Secrets;

/// <summary>Files only this user may read or write: the secret store's and the screen keys.</summary>
public static class OwnerOnlyFiles
{
    private const UnixFileMode ReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>A new file at <paramref name="path"/>, open for writing, owner-only from the moment it
    /// exists (no window where another user could open it). Throws if the file is already there.</summary>
    public static FileStream Create(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = ReadWrite;

        return new FileStream(path, options);
    }
}
