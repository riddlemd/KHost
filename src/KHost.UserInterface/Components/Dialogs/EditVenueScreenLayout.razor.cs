using System.Globalization;
using System.Text.Json.Nodes;
using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's "Screen layout" section: which row each component sits in, its place
/// along it, how big, and at which moments of the night, over the screen's own page as a preview.
/// The table is generated from <see cref="ScreenComponents"/>. Edits <see cref="EditVenueModel.Layout"/>
/// (and the edge margin); nothing reaches the venue until the dialog saves, but the host may show the
/// draft on the screen meanwhile.</summary>
public partial class EditVenueScreenLayout : IAsyncDisposable
{
    private const string RootClass = "kh-screen-layout";

    internal const string WhenToShowTitle = "When to show";
    internal const string WhenToShowText = "Tick the moments of the night this component is on screen. Hover a letter for what each moment covers.";
    internal const string NoSizeText = "Its text size is set in the Marquee section.";
    internal const string EdgeMarginText = "How far everything along each edge sits in from it, as a percentage of the screen\u2019s shorter side: the marquee and lyric bar move with the components beside them. A TV that crops its picture often crops one edge more than another, so each has its own. Zero is the screen\u2019s own.";

    /// <summary>The screen's edges, in the order their margins are listed.</summary>
    internal static readonly IReadOnlyList<(ScreenEdge Edge, string Key, string Name)> Edges =
        [(ScreenEdge.Top, "top", "Top"), (ScreenEdge.Bottom, "bottom", "Bottom"), (ScreenEdge.Left, "left", "Left"), (ScreenEdge.Right, "right", "Right")];

    /// <summary>The moments in the order of a night, each with the letter its column is headed by.</summary>
    internal static readonly IReadOnlyList<(ScreenMomentInfo Info, string Letter)> MomentColumns =
        [.. ScreenComponents.Moments.Select(m => (m, MomentLetter(m.Moment)))];

    private static readonly IReadOnlyList<(ScreenItemSize Size, string Key, string Label)> Sizes =
    [
        (ScreenItemSize.Small, "S", "Small"),
        (ScreenItemSize.Medium, "M", "Medium"),
        (ScreenItemSize.Large, "L", "Large"),
        (ScreenItemSize.ExtraLarge, "XL", "Extra large"),
    ];

    // What the preview page last got, by message key, so an edit sends only what it changed.
    private readonly Dictionary<string, string> _sent = [];

    private ScreenMoments _moment = ScreenMoments.Singing;
    private ScreenMoments? _sentMoment;
    private ScreenLayout _saved = new();
    private ScreenItem? _picked;

    // As the page measured them; null until it has.
    private int? _wordsPercent;
    private bool _topOverflow;
    private bool _bottomOverflow;

    private ElementReference _frameRef;
    private IJSObjectReference? _module;
    private DotNetObjectReference<EditVenueScreenLayout>? _self;
    private bool _disposed;
    private EditContext? _watched;

    [Parameter, EditorRequired] public EditVenueModel Model { get; set; } = default!;

    /// <summary>The venue being edited, or null for one being added: a draft needs a saved venue,
    /// since the screen shows it only while that venue is selected.</summary>
    [Parameter] public Guid? VenueId { get; set; }

    /// <summary>Whether the screen is showing this draft. The dialog holds it, to take the draft down
    /// however it closes.</summary>
    [Parameter] public bool ShowingDraft { get; set; }

    [Parameter] public EventCallback<bool> ShowingDraftChanged { get; set; }

    /// <summary>Raised after every edit to the layout, so the sections that read it redraw.</summary>
    [Parameter] public EventCallback LayoutChanged { get; set; }

    /// <summary>The dialog's form: an edit in another section (a colour, the marquee's message)
    /// redraws the preview too.</summary>
    [CascadingParameter] public EditContext? EditContext { get; set; }

    [Inject] private IScreenLayoutDraftService Drafts { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;

    /// <summary>Where the preview page is fetched from: the host's own web address, as the screen's
    /// media is. The console window itself is served on Riftway's app:// scheme, which answers every
    /// path it does not know with the console's own page, so a relative address would load the
    /// console inside the frame. Relative only when the address is not known (tests).</summary>
    private string PreviewSrc =>
        Services.GetService<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>()?.CurrentValue.BaseAddress is { Length: > 0 } address
            ? $"{address.TrimEnd('/')}{ScreenPreviewEndpoints.Path}"
            : ScreenPreviewEndpoints.Path;

    private bool IsDirty => !Model.Layout.SameAs(_saved) || !Model.Layout.SameMarginsAs(_saved);

    private string DraftText => !ShowingDraft
        ? "Not on the screen. Changes show here only."
        : IsDirty
            ? "The screen shows this draft while this venue is selected. Save keeps it; Cancel puts the saved layout back."
            : "The screen shows this layout as you edit it, while this venue is selected.";

    private IEnumerable<string> Warnings
    {
        get
        {
            if (_wordsPercent is < 50)
                yield return "Words have under half the screen height";
            if (_topOverflow)
                yield return $"{RowName(ScreenSlot.Top)} is too full to fit";
            if (_bottomOverflow)
                yield return $"{RowName(ScreenSlot.Bottom)} is too full to fit";
        }
    }

    private string? LogoUrl => Model.BrandingImageMediaId is { } id ? MediaImageEndpoints.PathFor(id) : null;

    private double MarginOf(ScreenEdge edge) => edge switch
    {
        ScreenEdge.Top => Model.Layout.MarginTop,
        ScreenEdge.Bottom => Model.Layout.MarginBottom,
        ScreenEdge.Left => Model.Layout.MarginLeft,
        _ => Model.Layout.MarginRight,
    } ?? 0;

    private string MarginValue(ScreenEdge edge) => MarginOf(edge).ToString(CultureInfo.InvariantCulture);

    private string EdgeMarginLabel(ScreenEdge edge) => MarginOf(edge) is > 0 and var margin
        ? $"{margin.ToString("0.0", CultureInfo.InvariantCulture)}%"
        : "Screen\u2019s own";

    /// <summary>What the preview page posts back: a component dropped, a component clicked, or the
    /// words measured after a layout pass.</summary>
    [JSInvokable]
    public Task OnPreviewPostAsync(ScreenPreviewPost post) => InvokeAsync(async () =>
    {
        switch (post.KhostPreview)
        {
            case "moved" when ItemOf(post.Key) is { } item && PlacedRow(post.Row) is { } row && post.Index is { } index:
                MoveTo(Model.Layout, item, row, index, post.GapIndex);
                _picked = item;
                await ChangedAsync();
                break;

            case "picked" when ItemOf(post.Key) is { } item:
                _picked = item;
                break;

            case "metrics":
                _wordsPercent = post.WordsHeight is { } height ? (int)Math.Round(height * 100) : null;
                _topOverflow = post.TopOverflow == true;
                _bottomOverflow = post.BottomOverflow == true;
                break;

            default:
                return;
        }

        StateHasChanged();
    });

    public async ValueTask DisposeAsync()
    {
        _disposed = true;

        if (_watched is not null)
            _watched.OnFieldChanged -= OnFieldChanged;

        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", _frameRef);
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The window went first; nothing is left to stop.
        }

        _self?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>A row's name, as the editor says it.</summary>
    internal static string RowName(ScreenSlot slot) => slot switch
    {
        ScreenSlot.Top => "Top row",
        ScreenSlot.Bottom => "Bottom row",
        _ => "Off",
    };

    /// <summary>The letter a moment's column is headed by: short enough for a tick column, with the
    /// moment's name and what it covers on hover.</summary>
    internal static string MomentLetter(ScreenMoments moment) => moment switch
    {
        ScreenMoments.BetweenSingers => "B",
        ScreenMoments.Singing => "S",
        _ => "?",
    };

    /// <summary>What a tick says: whether the component shows then, what the moment covers, and
    /// what a click would do.</summary>
    internal static string TickText(ScreenMomentInfo moment, bool shown)
        => $"{(shown ? "Shown" : "Hidden")} {char.ToLowerInvariant(moment.Description[0])}{moment.Description[1..]} "
           + $"Click to {(shown ? "hide" : "show")} it then.";

    /// <summary>A component's place as the editor offers it: a row and, for a badge, its side of
    /// the row. A band (marquee, lyric bar) has no side: it stretches between the two.</summary>
    internal readonly record struct ScreenPlace(ScreenSlot Row, ScreenRowSide? Side)
    {
        public static ScreenPlace Off => new(ScreenSlot.Off, null);

        /// <summary>The value the row picker carries: "Top-Left", "Top", "Off".</summary>
        public string Value => Side is { } side ? $"{Row}-{side}" : Row.ToString();

        /// <summary>What the row picker says.</summary>
        public string Name => (Row, Side) switch
        {
            (ScreenSlot.Off, _) => "Off",
            (_, null) => Row.ToString(),
            _ => $"{Row} {Side.ToString()!.ToLowerInvariant()}",
        };

        public static ScreenPlace? Parse(string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            var parts = value.Split('-', 2);
            if (!Enum.TryParse<ScreenSlot>(parts[0], out var row) || !Enum.IsDefined(row)) return null;
            if (parts.Length == 1) return new(row, null);
            return Enum.TryParse<ScreenRowSide>(parts[1], out var side) && Enum.IsDefined(side) && row != ScreenSlot.Off
                ? new(row, side) : null;
        }
    }

    /// <summary>The places a component can be put: each row's two sides for a badge, each row for a
    /// band; and off.</summary>
    internal static IReadOnlyList<ScreenPlace> PlacesFor(ScreenItem item)
    {
        var band = ScreenComponents.Info(item).IsBand;
        var places = new List<ScreenPlace>();
        foreach (var row in ScreenLayouts.AllowedSlots(item))
        {
            if (band) places.Add(new(row, null));
            else
            {
                places.Add(new(row, ScreenRowSide.Left));
                places.Add(new(row, ScreenRowSide.Right));
            }
        }
        places.Add(ScreenPlace.Off);
        return places;
    }

    /// <summary>Where a component is now.</summary>
    internal static ScreenPlace PlaceOf(ScreenLayout layout, ScreenItem item)
    {
        var entry = layout.Find(item);
        if (entry.Slot == ScreenSlot.Off) return ScreenPlace.Off;
        return ScreenComponents.Info(item).IsBand ? new(entry.Slot, null) : new(entry.Slot, layout.SideOf(item));
    }

    /// <summary>Puts a component in a row's side (or a band in a row), next to the middle of the
    /// row, or off; the place it left closes up.</summary>
    internal static void Place(ScreenLayout layout, ScreenItem item, ScreenPlace place)
    {
        var entry = layout.Find(item);
        var band = ScreenComponents.Info(item).IsBand;

        // A band has no side; a badge given only a row goes on its right side.
        if (place.Row != ScreenSlot.Off)
            place = band ? new(place.Row, null) : new(place.Row, place.Side ?? ScreenRowSide.Right);
        if (PlaceOf(layout, item) == place) return;

        // Both rows' sides read before anything moves: the component joining a row would otherwise
        // shift where that row splits.
        var from = entry.Slot;
        var target = place.Row != ScreenSlot.Off ? ScreenLayouts.Groups(layout, place.Row) : default;
        if (from != ScreenSlot.Off && from != place.Row)
        {
            var (left, bands, right) = ScreenLayouts.Groups(layout, from);
            left.Remove(item); bands.Remove(item); right.Remove(item);
            ScreenLayouts.Arrange(layout, from, left, bands, right);
        }

        entry.Slot = place.Row;
        entry.Order = 0;
        if (place.Row != ScreenSlot.Off)
        {
            var (left, bands, right) = target;
            left.Remove(item); bands.Remove(item); right.Remove(item);
            if (band) bands.Add(item);
            else if (place.Side == ScreenRowSide.Left) left.Add(item);
            else right.Insert(0, item);
            ScreenLayouts.Arrange(layout, place.Row, left, bands, right);
        }

        // Placing a component that showed nowhere: show it whenever it has something to show.
        if (place.Row != ScreenSlot.Off && entry.Moments == ScreenMoments.None)
            entry.Moments = ScreenLayouts.ApplicableMoments(item);
    }

    /// <summary>Puts a component in a row (a badge on its right side), or off.</summary>
    internal static void SetRow(ScreenLayout layout, ScreenItem item, ScreenSlot slot)
        => Place(layout, item, slot == ScreenSlot.Off ? ScreenPlace.Off : new(slot, null));

    /// <summary>The group a placed component moves within: its side's badges, or the row's bands.</summary>
    private static List<ScreenItem> GroupOf((List<ScreenItem> Left, List<ScreenItem> Bands, List<ScreenItem> Right) groups, ScreenItem item)
        => groups.Left.Contains(item) ? groups.Left : groups.Bands.Contains(item) ? groups.Bands : groups.Right;

    /// <summary>Moves a component one place along its side of its row (a band, up or down its row's
    /// stack); never across to the other side.</summary>
    internal static void Nudge(ScreenLayout layout, ScreenItem item, int step)
    {
        var row = layout.Find(item).Slot;
        if (row == ScreenSlot.Off) return;

        var groups = ScreenLayouts.Groups(layout, row);
        var group = GroupOf(groups, item);
        var from = group.IndexOf(item);
        var to = from + step;
        if (to < 0 || to >= group.Count) return;

        (group[from], group[to]) = (group[to], group[from]);
        ScreenLayouts.Arrange(layout, row, groups.Left, groups.Bands, groups.Right);
    }

    /// <summary>Puts a component at <paramref name="index"/> among <paramref name="row"/>'s components,
    /// as a drop on the preview asks; <paramref name="gapIndex"/>, when the page says how many sit
    /// left of the split once it is there, decides its side. The row is then put in the editor's
    /// order.</summary>
    internal static void MoveTo(ScreenLayout layout, ScreenItem item, ScreenSlot row, int index, int? gapIndex = null)
    {
        var entry = layout.Find(item);
        var from = entry.Slot;

        if (from != ScreenSlot.Off && from != row)
        {
            var (left, bands, right) = ScreenLayouts.Groups(layout, from);
            left.Remove(item); bands.Remove(item); right.Remove(item);
            ScreenLayouts.Arrange(layout, from, left, bands, right);
        }

        var others = layout.Row(row).Where(e => e.Item != item).Select(e => e.Item).ToList();
        var leftCount = ScreenLayouts.Groups(layout, row).Left.Count(i => i != item);
        index = Math.Clamp(index, 0, others.Count);
        others.Insert(index, item);

        entry.Slot = row;
        for (var i = 0; i < others.Count; i++) layout.Find(others[i]).Order = i;

        // Left of the split if the page says so, else if dropped among the left side (right at the
        // split, it joins the right side's inner end).
        var split = gapIndex ?? (index < leftCount ? leftCount + 1 : leftCount);
        if (row == ScreenSlot.Top) layout.TopGap = Math.Clamp(split, 0, others.Count);
        else layout.BottomGap = Math.Clamp(split, 0, others.Count);

        ScreenLayouts.Tidy(layout);

        if (entry.Moments == ScreenMoments.None)
            entry.Moments = ScreenLayouts.ApplicableMoments(item);
    }

    protected override void OnInitialized()
    {
        // Every component listed, each row as the editor shows it (left side, bands, right side):
        // the moves below lean on both.
        Model.Layout = ScreenLayouts.Normalise(Model.Layout);
        ScreenLayouts.Tidy(Model.Layout);
        _saved = Model.Layout.Copy();
    }

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(EditContext, _watched)) return;

        if (_watched is not null) _watched.OnFieldChanged -= OnFieldChanged;
        _watched = EditContext;
        if (_watched is not null) _watched.OnFieldChanged += OnFieldChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        try
        {
            if (firstRender)
            {
                var module = await JS.InvokeAsync<IJSObjectReference>("import", "/js/screen-preview.js");
                if (module is null) return;

                // Closed while the script loaded: DisposeAsync found nothing to detach, so hooking
                // the frame up now would leave this closed section listening to it.
                if (_disposed)
                {
                    await module.DisposeAsync();
                    return;
                }

                _module = module;

                _self = DotNetObjectReference.Create(this);
                await _module.InvokeVoidAsync("attach", _frameRef, _self, nameof(OnPreviewPostAsync));
                await _module.InvokeVoidAsync("post", _frameRef, new JsonObject { ["khostPreview"] = "editable", ["on"] = true });
            }

            await SyncPreviewAsync();
        }
        catch (JSDisconnectedException)
        {
            // Closed before the preview could be drawn.
        }
    }

    /// <summary>Sends the preview what changed since it was last sent, and the moment to show.</summary>
    private async Task SyncPreviewAsync()
    {
        if (_module is null || _disposed) return;

        var changed = new JsonArray();
        foreach (var message in ScreenPreviewMessages.Build(Model, LogoUrl))
        {
            var key = ScreenPreviewMessages.KeyOf(message);
            var json = message.ToJsonString();
            if (_sent.TryGetValue(key, out var last) && last == json) continue;

            _sent[key] = json;
            changed.Add(message);
        }

        if (changed.Count > 0)
            await _module.InvokeVoidAsync("post", _frameRef, new JsonObject { ["khostPreview"] = "messages", ["messages"] = changed });

        if (_sentMoment != _moment)
        {
            _sentMoment = _moment;
            await _module.InvokeVoidAsync("post", _frameRef,
                new JsonObject { ["khostPreview"] = "moment", ["moment"] = ScreenPreviewMessages.MomentKey(_moment) });
        }
    }

    private void OnFieldChanged(object? sender, FieldChangedEventArgs e) => _ = InvokeAsync(async () =>
    {
        try
        {
            await SyncPreviewAsync();
        }
        catch (JSDisconnectedException)
        {
            // Closed meanwhile; nothing to redraw.
        }
    });

    /// <summary>The table's lines: each row's heading, then its components left to right (left side,
    /// bands, right side); then the components that are off. Each component's place and count are
    /// within its group, which is what its arrows move it along.</summary>
    private IEnumerable<TableLine> TableLines()
    {
        foreach (var row in ScreenLayouts.Rows)
        {
            yield return new TableLine(row, null, 0, 0, IsHeading: true);

            var (left, bands, right) = ScreenLayouts.Groups(Model.Layout, row);
            foreach (var group in new[] { left, bands, right })
                for (var place = 0; place < group.Count; place++)
                    yield return new TableLine(row, group[place], place, group.Count, IsHeading: false);
        }

        var off = ScreenComponents.All.Where(c => Entry(c.Item).Slot == ScreenSlot.Off).ToList();
        if (off.Count == 0) yield break;

        yield return new TableLine(ScreenSlot.Off, null, 0, 0, IsHeading: true);
        foreach (var info in off)
            yield return new TableLine(ScreenSlot.Off, info.Item, 0, 0, IsHeading: false);
    }

    private ScreenLayoutItem Entry(ScreenItem item) => Model.Layout.Find(item);

    private static ScreenItem? ItemOf(string? key) => key is null ? null : ScreenComponents.FromKey(key)?.Item;

    private static ScreenSlot? PlacedRow(string? word)
        => ScreenPreviewMessages.RowFromWord(word) is { } slot && slot != ScreenSlot.Off ? slot : null;

    private void ShowMoment(ScreenMoments moment) => _moment = moment;

    private async Task SetPlaceAsync(ScreenItem item, object? value)
    {
        if (ScreenPlace.Parse(value?.ToString()) is not { } place) return;

        _picked = item;
        Place(Model.Layout, item, place);
        await ChangedAsync();
    }

    private async Task NudgeAsync(ScreenItem item, int step)
    {
        _picked = item;
        Nudge(Model.Layout, item, step);
        await ChangedAsync();
    }

    private async Task SetSizeAsync(ScreenItem item, ScreenItemSize size)
    {
        _picked = item;
        Entry(item).Size = size;
        await ChangedAsync();
    }

    private async Task SetMomentAsync(ScreenItem item, ScreenMoments moment, bool shown)
    {
        var entry = Entry(item);
        entry.Moments = shown ? entry.Moments | moment : entry.Moments & ~moment;
        _picked = item;

        // Ticking a moment on shows it, so the host sees what the tick did.
        if (shown) _moment = moment;

        await ChangedAsync();
    }

    private async Task SetEdgeMarginAsync(ScreenEdge edge, ChangeEventArgs e)
    {
        if (!double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var typed))
            return;

        var margin = Math.Clamp(Math.Round(typed, 1), 0, ScreenLayouts.MaxEdgeMargin);
        switch (edge)
        {
            case ScreenEdge.Top: Model.Layout.MarginTop = margin; break;
            case ScreenEdge.Bottom: Model.Layout.MarginBottom = margin; break;
            case ScreenEdge.Left: Model.Layout.MarginLeft = margin; break;
            default: Model.Layout.MarginRight = margin; break;
        }

        // Through the preview and, while it is on, the draft on the real screen.
        await ChangedAsync();
    }

    private async Task ApplyTemplateAsync(ScreenLayoutTemplate template)
    {
        // A copy: the venue gets its own layout, and an edit never reaches the template. The margins
        // stay the venue's: they answer its TV, not the template.
        var margins = Model.Layout;
        Model.Layout = template.Layout.Copy();
        Model.Layout.MarginTop = margins.MarginTop;
        Model.Layout.MarginBottom = margins.MarginBottom;
        Model.Layout.MarginLeft = margins.MarginLeft;
        Model.Layout.MarginRight = margins.MarginRight;
        ScreenLayouts.Tidy(Model.Layout);
        _picked = null;
        await ChangedAsync();
    }

    private async Task ToggleDraftAsync(ChangeEventArgs e)
    {
        var on = e.Value is true || (e.Value is string text && bool.TryParse(text, out var parsed) && parsed);
        if (VenueId is not { } venueId) return;

        if (on)
            await Drafts.ShowAsync(venueId, Model.Layout.Copy());
        else
            await Drafts.ClearAsync();

        ShowingDraft = on;
        await ShowingDraftChanged.InvokeAsync(on);
    }

    private async Task ChangedAsync()
    {
        // A snapshot, so what was sent never moves with the next edit.
        if (ShowingDraft && VenueId is { } venueId)
            await Drafts.ShowAsync(venueId, Model.Layout.Copy());

        await LayoutChanged.InvokeAsync();
    }

    /// <summary>A screen edge, for its margin.</summary>
    internal enum ScreenEdge { Top, Bottom, Left, Right }

    /// <summary>One line of the table: a row's heading, or a component (<paramref name="Item"/>) at
    /// <paramref name="Place"/> of <paramref name="Count"/> along its side of the row.</summary>
    private readonly record struct TableLine(ScreenSlot Row, ScreenItem? Item, int Place, int Count, bool IsHeading);

    /// <summary>One post from the preview page, as screen-preview.js relays it.</summary>
    public sealed class ScreenPreviewPost
    {
        /// <summary>What happened: moved, picked or metrics.</summary>
        public string? KhostPreview { get; init; }

        /// <summary>The component's key (moved, picked).</summary>
        public string? Key { get; init; }

        /// <summary>The row it landed in (moved): top or bottom.</summary>
        public string? Row { get; init; }

        /// <summary>Where among the row's components it landed (moved).</summary>
        public int? Index { get; init; }

        /// <summary>How many of the row's components sit on its left side after the move, when the
        /// page says (moved).</summary>
        public int? GapIndex { get; init; }

        /// <summary>The words' share of the page's height, 0 to 1 (metrics).</summary>
        public double? WordsHeight { get; init; }

        /// <summary>Whether the top row's components are wider than the screen (metrics).</summary>
        public bool? TopOverflow { get; init; }

        /// <summary>Whether the bottom row's components are wider than the screen (metrics).</summary>
        public bool? BottomOverflow { get; init; }
    }
}
