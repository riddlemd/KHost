using KHost.Abstractions.Models;
using KHost.Domain.Services.Hosts;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components;

/// <summary>The settings menu's host picker: no host, or any member of the Hosts group.</summary>
public partial class HostFlyout
{
    [Inject] private IHostsService HostsService { get; set; } = default!;

    /// <summary>The hosts to offer, by name; the menu reads them for its own row.</summary>
    [Parameter] public IReadOnlyList<KHostUser> Hosts { get; set; } = [];

    [Parameter] public Guid? SelectedHostId { get; set; }

    /// <summary>Raised once a choice is made, so the menu can close.</summary>
    [Parameter] public EventCallback Done { get; set; }

    private async Task PickAsync(Guid? hostId)
    {
        await HostsService.SelectHostAsync(hostId);

        await Done.InvokeAsync();
    }
}
