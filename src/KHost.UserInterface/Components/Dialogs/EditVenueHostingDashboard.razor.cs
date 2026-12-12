using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Hosting Dashboard" section: how the console works at this venue (or
/// for tonight's host), what was App Settings → Hosting Dashboard. The estimated wait rows sit in
/// Queue behavior, beside the switch that shows the wait.</summary>
public partial class EditVenueHostingDashboard
{
    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    [Inject] private IMediaSearchService MediaSearch { get; set; } = default!;

    /// <summary>"Remember" plus every mode the search panel itself offers, Local included, so the
    /// setting never disagrees with what the panel's own dropdown shows.</summary>
    private IReadOnlyList<string> SearchModeChoices => [
        SearchModes.Remember,
        .. MediaSearch.Providers.Select(provider => provider.SourceName),
    ];

    private string SearchModeLabel(string mode) =>
        mode == SearchModes.Remember
            ? "Remember the last one used"
            : MediaSearch.Providers.FirstOrDefault(provider => provider.SourceName == mode)?.DisplayName ?? mode;
}
