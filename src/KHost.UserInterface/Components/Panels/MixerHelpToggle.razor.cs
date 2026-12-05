using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;
using KHost.Domain.Services.MixerHelp;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>Opens mixer help from the Now Playing header, beside the colour-blind toggle (Beta).</summary>
/// <remarks>Shown while App Settings → Beta → Mixer help is on; greyed out unless a singer's song is
/// loaded, since break music and ads have no moves.</remarks>
public partial class MixerHelpToggle : IDisposable
{
    [Inject] private IMixerHelp MixerHelp { get; set; } = default!;
    [Inject] private IPlaybackService Playback { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();
    private bool _shown;
    private bool _singing;
    private MixerAdvice? _advice;

    protected override void OnInitialized()
    {
        _subscriptions.Add(Broker.Subscribe<MixerHelpChanged>(_ => InvokeAsync(StateHasChanged)));
        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(_ => InvokeAsync(StateHasChanged)));
    }

    protected override void OnParametersSet() => Refresh();

    // Read on every render: the panel redraws for the song's own changes too.
    protected override bool ShouldRender()
    {
        Refresh();
        return true;
    }

    private void Refresh()
    {
        _shown = MixerHelp.Enabled;
        _singing = _shown && !Playback.IsPlayingAd
                   && Playback.CurrentPerformance is not null && Playback.CurrentMedia is not null;
        _advice = _singing ? MixerHelp.AdviceFor(Playback.CurrentMedia!.Id) : null;
    }

    private Task OpenAsync()
    {
        if (Playback.CurrentPerformance is not { } performance || Playback.CurrentMedia is not { } media)
            return Task.CompletedTask;

        return DialogService.ShowMixerHelpAsync(
            media.Id, performance.Id, media.Title, media.Artist, Playback.CurrentSingerName ?? "");
    }

    public void Dispose() => _subscriptions.Dispose();
}
