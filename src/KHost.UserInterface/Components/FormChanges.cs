using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UserInterface.Components;

/// <summary>For a control that writes its model itself rather than through an <c>Input*</c>
/// component (a colour picker, a preset button, a picker's callback).</summary>
public static class FormChanges
{
    /// <summary>Tells the form <paramref name="field"/> changed, so what listens to it (Edit Venue's
    /// previews) hears it as it hears a typed field. Nothing when there is no form.</summary>
    public static void NotifyChanged(this EditContext? form, string field)
    {
        if (form is not null)
            form.NotifyFieldChanged(form.Field(field));
    }
}
