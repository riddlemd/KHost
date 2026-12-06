using System.Text.Json;
using System.Text.Json.Serialization;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>An edit dialog's draft written out as text, so Esc can tell whether anything moved since
/// the dialog opened.</summary>
/// <remarks>Compared as a whole because the form's <c>EditContext</c> hears only <c>Input*</c>
/// components: a colour picker, a preset button, a plain checkbox or a slider writes the draft
/// without it, and its edit would otherwise go with no question.</remarks>
internal static class DraftSnapshot
{
    private static readonly JsonSerializerOptions _options = new() { ReferenceHandler = ReferenceHandler.IgnoreCycles };

    public static string Of(object? draft) => JsonSerializer.Serialize(draft, _options);
}
