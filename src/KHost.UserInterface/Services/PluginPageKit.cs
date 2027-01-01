using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Services;

/// <summary>The page kit a plugin's page loads from the host: <c>page-kit.css</c> (the theme in use as
/// <c>--kh-*</c> variables, then the base classes) and <c>page-kit.js</c> (<c>khost.api</c>, resize, title,
/// close, live theme). Both are embedded in this assembly: in the window the host serves no console files.</summary>
/// <remarks>Versioned with the contracts: a page built against one keeps working on a later 1.x host, so classes
/// and calls here are only ever added to.</remarks>
public static class PluginPageKit
{
    private static readonly Lazy<string> BaseStylesheet = new(() => Read("plugin-page-kit/page-kit.css"));
    private static readonly Lazy<string> ScriptText = new(() => Read("plugin-page-kit/page-kit.js"));

    /// <summary>page-kit.js as served.</summary>
    public static string Script => ScriptText.Value;

    /// <summary>The kit's base classes, with no theme.</summary>
    public static string BaseClasses => BaseStylesheet.Value;

    /// <summary>page-kit.css for a theme whose values are <paramref name="variables"/>: every console variable,
    /// unset ones at their defaults, then the base classes.</summary>
    public static string BuildStylesheet(Dictionary<string, string> variables)
        => ThemeCss.Build(new ThemeDefinition { Variables = variables }) + BaseClasses;

    /// <summary>A strong ETag for <paramref name="text"/>: page-kit.js compares it to spot a theme change in a
    /// browser tab, where no dialog tells it.</summary>
    public static string ETagFor(string text)
        => $"\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant()}\"";

    private static string Read(string name)
    {
        using var stream = typeof(PluginPageKit).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"The page kit's {name} is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
