using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>Picks one of a venue's playlists (ads, break music, visualisations) by name, from a
/// list the section has already read; the whole list shows on open.</summary>
public partial class VenuePlaylistPicker<TItem>
{
    /// <summary>Every playlist on offer.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<TItem> Items { get; set; } = [];

    /// <summary>A playlist's name, shown in the field and matched against what is typed.</summary>
    [Parameter, EditorRequired] public Func<TItem, string> Name { get; set; } = _ => "";

    /// <summary>The picked playlist's id; null for none, as is an id not in <see cref="Items"/>.</summary>
    [Parameter] public Guid? SelectedId { get; set; }

    [Parameter] public EventCallback<Guid?> SelectedIdChanged { get; set; }

    /// <summary>Shown while nothing is picked; say what none means here.</summary>
    [Parameter] public string Placeholder { get; set; } = "None";

    [Parameter] public string Class { get; set; } = "kh-venue-settings__picker";

    private TItem? _selected;

    protected override void OnParametersSet()
        => _selected = SelectedId is { } id ? Items.FirstOrDefault(item => item.Id == id) : null;

    /// <summary>Clearing the field picks none.</summary>
    private async Task OnChangedAsync(TItem? item)
    {
        _selected = item;
        await SelectedIdChanged.InvokeAsync(item?.Id);
    }

    private Task<IReadOnlyList<TItem>> SearchAsync(string term)
        => Task.FromResult<IReadOnlyList<TItem>>(
            [.. Items.Where(item => Name(item).Contains(term, StringComparison.OrdinalIgnoreCase))]);
}
