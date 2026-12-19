using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Domain.Services.Playback;
using KHost.UserInterface.Services;
using KHost.Common.Media;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

public partial class BreakMusicBar : IDisposable
{
    [Inject] private IBreakMusicService BreakMusic { get; set; } = default!;
    [Inject] private IAdService Ads { get; set; } = default!;
    [Inject] private IPlaybackService Playback { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    protected override void OnInitialized()
    {
        _subscriptions.Add(Broker.Subscribe<BreakMusicChanged>(_ => OnStateChanged()));
        _subscriptions.Add(Broker.Subscribe<AdsChanged>(_ => OnStateChanged()));

        // The ad button greys out while a song is loaded and comes back in the gap.
        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(_ => OnStateChanged()));
    }

    private bool SongIsLoaded => Playback.CurrentPerformance is not null;

    public void Dispose()
    {
        _subscriptions.Dispose();

        GC.SuppressFinalize(this);
    }

    private void OnStateChanged()
        => _ = InvokeAsync(StateHasChanged);

    // Only reached when the provider names no track. A provider driving another app never does,
    // so Playing has to be spelled out here or the bar reports "off" over audible music.
    private string DescribeState() => BreakMusic.State switch
    {
        BreakMusicState.Playing => $"Playing on {BreakMusic.ActiveProvider?.DisplayName ?? "break music"}",
        BreakMusicState.Paused => "Break music paused",
        BreakMusicState.Suspended => "Break music waiting",
        _ => "Break music off",
    };

    private async Task PlayAsync()
    {
        try
        {
            // Resume rather than restart when it was paused, or the host loses their place in the
            // playlist every time they take the room down for an announcement.
            if (BreakMusic.State == BreakMusicState.Paused)
            {
                await BreakMusic.ResumeAsync();

                // Resume reports nothing, so the refusal is read off the state it did not reach.
                if (BreakMusic.State != BreakMusicState.Playing)
                    WarnItDidNotStart(reason: null);

                return;
            }

            if (!await BreakMusic.StartAsync())
                WarnItDidNotStart(reason: null);
        }
        catch (KHostException ex)
        {
            // The one way a provider can tell the host why, same channel every other extension
            // point reports a failure through; a plugin stuck logging it locally otherwise reads
            // as the library provider's own playlist/screen advice, which may not even apply.
            WarnItDidNotStart(ex.WhatHappened);
        }
    }

    /// <summary>A loaded song or an ad with its own sound are the only causes this can name without
    /// the provider's own reason; the rest look identical here.</summary>
    /// <remarks>A provider's reason means the provider was asked, so nothing had taken the room.</remarks>
    private void WarnItDidNotStart(string? reason)
    {
        var message = Playback.CurrentPerformance is not null
            ? "Break music did not start: a song is loaded. It comes back on its own after the song."
            : reason is not null
                ? $"Break music did not start: {reason}"
            : AdHoldsTheRoom
                ? "Break music did not start: an ad is playing."
                : ReferenceEquals(BreakMusic.ActiveProvider, BreakMusic.LibraryProvider)
                    ? "Break music did not start: check this venue has a playlist and a screen is connected."
                    : $"Break music did not start ({BreakMusic.ActiveProvider?.DisplayName ?? "no provider"}).";

        Flash.Show(message, FlashType.Warning);
    }

    /// <summary>Only an ad the room hears refuses the bed: a sound with no picture, a video, or a
    /// still whose voiceover suspended the bed that was playing. A silent still leaves the bed be,
    /// so a refusal under it has its own cause.</summary>
    /// <remarks>A voiceover over a still that started with the bed already off can't be told from
    /// a silent still here.</remarks>
    private bool AdHoldsTheRoom => Playback.IsPlayingAd
        && (BreakMusic.State == BreakMusicState.Suspended
            || Playback.CurrentMedia is not { } visual
            || !MediaFormats.IsImage(visual.Format));

    private Task PauseAsync() => BreakMusic.PauseAsync();

    private async Task SkipAsync()
    {
        var before = BreakMusic.CurrentTrack;

        await BreakMusic.SkipAsync();

        // Skipping is refused over a singer too, and silently doing nothing reads as a dead button.
        // An ad with sound takes the room the same way; a silent one leaves the bed playing, and a
        // skip under it works.
        if (!ReferenceEquals(before, BreakMusic.CurrentTrack)) return;

        if (Playback.CurrentPerformance is not null)
            Flash.Show("Break music did not skip: a song is loaded.", FlashType.Warning);
        else if (Playback.IsPlayingAd && BreakMusic.State != BreakMusicState.Playing)
            Flash.Show("Break music did not skip: an ad is playing.", FlashType.Warning);
    }

    private async Task PlayAdAsync()
    {
        try
        {
            if (await Ads.PlayNowAsync())
                return;
        }
        catch (KHostException ex)
        {
            // Uncaught, the error boundary takes the whole console down for one bad ad file.
            await DialogService.ShowErrorAsync(ex, title: "Couldn't play this ad");
            return;
        }

        // The service reports only that nothing played, so the causes are told apart here, in the
        // order the service checks them.
        Flash.Show(
            SongIsLoaded
                ? "No ad played: a song is loaded. Ads wait for the gap after it."
                : Playback is ISongLoading { SongIsLoading: true }
                    ? "No ad played: a song is loading. Ads wait for the gap after it."
                    : !await Playback.HasConnectedScreenAsync()
                        ? "No ad played: no screen is connected."
                        : "No ad played: nothing in this venue's ad playlist could play.",
            FlashType.Warning);
    }
}
