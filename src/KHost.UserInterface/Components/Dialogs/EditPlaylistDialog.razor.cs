using System.Globalization;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using KHost.Common.Media;
using KHost.Domain.Services.Playback;

namespace KHost.UserInterface.Components.Dialogs;

public partial class EditPlaylistDialog
{
    [Inject] private IMediaPoolService MediaPools { get; set; } = default!;
    [Inject] private IMediaService Media { get; set; } = default!;
    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;

    // Resolved only when Esc needs it, as EditDialogBase does.
    [Inject] private IServiceProvider Services { get; set; } = default!;

    [Parameter] public bool IsOpen { get; set; }
    [Parameter] public MediaPool? Pool { get; set; }

    /// <summary>Set by the page: a playlist belongs to the manager it was created from.</summary>
    [Parameter] public PoolPurpose Purpose { get; set; }
    [Parameter] public EventCallback<MediaPool> OnSave { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }

    // The inputs carry the same bounds; these are what a typed or pasted value is held to.
    private const int MaxWeight = 100;
    private const int MaxAdTriggerInterval = 240;
    private const double MinAdDurationSeconds = KHost.UserInterface.Services.AppSettings.MinAdDurationSeconds;
    private const double MaxAdDurationSeconds = KHost.UserInterface.Services.AppSettings.MaxAdDurationSeconds;

    // No voiceover runs a day; a start held to this always fits a TimeSpan.
    private const double MaxAudioStartSeconds = 24 * 60 * 60;

    private bool _isNew;
    private bool _prevIsOpen;

    private Guid _id = Guid.NewGuid();
    private string _name = "";

    // Set by a Save refused for want of a name, so the field says why until one is typed.
    private bool _saveTried;
    private bool NameMissing => _saveTried && string.IsNullOrWhiteSpace(_name);

    private PoolSelectionMode _selectionMode = PoolSelectionMode.Shuffle;
    private int _noRepeatCount = 3;
    private AdTriggerMode _adTrigger = AdTriggerMode.HostOnly;
    private int _adTriggerInterval = 4;

    private List<MediaPoolEntry> _entries = [];

    /// <summary>The playlist as it opened; Esc compares against it.</summary>
    private string _opened = "";
    private IReadOnlyList<MediaPool> _poolChoices = [];

    /// <summary>The media behind the entries already in the list, so a row can name what it plays,
    /// answer for its own format, and show what it will run for before it is overridden.</summary>
    private readonly Dictionary<Guid, Media> _media = [];

    /// <summary>One row of the picker: different things, same choice, a combo box binds one type.</summary>
    /// <param name="Group">Its heading in the menu. The caller groups by sorting; the box never reorders.</param>
    internal sealed record AddChoice(string Label, string Group, Media? Media, MediaPool? Pool);

    private bool _addOpen;
    private bool _addJustOpened;
    private AddChoice? _addChoice;
    private string _addText = "";
    private ComboBox<AddChoice>? _addPicker;

    /// <summary>Everything Save stores.</summary>
    private object Draft => new { _name, _selectionMode, _noRepeatCount, _adTrigger, _adTriggerInterval, _entries };

    protected override async Task OnParametersSetAsync()
    {
        if (IsOpen && !_prevIsOpen)
        {
            _isNew = Pool is null;
            _saveTried = false;

            _id = Pool?.Id ?? Guid.NewGuid();
            _name = Pool?.Name ?? "";
            _selectionMode = Pool?.SelectionMode ?? PoolSelectionMode.Shuffle;
            _noRepeatCount = Pool?.NoRepeatCount ?? 3;
            _adTrigger = Pool?.AdTrigger ?? AdTriggerMode.HostOnly;
            _adTriggerInterval = Pool?.AdTriggerInterval ?? 4;

            // Copied rather than bound: Cancel has to leave the stored playlist untouched.
            _entries = [.. (Pool?.Entries ?? []).OrderBy(e => e.Position).Select(Copy)];

            ResetAdd();
            _opened = DraftSnapshot.Of(Draft);

            await LoadChoicesAsync();
        }

        _prevIsOpen = IsOpen;
    }

    /// <summary>Esc: closes when nothing was changed, else asks (save, discard, or stay), as an edit
    /// dialog does. The header X and Cancel still close outright.</summary>
    private async Task EscapeAsync()
    {
        if (DraftSnapshot.Of(Draft) == _opened || Services.GetService<IDialogService>() is not { } dialogs)
        {
            await OnClose.InvokeAsync();
            return;
        }

        await dialogs.ShowUnsavedChangesAsync(onSave: SaveAsync, onDiscard: () => OnClose.InvokeAsync());
    }

    private static MediaPoolEntry Copy(MediaPoolEntry entry) => new()
    {
        Id = entry.Id,
        MediaPoolId = entry.MediaPoolId,
        Position = entry.Position,
        Weight = entry.Weight,
        MediaId = entry.MediaId,
        AudioMediaId = entry.AudioMediaId,
        AudioStart = entry.AudioStart,
        Duration = entry.Duration,
        ChildPoolId = entry.ChildPoolId,
    };

    private async Task LoadChoicesAsync()
    {
        await LoadEntryTitlesAsync();

        var pools = await MediaPools.ReadAllWithEntriesAsync(Purpose, venueId: null);

        // A playlist is never offered itself. Deeper loops are refused on save, which is the only
        // place the whole shape is known.
        _poolChoices = [.. pools.Where(p => p.Id != _id).OrderBy(p => p.Name)];
    }

    /// <summary>Rows already in the playlist: pickers search the library, no list held here.</summary>
    private async Task LoadEntryTitlesAsync()
    {
        _media.Clear();

        var ids = _entries.SelectMany(e => new[] { e.MediaId, e.AudioMediaId })
            .OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return;

        // One query for the lot; the entries keep their own order, this is only a lookup.
        foreach (var media in await Media.ReadManyAsync(ids))
            _media[media.Id] = media;
    }

    /// <summary>Artist as well as title: search covers both, so an artist-only match reads fine.</summary>
    private static string Describe(Media media)
        => string.IsNullOrWhiteSpace(media.Artist) ? media.Title : $"{media.Title} - {media.Artist}";

    private string TitleFor(Guid id) => _media.TryGetValue(id, out var media) ? media.Title : "(missing)";

    private string DescribeEntry(MediaPoolEntry entry)
    {
        if (entry.ChildPoolId is { } poolId)
            return $"Playlist: {_poolChoices.FirstOrDefault(p => p.Id == poolId)?.Name ?? "(missing)"}";

        if (entry.MediaId is { } mediaId)
            return TitleFor(mediaId);

        return entry.AudioMediaId is { } audioId
            ? $"Sound only: {TitleFor(audioId)}"
            : "(empty)";
    }

    /// <summary>Never the karaoke library: those are backing tracks with no singer on them.</summary>
    private async Task<IReadOnlyList<Media>> SearchMediaAsync(string term)
    {
        MediaType[] types = Purpose == PoolPurpose.Ads
            ? [MediaType.Video, MediaType.Audio, MediaType.Image]
            : [MediaType.Audio];

        // Capped: the box is for finding one row, and a thousand of them help nobody.
        var page = await Media.SearchAsync(term, 1, 50, sort: null, new MediaSearchOptions { Types = types });

        return page.Items;
    }

    /// <summary>A still is the one picture that can take a voiceover: a video carries its own sound.</summary>
    private bool IsStill(MediaPoolEntry entry)
        => entry.MediaId is { } id && _media.TryGetValue(id, out var media) && MediaFormats.IsImage(media.Format);

    /// <summary>A video ad of known length always runs to its own end, so its line takes no Duration.</summary>
    /// <remarks>One whose length couldn't be read (or whose media is missing here) runs for the line's
    /// Duration, the only length the ad side has for it, so that line keeps the box.</remarks>
    private bool RunsItsOwnLength(MediaPoolEntry entry)
        => AdRunLength.OwnLengthOf(VideoOf(entry)) is not null;

    private Media? VideoOf(MediaPoolEntry entry)
        => entry.MediaId is { } id && _media.TryGetValue(id, out var media) && !MediaFormats.IsImage(media.Format)
            ? media
            : null;

    private Media? VoiceoverOf(MediaPoolEntry entry)
        => entry.AudioMediaId is { } id && _media.TryGetValue(id, out var media) ? media : null;

    private void SetVoiceover(int index, Media? voice)
    {
        if (voice is not null)
            _media[voice.Id] = voice;

        _entries[index].AudioMediaId = voice?.Id;

        // A start point belongs to the clip it was set against.
        _entries[index].AudioStart = null;
    }

    /// <summary>Blank or zero is the clip's start. Held inside the clip, or the spot would run for nothing.</summary>
    /// <remarks>Held to a day before it becomes a time, which nothing past TimeSpan's range can.</remarks>
    private void SetAudioStart(int index, string? value)
    {
        var entry = _entries[index];

        entry.AudioStart = TryReadSeconds(value, out var seconds)
            ? HeldInsideTheClip(entry, TimeSpan.FromSeconds(Math.Clamp(seconds, 0, MaxAudioStartSeconds)))
            : null;
    }

    /// <summary>At least a second of the voiceover left to play when its length is known; a start
    /// at or past its end is refused by AdService and the spot's turn is lost.</summary>
    private TimeSpan? HeldInsideTheClip(MediaPoolEntry entry, TimeSpan? start)
    {
        if (start is not { } at)
            return null;

        if (VoiceoverOf(entry)?.Duration is { } length)
        {
            var latest = length > TimeSpan.FromSeconds(1) ? length - TimeSpan.FromSeconds(1) : TimeSpan.Zero;
            if (at > latest)
                at = latest;
        }

        return at > TimeSpan.Zero ? at : null;
    }

    private async Task<IReadOnlyList<Media>> SearchVoiceoversAsync(string term)
    {
        var page = await Media.SearchAsync(term, 1, 50, sort: null, new MediaSearchOptions { Types = [MediaType.Audio] });

        return page.Items;
    }

    private void SetEntryWeight(int index, string? value)
        => _entries[index].Weight = int.TryParse(value, out var weight) && weight >= 0 ? Math.Min(weight, MaxWeight) : 1;

    /// <summary>Blank hands the entry back to the default, which is the point of showing it as one.</summary>
    /// <remarks>Held to the same bounds as the App Settings default it stands in for.</remarks>
    private void SetEntryDuration(int index, string? value)
        => _entries[index].Duration = TryReadSeconds(value, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(Math.Clamp(seconds, MinAdDurationSeconds, MaxAdDurationSeconds))
            : null;

    /// <summary>Shown as the placeholder, not the rule: mirrors what AdService resolves.</summary>
    private string DescribeDefaultDuration(MediaPoolEntry entry)
    {
        // A video answers for itself; one of unknown length has no default to fall back on.
        if (VideoOf(entry) is { } visual)
            return AdRunLength.OwnLengthOf(visual) is { } visualLength ? Seconds(visualLength) : "";

        // A still with a voiceover runs to the end of the voiceover, so the two finish together.
        if (entry.AudioMediaId is { } audioId
            && _media.TryGetValue(audioId, out var audio)
            && audio.Duration is { } audioLength)
        {
            return Seconds(audioLength - (entry.AudioStart ?? TimeSpan.Zero));
        }

        return $"{AppSettings.Current.AdDefaultDurationSeconds:0.#}";
    }

    private static string Seconds(TimeSpan length) => $"{length.TotalSeconds:0.#}";

    /// <summary>A number field always reports and takes a point, whatever the machine's language,
    /// so its value is read and written without the machine's culture.</summary>
    /// <remarks>NaN and infinity are text a number box can't hold: read as no number, like blank.</remarks>
    private static bool TryReadSeconds(string? value, out double seconds)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) && double.IsFinite(seconds);

    private static string? FieldSeconds(TimeSpan? value) => value?.TotalSeconds.ToString(CultureInfo.InvariantCulture);

    private static string FieldNumber(int value) => value.ToString(CultureInfo.InvariantCulture);

    // Held as typed, not only at Save, so the box shows what will be stored.
    private void SetNoRepeatCount(int value) => _noRepeatCount = Math.Clamp(value, 0, 50);

    private void SetAdTriggerInterval(int value) => _adTriggerInterval = Math.Clamp(value, 1, MaxAdTriggerInterval);

    /// <summary>Focused a render late: the box does not exist until the one that revealed it.</summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_addJustOpened || _addPicker is null)
            return;

        _addJustOpened = false;

        await _addPicker.FocusAsync();
    }

    private void OpenAdd()
    {
        _addOpen = true;
        _addJustOpened = true;
    }

    /// <summary>Media first, then playlists: the box heads on group change, never reorders.</summary>
    private async Task<IReadOnlyList<AddChoice>> SearchAddChoicesAsync(string term)
    {
        var media = await SearchMediaAsync(term);

        var choices = media
            .Select(row => new AddChoice(Describe(row), "Media", row, null))
            .ToList();

        choices.AddRange(_poolChoices
            .Where(pool => pool.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(pool => new AddChoice(pool.Name, "Playlists", null, pool)));

        return choices;
    }

    /// <summary>Choosing a row only fills the field; a wrong pick can be retyped, not deleted.</summary>
    private void AddChosenEntry()
    {
        if (_addChoice is not { } choice)
            return;

        if (choice.Media is { } media)
        {
            _media[media.Id] = media;

            // A sound in an ad playlist plays over the venue card. As the entry's picture it took
            // the card down and left the screen blank for the whole spot.
            _entries.Add(Purpose == PoolPurpose.Ads && media.Type == MediaType.Audio
                ? new MediaPoolEntry { Id = Guid.NewGuid(), AudioMediaId = media.Id }
                : new MediaPoolEntry { Id = Guid.NewGuid(), MediaId = media.Id });
        }
        else if (choice.Pool is { } pool)
        {
            _entries.Add(new MediaPoolEntry { Id = Guid.NewGuid(), ChildPoolId = pool.Id });
        }

        // Collapsed again: the row it made is the confirmation, and the dialog goes back to being
        // mostly the list it is for.
        ResetAdd();
    }

    /// <summary>Position is overwritten by index just before save, so a new entry needs none here.</summary>
    private void ResetAdd()
    {
        _addOpen = false;
        _addChoice = null;
        _addText = "";
    }

    private void RemoveEntry(int index) => _entries.RemoveAt(index);

    private void MoveEntry(int index, int by)
    {
        var target = index + by;

        if (target < 0 || target >= _entries.Count)
            return;

        (_entries[index], _entries[target]) = (_entries[target], _entries[index]);
    }

    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_name))
        {
            _saveTried = true;
            return;
        }

        for (var i = 0; i < _entries.Count; i++)
        {
            _entries[i].Position = i;

            // An older line may carry one; a video of known length runs it whatever it says.
            if (Purpose == PoolPurpose.Ads && RunsItsOwnLength(_entries[i]))
                _entries[i].Duration = null;

            // A line stored before, or whose clip was replaced by a shorter one.
            _entries[i].AudioStart = HeldInsideTheClip(_entries[i], _entries[i].AudioStart);
        }

        await OnSave.InvokeAsync(new MediaPool
        {
            Id = _id,
            Name = _name.Trim(),
            Purpose = Purpose,
            SelectionMode = _selectionMode,
            NoRepeatCount = Math.Clamp(_noRepeatCount, 0, 50),
            AdTrigger = _adTrigger,
            AdTriggerInterval = Math.Clamp(_adTriggerInterval, 1, MaxAdTriggerInterval),
            Entries = _entries,
        });
    }
}
