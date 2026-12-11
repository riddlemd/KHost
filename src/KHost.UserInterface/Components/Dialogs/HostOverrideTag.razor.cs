using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>A venue dialog row's mark that tonight's host overrides what the row edits: their name,
/// and in host mode a "↩ Venue's" button that hands the setting back to the venue.</summary>
/// <remarks>Draws nothing with no host picked. Names the dialog field the row edits, which maps to its
/// venue setting by name, so the tag holds no rule about any one setting. Its section redraws it
/// after each of its own draws, since a field's value can change while the tag's parameters do not.</remarks>
public partial class HostOverrideTag : IDisposable
{
    private string? _drawn;

    /// <summary>The <c>EditVenueModel</c> field the row edits, by <c>nameof</c>.</summary>
    [Parameter, EditorRequired] public string Field { get; set; } = "";

    /// <summary>A second field the same row edits, when it edits two (an image and its scaling).</summary>
    [Parameter] public string? AlsoField { get; set; }

    [CascadingParameter] public HostOverrideContext? Context { get; set; }

    [CascadingParameter] public VenueSettingsSection? Section { get; set; }

    private IEnumerable<string> Fields => AlsoField is null ? [Field] : [Field, AlsoField];

    private string HintText => Context is not { } context
        ? ""
        : context.HostMode
            ? $"{context.HostName}'s own value"
            : $"{context.HostName} overrides this: {context.HostName}'s value is used tonight, not this one";

    /// <summary>Whether the tag shows: the host overrides one of its fields.</summary>
    internal bool Shown => Context is { } context && Fields.Any(context.IsOverridden);

    /// <summary>The fields this tag stands for, counted once by its section.</summary>
    internal IEnumerable<string> FieldsShown => Shown ? Fields : [];

    public void Dispose()
    {
        Section?.Unregister(this);
        GC.SuppressFinalize(this);
    }

    /// <summary>Redraws when what it shows has moved since it was drawn.</summary>
    internal void Refresh()
    {
        if (Signature() != _drawn)
            StateHasChanged();
    }

    protected override void OnInitialized() => Section?.Register(this);

    protected override void OnAfterRender(bool firstRender) => _drawn = Signature();

    private string Signature() => $"{Context?.HostMode}:{Shown}";

    private void Drop()
    {
        foreach (var field in Fields)
            Context?.Drop(field);
    }
}
