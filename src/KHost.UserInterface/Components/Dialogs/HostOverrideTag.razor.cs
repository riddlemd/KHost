using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>A venue dialog row's mark that tonight's host overrides what the row edits: a "↩ Venue's"
/// button that hands the setting back to the venue (its hover says whose value it is).</summary>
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

    private string Signature() => $"{Shown}";

    private async Task DropAsync()
    {
        if (Context is not { } context)
            return;

        foreach (var field in Fields)
            await context.DropAsync(field);
    }
}
