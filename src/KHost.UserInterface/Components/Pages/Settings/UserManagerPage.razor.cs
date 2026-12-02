using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using KHost.DataAccess.Repositories;

namespace KHost.UserInterface.Components.Pages.Settings;

public partial class UserManagerPage : IDisposable
{
    [Inject] private IUsersService UsersService { get; set; } = default!;
    [Inject] private ITipsRepository TipsRepository { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private IVenuesService VenuesService { get; set; } = default!;
    [Inject] private IAppSettingsService AppSettingsService { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private ILogger<UserManagerPage> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    private PagedSearch<KHostUser> _search = default!;
    private Dictionary<Guid, int> _tipTotals = [];

    protected override async Task OnInitializedAsync()
    {
        _subscriptions.Add(Broker.Subscribe<UsersChanged>(_ => OnStateChanged()));
        _subscriptions.Add(Broker.Subscribe<TipsChanged>(_ => OnStateChanged()));

        _search = new PagedSearch<KHostUser>(UsersService.SearchAsync)
        {
            Size = AppSettingsService.Current.UsersPageSize,
            OnSearched = RefreshTipTotalsAsync,
        };

        await _search.SearchAsync();
    }

    private async Task RefreshTipTotalsAsync(PaginatedResult<KHostUser> result)
    {
        // One query for the page: a query per row ran on every search, sort, page and tip.
        _tipTotals = new Dictionary<Guid, int>(
            await TipsRepository.GetTotalsInCentsByUserIdsAsync(result.Items.Select(user => user.Id)));
    }

    private async Task OpenAddDialogAsync()
    {
        await DialogService.RequestEditAsync(new KHostUser { Name = "" }, async user => await SaveAsync(user));
    }

    // Re-read rather than the row: a save replaces group memberships with what the dialog holds,
    // so it must open on the stored groups, not on whatever the page last searched.
    private async Task OpenEditDialogAsync(KHostUser user)
    {
        if (await UsersService.ReadAsync(user.Id) is not { } fresh) return;
        await DialogService.RequestEditAsync(fresh, async updated => await SaveAsync(updated));
    }

    private async Task OpenPerformanceHistoryAsync(KHostUser user)
    {
        await DialogService.ShowSingerPerformanceHistoryAsync(user.Id);
    }

    private async Task SaveAsync(KHostUser? user)
    {
        if (user is null)
            return;

        // A name already in use throws KHostException, left to reach the dialog: it says so and
        // stays open, so the host corrects the name without losing the rest of the edit.
        var existing = await UsersService.ReadAsync(user.Id);
        if (existing is null)
            await UsersService.CreateAsync(user);
        else
            await UsersService.UpdateAsync(user);
    }

    // Unconditional: a destructive action must not hinge on which venue is selected.
    private async Task StartDeleteAsync(KHostUser user)
    {
        await DialogService.ShowConfirmationAsync(
            $"Are you sure you want to delete {DialogMarkup.Emphasis(user.Name)}?",
            async () => await UsersService.DeleteAsync(user.Id),
            "Delete User",
            "Delete"
        );
    }

    private void OnStateChanged()
        => InvokeAsync(async () =>
        {
            await _search.ReloadClampedAsync();
            StateHasChanged();
        }).LogFailures(Logger);

    public void Dispose() => _subscriptions.Dispose();
}
