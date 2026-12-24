using KHost.Abstractions.Messaging;
using KHost.Domain.Services.NightLog;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>Tonight's songs sung and singers, from the night log, as a strip that opens it.</summary>
/// <remarks>Re-read on every <see cref="NightLogChanged"/>; a burst of events while a read runs is
/// one more read, not one each.</remarks>
public partial class NightLogStrip : IDisposable
{
    [Inject] private INightLog NightLog { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private ILogger<NightLogStrip> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();
    private NightLogTotals _totals = NightLogTotals.From([]);
    private bool _reading;
    private bool _readAgain;

    private string Label => $"Night Log: {_totals.SongsSung} sung tonight, {_totals.Singers} {(_totals.Singers == 1 ? "singer" : "singers")}";

    protected override async Task OnInitializedAsync()
    {
        _subscriptions.Add(Broker.Subscribe<NightLogChanged>(_ => InvokeAsync(ReadAsync).LogFailures(Logger)));

        await ReadAsync();
    }

    private async Task ReadAsync()
    {
        if (_reading)
        {
            _readAgain = true;
            return;
        }

        _reading = true;
        try
        {
            do
            {
                _readAgain = false;
                _totals = NightLogTotals.From(await NightLog.ReadTonightAsync());
            }
            while (_readAgain);
        }
        finally
        {
            _reading = false;
        }

        StateHasChanged();
    }

    private Task OpenAsync() => DialogService.ShowNightLogAsync();

    public void Dispose()
    {
        _subscriptions.Dispose();
        GC.SuppressFinalize(this);
    }
}
