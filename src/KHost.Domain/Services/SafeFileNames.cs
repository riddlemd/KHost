namespace KHost.Domain.Services;

/// <summary>Turns a host's free text into something every system accepts as a file name.</summary>
internal static class SafeFileNames
{
    // Every character some system refuses in a name, not only this one's: a file written on a Mac
    // may be copied to Windows, where Path.GetInvalidFileNameChars is longer.
    private static readonly HashSet<char> Unsafe =
        [.. Path.GetInvalidFileNameChars(), '/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    /// <summary><paramref name="text"/> with each character no system allows in a file name, and each
    /// control character, replaced by <paramref name="replacement"/>. Nothing is trimmed.</summary>
    public static string ReplaceUnsafeCharacters(string text, char replacement)
        => string.Create(text.Length, (text, replacement), static (span, state) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var c = state.text[i];
                span[i] = Unsafe.Contains(c) || char.IsControl(c) ? state.replacement : c;
            }
        });
}
