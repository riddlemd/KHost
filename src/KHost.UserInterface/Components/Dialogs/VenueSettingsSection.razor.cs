using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>One section of a venue dialog area, under its title.</summary>
/// <remarks>With a host picked, its title counts the settings inside that are the host's own: the
/// rows' <see cref="HostOverrideTag"/>s register here, and after each draw the section redraws any
/// tag (and its own count) whose answer moved.</remarks>
public partial class VenueSettingsSection : IDisposable
{
    private readonly List<HostOverrideTag> _tags = [];
    private int _count;
    private bool _disposed;

    /// <summary>The section's heading; none for an area that is one run of rows.</summary>
    [Parameter] public string? Title { get; set; }

    /// <summary>A field the whole section edits as one setting (the screen layout): the host's tag
    /// sits in the title.</summary>
    [Parameter] public string? Field { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    [CascadingParameter] public HostOverrideContext? Context { get; set; }

    [CascadingParameter] public VenueSettingsArea? Area { get; set; }

    /// <summary>What the area's jump links scroll to: the title's words, or the area's key.</summary>
    internal string Id => IdFor(Title ?? Area?.Key ?? "rows");

    internal static string IdFor(string title)
        => "venue-section-" + string.Join('-', System.Text.RegularExpressions.Regex.Split(title.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0));

    public void Dispose()
    {
        _disposed = true;
        Area?.Report(this, 0);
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

    protected override void OnParametersSet()
    {
        _count = Count();
        Area?.Report(this, _count);
    }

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
        Area?.Report(this, count);
        StateHasChanged();
    }

    private int Count() => _tags.SelectMany(tag => tag.FieldsShown).Distinct(StringComparer.Ordinal).Count();

    private string CountText(HostOverrideContext context)
        => _count == 1 ? $"1 setting here is {context.HostName}'s own" : $"{_count} settings here are {context.HostName}'s own";
}
