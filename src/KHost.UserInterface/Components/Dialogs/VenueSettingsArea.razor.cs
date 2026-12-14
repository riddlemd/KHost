using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>One area of the venue dialog (Venue, Screen, Songs &amp; music…), holding its sections.</summary>
/// <remarks>With a host picked, each section counts the settings inside that are the host's own and
/// reports it here; the area adds them up for its button down the left, so an area not shown still
/// says how many of the host's settings it holds.</remarks>
public partial class VenueSettingsArea
{
    private readonly Dictionary<VenueSettingsSection, int> _counts = [];
    private int _total;

    [Parameter, EditorRequired] public string Key { get; set; } = "";

    [Parameter, EditorRequired] public string Title { get; set; } = "";

    [Parameter] public bool Active { get; set; }

    /// <summary>Told the area's key and its new total of the host's settings when that moves.</summary>
    [Parameter] public Action<string, int>? CountChanged { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    internal void Report(VenueSettingsSection section, int count)
    {
        if (count == 0) _counts.Remove(section);
        else _counts[section] = count;

        var total = _counts.Values.Sum();
        if (total == _total)
            return;

        _total = total;
        CountChanged?.Invoke(Key, total);
    }
}
