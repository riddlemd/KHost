using KHost.Abstractions.Messaging;
using KHost.UserInterface.Messaging;
using Microsoft.AspNetCore.Components;
using KHost.UserInterface.Services;

namespace KHost.UserInterface.Components;

/// <summary>The setup wizard's theme menu: the current theme, and the settings menu's list of them.</summary>
public partial class ThemeSelector : IDisposable
{
    [Inject] private IThemeService ThemeService { get; set; } = default!;

    [Inject] private IMessageBroker Broker { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    protected override void OnInitialized()
    {
        _subscriptions.Add(Broker.Subscribe<ThemeChanged>(_ => OnStateChanged(null, EventArgs.Empty)));
        _subscriptions.Add(Broker.Subscribe<ThemesChanged>(_ => OnStateChanged(null, EventArgs.Empty)));
    }

    private void OnStateChanged(object? sender, EventArgs e)
        => _ = InvokeAsync(StateHasChanged);

    public void Dispose() => _subscriptions.Dispose();
}
