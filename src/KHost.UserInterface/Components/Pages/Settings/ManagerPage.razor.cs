using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace KHost.UserInterface.Components.Pages.Settings;

/// <summary>The frame every manager page shares: the card with its title and Add buttons, the search
/// box, the empty state, and the table with its page buttons under it.</summary>
/// <remarks>The page keeps its own table (head, rows, any bar under it), dialogs and code; this only
/// draws around them. The table stays in the page's markup so the page's scoped styles still reach it.</remarks>
public partial class ManagerPage<TItem>
{
    /// <summary>What the page's table shows, and the search box and page buttons drive.</summary>
    [Parameter, EditorRequired] public PagedSearch<TItem> Search { get; set; } = default!;

    [Parameter, EditorRequired] public string Title { get; set; } = "";

    /// <summary>The icon before the title.</summary>
    [Parameter, EditorRequired] public string TitleIcon { get; set; } = "";

    /// <summary>The buttons right of the title (Add, Import).</summary>
    [Parameter] public RenderFragment? HeaderActions { get; set; }

    [Parameter] public string SearchPlaceholder { get; set; } = "";

    /// <summary>Set to search on a key (Enter) instead of when the box changes.</summary>
    [Parameter] public EventCallback<KeyboardEventArgs> OnSearchKeyDown { get; set; }

    /// <summary>Shown with no rows and no search.</summary>
    [Parameter] public string EmptyIcon { get; set; } = "";

    [Parameter] public string EmptyText { get; set; } = "";

    /// <summary>Shown with no rows for a search.</summary>
    [Parameter] public string NoMatchText { get; set; } = "";

    /// <summary>The table, drawn whenever there are rows (or before the first read).</summary>
    [Parameter] public RenderFragment? Table { get; set; }

    /// <summary>Set to do more on a page move than <see cref="PagedSearch{T}.PreviousAsync"/>.</summary>
    [Parameter] public EventCallback OnPreviousPage { get; set; }

    /// <summary>Set to do more on a page move than <see cref="PagedSearch{T}.NextAsync"/>.</summary>
    [Parameter] public EventCallback OnNextPage { get; set; }

    private Task PreviousAsync() => OnPreviousPage.HasDelegate ? OnPreviousPage.InvokeAsync() : Search.PreviousAsync();

    private Task NextAsync() => OnNextPage.HasDelegate ? OnNextPage.InvokeAsync() : Search.NextAsync();
}
