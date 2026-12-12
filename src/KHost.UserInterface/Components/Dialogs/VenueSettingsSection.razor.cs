using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>One titled section of the venue dialog, collapsed until the host opens it.</summary>
/// <remarks>With a host picked, its title counts the settings inside that are the host's own: the
/// rows' <see cref="HostOverrideTag"/>s register here, and after each draw the section redraws any
/// tag (and its own count) whose answer moved.</remarks>
public partial class VenueSettingsSection : IDisposable
{
    private readonly List<HostOverrideTag> _tags = [];
    private int _count;
    private bool _disposed;

    [Parameter, EditorRequired] public string Title { get; set; } = "";

    /// <summary>A field the whole section edits as one setting (the screen layout): the host's tag
    /// sits in the title.</summary>
    [Parameter] public string? Field { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    [CascadingParameter] public HostOverrideContext? Context { get; set; }

    public void Dispose()
    {
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    internal void Register(HostOverrideTag tag)
    {
        _tags.Add(tag);
        Recount();
    }

    internal void Unregister(HostOverrideTag tag)
    {
        _tags.Remove(tag);

        // A row a switch hid takes its count with it, once the renderer is free to redraw.
        if (!_disposed)
            _ = InvokeAsync(() => { if (!_disposed) Recount(); });
    }

    protected override void OnParametersSet() => _count = Count();

    protected override void OnAfterRender(bool firstRender)
    {
        foreach (var tag in _tags.ToList())
            tag.Refresh();

        Recount();
    }

    private void Recount()
    {
        var count = Count();
        if (count == _count)
            return;

        _count = count;
        StateHasChanged();
    }

    private int Count() => _tags.SelectMany(tag => tag.FieldsShown).Distinct(StringComparer.Ordinal).Count();

    private string CountText(HostOverrideContext context)
        => _count == 1 ? $"1 setting here is {context.HostName}'s own" : $"{_count} settings here are {context.HostName}'s own";
}
