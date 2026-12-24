using System.Globalization;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Services;
using KHost.Common.Monetary;
using KHost.DataAccess.Models;
using KHost.Domain.Services;
using KHost.Domain.Services.NightLog;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>Tonight so far: every night log event in time order, with the night's totals on top,
/// filtered by kind, singer and text. Follows the night live.</summary>
/// <remarks>Shows tonight only and offers no export: past nights and the CSV are kept for a later
/// paid tier (<see cref="AllowExport"/>). Every night is still saved.</remarks>
public partial class NightLogDialog : IDisposable
{
    private const string _rootClassName = "kh-night-log-dialog";

    /// <summary>The kinds shown, in chip order.</summary>
    internal static readonly NightLogCategory[] Categories = Enum.GetValues<NightLogCategory>();

    /// <summary>Off until the paid tier: the Export CSV button is not drawn.</summary>
    [Parameter] public bool AllowExport { get; set; }

    [Inject] private INightLog NightLog { get; set; } = default!;
    [Inject] private IPlaybackService Playback { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private TimeProvider Time { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private ILogger<NightLogDialog> Logger { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    // Break music and ads make the list long, so they start hidden.
    private readonly HashSet<NightLogCategory> _shown = [.. Categories.Where(c => c != NightLogCategory.BreakMusicAndAds)];

    private IReadOnlyList<NightEvent> _events = [];
    private NightLogTotals _totals = NightLogTotals.From([]);
    private IReadOnlyList<int> _slots = [];
    private List<(Guid Id, string Name)> _singers = [];
    private string _search = "";
    private Guid? _singer;

    private DateTime Now => Time.GetUtcNow().UtcDateTime;

    private string TipsText => _totals.TipsInCents.CentsToCurrencyString();

    /// <summary>The singer picked in the filter, as the select's text value ("" for everyone).</summary>
    private string SingerFilter
    {
        get => _singer?.ToString() ?? "";
        set => _singer = Guid.TryParse(value, out var id) ? id : null;
    }

    protected override async Task OnInitializedAsync()
    {
        _subscriptions.Add(Broker.Subscribe<NightLogChanged>(_ => Reload()));
        _subscriptions.Add(Broker.Subscribe<PlaybackChanged>(_ => InvokeAsync(StateHasChanged).LogFailures(Logger)));

        await LoadAsync();
    }

    private void Reload() => InvokeAsync(async () =>
    {
        await LoadAsync();
        StateHasChanged();
    }).LogFailures(Logger);

    private async Task LoadAsync()
    {
        _events = await NightLog.ReadTonightAsync();
        _totals = NightLogTotals.From(_events);
        _slots = _totals.StartedAt is { } started ? NightLogTotals.SongsPerSlot(_events, started, Now) : [];

        // Each singer once, under the name they last had tonight.
        _singers = [.. _events
            .Where(e => e.SingerId is not null && !string.IsNullOrWhiteSpace(e.SingerName))
            .GroupBy(e => e.SingerId!.Value)
            .Select(g => (g.Key, g.Last().SingerName!))
            .OrderBy(s => s.Item2, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The events the chips, singer and search let through, newest first.</summary>
    internal List<NightEvent> Shown()
        => [.. _events.OrderByDescending(e => e.OccurredAt).Where(e => _shown.Contains(NightLogText.CategoryOf(e.Kind))
                && (_singer is null || e.SingerId == _singer)
                && Matches(e))];

    private bool Matches(NightEvent e)
    {
        if (string.IsNullOrWhiteSpace(_search)) return true;

        var line = NightLogText.Describe(e);
        var text = $"{e.SingerName} {line.Text} {line.Detail}";

        return text.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase);
    }

    private int CountOf(NightLogCategory category) => _events.Count(e => NightLogText.CategoryOf(e.Kind) == category);

    private void Toggle(NightLogCategory category)
    {
        if (!_shown.Remove(category))
            _shown.Add(category);
    }

    private void Search(ChangeEventArgs args) => _search = args.Value?.ToString() ?? "";

    /// <summary>The song on the mic now, which the log writes only once it ends.</summary>
    private (DateTime StartedAt, string? Singer, string Song)? NowSinging
    {
        get
        {
            if (Playback.CurrentPerformance is null || Playback.CurrentMedia is not { } media
                || Playback.State is not (PlaybackState.Playing or PlaybackState.Paused))
                return null;

            if (_singer is not null && Playback.CurrentPerformance.SingerId != _singer) return null;
            if (!_shown.Contains(NightLogCategory.Songs)) return null;

            var song = NightLogText.Song(new NightEvent { SongTitle = media.Title, SongArtist = media.Artist });

            return (Now - Playback.Position, Playback.CurrentSingerName, song);
        }
    }

    private DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Time.LocalTimeZone);

    private string Clock(DateTime utc) => Local(utc).ToString("t", CultureInfo.CurrentCulture);

    private string SlotTitle(int index)
    {
        if (_totals.StartedAt is not { } started) return "";

        var from = started + NightLogTotals.Slot * index;
        var count = _slots[index];

        return $"{Clock(from)}: {count} {(count == 1 ? "song" : "songs")}";
    }

    private static string Svg(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Saves tonight's whole log (whatever the filters show) as a CSV file.</summary>
    private async Task ExportCsvAsync()
    {
        if (!AllowExport) return;

        var events = await NightLog.ReadTonightAsync();
        var started = _totals.StartedAt ?? Now;

        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", "/js/night-log.js");
        await module.InvokeVoidAsync("downloadText",
            NightLogCsv.FileName(Local(started)), NightLogCsv.Build(events, Time.LocalTimeZone), "text/csv");
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        GC.SuppressFinalize(this);
    }

    public record DialogRequest(Action? OnClose) : BaseDialogRequest(OnClose);
}
