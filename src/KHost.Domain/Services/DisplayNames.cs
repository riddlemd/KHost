namespace KHost.Domain.Services;

/// <summary>A name to show for something that declares only an id.</summary>
public static class DisplayNames
{
    /// <summary>A kebab-case id read as capitalised words: "neon-night" is "Neon Night". Used for a
    /// built-in theme, and for a plugin theme or sound that names no name of its own.</summary>
    public static string FromId(string id)
        => string.Join(' ', id.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
}
