using System.Net;

namespace KHost.UserInterface.Services;

/// <summary>Builds the pieces of a confirmation's message, which the dialog renders as markup. A
/// name or title is whatever was typed, tagged or imported, so it goes through here and never
/// straight into the string: <c>Song &lt;Live&gt;</c> would lose its last word, and a name
/// holding a tag would become a live element in the console.</summary>
public static class DialogMarkup
{
    /// <summary>Stored text, shown in the message's emphasis.</summary>
    public static string Emphasis(string text) => $"<span class=\"kh-emphasis\">{WebUtility.HtmlEncode(text)}</span>";
}
