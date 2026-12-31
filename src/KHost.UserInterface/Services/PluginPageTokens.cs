using System.Buffers.Text;
using System.Security.Cryptography;

namespace KHost.UserInterface.Services;

/// <summary>The per-open tokens a plugin's page proves itself with when it calls its own API.</summary>
/// <remarks>Host-only. A token is minted each time one of a page's <c>.html</c> files is served (the dialog opening
/// it, a browser tab loading it) and written into that document, where only the page itself can read it: another
/// site can make a browser send a request to this machine, but never read the answer, so it never learns a
/// token. Each is bound to one plugin's one page, lives while the page keeps using it (<see cref="IdleLifetime"/>)
/// and at most <see cref="MaxLive"/> are kept, the least recently used going first.</remarks>
public interface IPluginPageTokens
{
    /// <summary>A new token for <paramref name="pluginId"/>'s page <paramref name="key"/>.</summary>
    string Issue(string pluginId, string key);

    /// <summary>Whether <paramref name="token"/> was issued for this plugin's page and is still live; a valid one
    /// counts as used.</summary>
    bool IsValid(string pluginId, string key, string? token);
}

/// <inheritdoc />
public sealed class PluginPageTokens(TimeProvider time) : IPluginPageTokens
{
    /// <summary>How long a token lives unused: a page left open all night keeps its own alive by polling.</summary>
    internal static readonly TimeSpan IdleLifetime = TimeSpan.FromHours(12);

    /// <summary>The most tokens kept at once; every page load mints one.</summary>
    internal const int MaxLive = 256;

    /// <summary>32 random bytes, base64url without padding.</summary>
    private const int TokenLength = 43;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Holder> _tokens = new(StringComparer.Ordinal);

    public string Issue(string pluginId, string key)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var now = time.GetUtcNow();

        lock (_lock)
        {
            foreach (var expired in _tokens.Where(t => now - t.Value.LastUsed > IdleLifetime).Select(t => t.Key).ToList())
                _tokens.Remove(expired);

            while (_tokens.Count >= MaxLive)
                _tokens.Remove(_tokens.MinBy(t => t.Value.LastUsed).Key);

            _tokens[token] = new Holder(pluginId, key, now);
        }

        return token;
    }

    public bool IsValid(string pluginId, string key, string? token)
    {
        if (token is not { Length: TokenLength }) return false;

        var now = time.GetUtcNow();

        lock (_lock)
        {
            if (!_tokens.TryGetValue(token, out var holder)) return false;

            if (now - holder.LastUsed > IdleLifetime)
            {
                _tokens.Remove(token);
                return false;
            }

            if (!string.Equals(holder.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(holder.Key, key, StringComparison.Ordinal))
                return false;

            _tokens[token] = holder with { LastUsed = now };
            return true;
        }
    }

    private sealed record Holder(string PluginId, string Key, DateTimeOffset LastUsed);
}
