using System.Globalization;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;
using KHost.Domain.Services.MixerHelp;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>Mixer help (Beta): the music channel's gain, low, mid and high moves for the song on now,
/// drawn as a channel strip's knobs. Shows "Measuring…" until the song is measured, and closes when
/// the next singer's song starts.</summary>
public partial class MixerHelpDialog : IDisposable
{
    private const string _rootClassName = "kh-mixer-help";

    [Inject] private IMixerHelp MixerHelp { get; set; } = default!;
    [Inject] private IPlaybackService Playback { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private ILogger<MixerHelpDialog> Logger { get; set; } = default!;

    [Parameter] public Guid MediaId { get; set; }
    [Parameter] public Guid PerformanceId { get; set; }
    [Parameter] public string SongTitle { get; set; } = "";
    [Parameter] public string Artist { get; set; } = "";
    [Parameter] public string Singer { get; set; } = "";

    private readonly SubscriptionSet _subscriptions = new();
    private MixerAdvice? _advice;
    private MixerHelpStatus _status;
    private bool _closing;

    private const double Centre = 32, Ring = 26, PointerLength = 17;

    private static readonly (string X1, string Y1, string X2, string Y2)[] Ticks =
        [.. new[] { -135.0, 0, 135 }.Select(angle => (At(angle, 30).X, At(angle, 30).Y, At(angle, 34).X, At(angle, 34).Y))];

    protected override void OnInitialized()
    {
        Refresh();

        _subscriptions.Add(Broker.Subscribe<MixerHelpChanged>(_ => InvokeAsync(() =>
        {
            Refresh();
            StateHasChanged();
        }).LogFailures(Logger)));

        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(_ => InvokeAsync(CloseIfAnotherSongAsync).LogFailures(Logger)));
    }

    /// <summary>The footer: the figures only, and none until the song is measured. The dialog is closed
    /// by the header's ×, Esc or a click outside, so there is no Close button.</summary>
    private RenderFragment? Figures => _advice is { } advice
        ? builder =>
        {
            builder.OpenElement(0, "span");
            builder.AddAttribute(1, "class", $"{_rootClassName}__foot");
            builder.AddContent(2, MixerHelpView.Footer(advice));
            builder.CloseElement();
        }
        : null;

    private void Refresh()
    {
        _status = MixerHelp.StatusOf(MediaId);
        _advice = MixerHelp.AdviceFor(MediaId);
    }

    /// <summary>Another singer's song has started: this one's moves no longer apply.</summary>
    private async Task CloseIfAnotherSongAsync()
    {
        if (_closing || Playback.IsPlayingAd || Playback.CurrentPerformance is not { } now || now.Id == PerformanceId)
            return;

        _closing = true;
        await CloseAsync();
    }

    private static string Arc(MixerKnob knob)
    {
        var end = At(knob.Angle, Ring);
        var sweep = knob.Move > 0 ? 1 : 0;

        return FormattableString.Invariant($"M{Centre} {Centre - Ring} A{Ring} {Ring} 0 0 {sweep} {end.X} {end.Y}");
    }

    private static string PointerX(MixerKnob knob) => At(knob.Angle, PointerLength).X;
    private static string PointerY(MixerKnob knob) => At(knob.Angle, PointerLength).Y;

    /// <summary>A point <paramref name="radius"/> from the centre, <paramref name="degrees"/> clockwise from straight up.</summary>
    private static (string X, string Y) At(double degrees, double radius)
    {
        var radians = degrees * Math.PI / 180;

        return ((Centre + radius * Math.Sin(radians)).ToString("0.##", CultureInfo.InvariantCulture),
                (Centre - radius * Math.Cos(radians)).ToString("0.##", CultureInfo.InvariantCulture));
    }

    public void Dispose() => _subscriptions.Dispose();

    public record DialogRequest(Guid MediaId, Guid PerformanceId, string SongTitle, string Artist, string Singer, Action? OnClose)
        : BaseDialogRequest(OnClose);
}
