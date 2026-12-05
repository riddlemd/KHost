using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Common.Chronography;
using KHost.Domain.Services.ShortMode;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>Edit Performance's Short version block (Beta: short mode): the turn's switch, and the
/// song's edits with theirs.</summary>
/// <remarks>The turn's switch is saved with the dialog. The edits' switches belong to the song and
/// are saved as they are flipped, since they are not this turn's to keep or throw away. Shown only
/// with Beta → Short mode on, for a song whose timing has bars.</remarks>
public partial class ShortVersionEditor : ComponentBase, IDisposable
{
    [Inject] private IShortModePlans Plans { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;

    [Parameter] public Media? Media { get; set; }

    /// <summary>Whether this turn plays the short version.</summary>
    [Parameter] public bool Short { get; set; }

    [Parameter] public EventCallback<bool> ShortChanged { get; set; }

    [Parameter] public bool Disabled { get; set; }

    private bool _offered;
    private ShortPlan? _plan;
    private IDisposable? _subscription;

    protected override async Task OnInitializedAsync()
    {
        _subscription = Broker.Subscribe<ShortPlansChanged>(changed =>
        {
            if (changed.MediaId != Media?.Id) return;
            _ = InvokeAsync(() => { _plan = Plans.Read(changed.MediaId); StateHasChanged(); });
        });

        if (Media is null || !Plans.Enabled) return;

        _offered = await Plans.IsOfferedAsync(Media);
        if (!_offered) return;

        _plan = Plans.Read(Media.Id);

        // Already marked Short but never worked out (a cache cleared, a rules change): start now.
        if (Short && _plan is null) Plans.Request(Media);
    }

    private async Task ToggleAsync(ChangeEventArgs e)
    {
        Short = e.Value is true;
        await ShortChanged.InvokeAsync(Short);

        if (Short && Media is not null && Plans.Read(Media.Id) is null)
            Plans.Request(Media);
    }

    private async Task SetIntroAsync(ChangeEventArgs e)
        => _plan = await Plans.SetIntroAsync(Media!.Id, e.Value is true) ?? _plan;

    private async Task SetCutAsync(int index, ChangeEventArgs e)
        => _plan = await Plans.SetCutAsync(Media!.Id, index, e.Value is true) ?? _plan;

    private async Task ResetAsync()
        => _plan = await Plans.ResetAsync(Media!.Id) ?? _plan;

    private static bool AllOn(ShortPlan plan) => plan.Intro is not { On: false } && plan.Cuts.All(cut => cut.On);

    private static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToShortMinutesAndSeconds();

    public void Dispose()
    {
        _subscription?.Dispose();
        GC.SuppressFinalize(this);
    }
}
