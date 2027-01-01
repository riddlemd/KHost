using System.Text.RegularExpressions;
using KHost.Abstractions.Models.Plugins;

namespace KHost.UserInterface.Models;

/// <summary>Where a plugin's page lives and what the host writes into its documents.</summary>
public static partial class PluginPages
{
    /// <summary>The meta element a page's token is written into; page-kit.js reads it.</summary>
    public const string TokenMetaName = "khost-page-token";

    /// <summary>The meta element naming the page's API address; page-kit.js reads it.</summary>
    public const string ApiMetaName = "khost-page-api";

    /// <summary>The page's folder address: <c>/plugins/{id}/pages/{key}/</c>.</summary>
    public static string BaseFor(string pluginId, string key) => $"/plugins/{pluginId}/pages/{key}/";

    /// <summary>The address a page opens on: its entry file.</summary>
    public static string UrlFor(string pluginId, PluginPage page) => BaseFor(pluginId, page.Key) + page.Entry;

    /// <summary>The page's API address, to which a path is appended.</summary>
    public static string ApiFor(string pluginId, string key) => BaseFor(pluginId, key) + "api/";

    /// <summary><paramref name="html"/> with the page's token and API address written into its head, where
    /// page-kit.js finds them.</summary>
    /// <remarks>Only the document itself reads them: no other site can read a response from this host. The token
    /// is base64url and the address a GUID and a checked key, so neither needs escaping.</remarks>
    public static string WithPageMeta(string html, string token, string apiAddress)
    {
        var meta = $"<meta name=\"{TokenMetaName}\" content=\"{token}\"><meta name=\"{ApiMetaName}\" content=\"{apiAddress}\">";

        var head = HeadTag().Match(html);
        if (head.Success) return html.Insert(head.Index + head.Length, meta);

        // No head: after the doctype, so the document stays out of quirks mode; the parser puts them in the head.
        var doctype = Doctype().Match(html);
        return doctype.Success ? html.Insert(doctype.Index + doctype.Length, meta) : meta + html;
    }

    [GeneratedRegex(@"<head(?=[\s>/])[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HeadTag();

    [GeneratedRegex(@"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Doctype();
}
