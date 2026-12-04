using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Pages.Settings;

/// <summary>The small icon-and-words line under a plugin row's description. Links open in the
/// system browser, never inside KHost.</summary>
public partial class PluginMetaLine
{
    [Inject] private IExternalLinkService ExternalLinks { get; set; } = default!;

    [Parameter] public IReadOnlyList<PluginMetaItem> Items { get; set; } = [];
}
