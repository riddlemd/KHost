using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.DataAccess.Repositories;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using KHost.Common.Media;
using KHost.Abstractions.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging;

namespace KHost.UserInterface.Components;

public partial class MediaBrowser : IDisposable
{
    private enum SortColumn { Name, Status, Size, Modified }

    /// <summary>Matches <c>.kh-media-importer__row</c>'s height in the stylesheet.</summary>
    private const int RowHeightPx = 40;

    [Inject] private IMediaImportService ImportService { get; set; } = default!;
    [Inject] private IMediaRepository MediaRepository { get; set; } = default!;
    [Inject] private IMediaFileParsingService ParsingService { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private ILogger<MediaBrowser> Logger { get; set; } = default!;
    [Inject] private IMediaFolderReader FolderReader { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;

    private readonly SubscriptionSet _subscriptions = new();

    [Parameter]
    public EventCallback OnImportCompleted { get; set; }

    private string? _currentPath;
    private string _pathInput = string.Empty;
    private string _filterQuery = string.Empty;
    private bool _hideImported = false;
    private SortColumn _sortColumn = SortColumn.Name;
    private bool _sortAsc = true;
    private bool _breadcrumbEditMode = false;
    private readonly Dictionary<string, (string Title, string? Artist)> _parsedMetadataCache = new(StringComparer.OrdinalIgnoreCase);
    private List<FileEntry> _entries = [];

    /// <summary>The open folder's files, so each row's type pairs against one listing rather than
    /// listing the folder again for every row on every render.</summary>
    private SiblingFiles _siblings = new([]);
    private readonly HashSet<string> _selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedFolderPaths = new(StringComparer.OrdinalIgnoreCase);
    private ImportState _prevImportState = ImportState.Idle;
    private bool _loading;

    // Bumped by every navigation, so a slow listing for a folder already left is dropped.
    private int _navigation;
    private CancellationTokenSource? _countCts;

    private List<(string Display, string FullPath)> GetBreadcrumbSegments()
    {
        if (_currentPath is null)
            return [];

        var segments = new List<(string Display, string FullPath)>();
        var path = _currentPath;

        var root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root))
        {
            segments.Add((root.TrimEnd('\\'), root.TrimEnd('\\')));
            path = path[root.Length..];
        }

        var parts = path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var currentPath = root ?? string.Empty;

        foreach (var part in parts)
        {
            currentPath = Path.Combine(currentPath, part);
            segments.Add((part, currentPath));
        }

        return segments;
    }

    private bool HasNewFiles => FilteredEntries.Any(e => !e.IsDirectory && !e.AlreadyImported);

    private bool HasSelectableFolders => FilteredEntries.Any(e => e.IsDirectory && e.Name != "..");

    // Filtering and sorting are pure functions of these five fields, and the list is read up to
    // eight times per render (HasNewFiles, HasSelectableFolders, the select-all icon, the row loop,
    // the empty check): cached against them rather than rebuilt on every access.
    private (List<FileEntry> Entries, string Query, bool HideImported, SortColumn Column, bool Ascending)? _filteredEntriesKey;
    private List<FileEntry> _filteredEntriesCache = [];
    private List<FileEntry>? _filteredRowsSource;
    private List<FilteredRow> _filteredRowsCache = [];

    /// <summary>The rows as drawn, each with its place in the list: the virtualised table keeps a
    /// spacer row ahead of them, so the stylesheet cannot stripe by DOM position.</summary>
    private List<FilteredRow> FilteredRows
    {
        get
        {
            var entries = FilteredEntries;
            if (!ReferenceEquals(entries, _filteredRowsSource))
            {
                _filteredRowsCache = entries.Select((entry, index) => new FilteredRow(entry, index % 2 == 1)).ToList();
                _filteredRowsSource = entries;
            }
            return _filteredRowsCache;
        }
    }

    private List<FileEntry> FilteredEntries
    {
        get
        {
            var key = (_entries, _filterQuery, _hideImported, _sortColumn, _sortAsc);

            if (_filteredEntriesKey is { } cached && cached.Equals(key))
                return _filteredEntriesCache;

            var filtered = _entries.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(_filterQuery))
            {
                filtered = filtered
                    .Where(e => e.Name == ".." || e.Name.Contains(_filterQuery, StringComparison.OrdinalIgnoreCase));
            }

            if (_hideImported)
            {
                filtered = filtered
                    .Where(e => e.IsDirectory || !e.AlreadyImported);
            }

            // Read once: each pass below would otherwise run the filters over every entry again.
            var rows = filtered.ToList();
            var parentEntry = rows.FirstOrDefault(e => e.Name == "..");
            var folders = rows.Where(e => e.IsDirectory && e.Name != "..").ToList();
            var files = rows.Where(e => !e.IsDirectory).ToList();

            // Folders only ever answer for Name and Modified; the other columns key on fields that
            // are the same for every folder (never imported, zero size), so a
            // stable sort by them leaves the folder order exactly as it found it.
            folders = _sortAsc ? folders.OrderBy(SortKey).ToList() : folders.OrderByDescending(SortKey).ToList();
            files = _sortAsc ? files.OrderBy(SortKey).ToList() : files.OrderByDescending(SortKey).ToList();

            var result = new List<FileEntry>();
            if (parentEntry is not null)
                result.Add(parentEntry);
            result.AddRange(folders);
            result.AddRange(files);

            _filteredEntriesKey = key;
            _filteredEntriesCache = result;
            return result;
        }
    }

    private object SortKey(FileEntry entry) => _sortColumn switch
    {
        SortColumn.Status => entry.AlreadyImported,
        SortColumn.Size => entry.Size,
        SortColumn.Modified => entry.ModifiedDate,
        _ => entry.Name,
    };

    private bool AllNewSelected
    {
        get
        {
            var files = FilteredEntries.Where(e => !e.IsDirectory && !e.AlreadyImported).ToList();
            var folders = FilteredEntries.Where(e => e.IsDirectory && e.Name != "..").ToList();
            if (files.Count == 0 && folders.Count == 0) return false;
            return files.All(e => _selectedPaths.Contains(e.FullPath))
                && folders.All(e => _selectedFolderPaths.Contains(e.FullPath));
        }
    }

    private string SelectAllIconName
    {
        get
        {
            if (AllNewSelected) return "check-square";
            bool anyCurrentFolderSelected = FilteredEntries.Any(e =>
                (!e.IsDirectory && _selectedPaths.Contains(e.FullPath)) ||
                (e.IsDirectory && e.Name != ".." && _selectedFolderPaths.Contains(e.FullPath)));
            if (anyCurrentFolderSelected) return "slash-square";
            return "square";
        }
    }

    protected override async Task OnInitializedAsync()
    {
        _subscriptions.Add(Broker.Subscribe<MediaImportChanged>(OnImportStateChanged));

        _loading = true;

        var musicPath = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        var navigation = _navigation;
        var hasMusic = await FolderReader.ExistsAsync(musicPath);

        // The host can type a path before the default folder answers; theirs wins.
        if (navigation != _navigation) return;

        if (hasMusic)
            await NavigateToAsync(musicPath);
        else
            LoadDrives();
    }

    private void LoadDrives()
    {
        _navigation++;
        CancelFolderCounts();
        _loading = false;
        _currentPath = null;
        _pathInput = string.Empty;
        _filterQuery = string.Empty;
        _entries = DriveInfo.GetDrives()
            .Where(d => d.IsReady)
            .Select(d => new FileEntry(d.RootDirectory.FullName, d.Name.TrimEnd('\\'), true, string.Empty, false, 0, DateTime.MinValue, null, null))
            .ToList();
    }

    private async Task NavigateToAsync(string path)
    {
        _currentPath = path;
        _pathInput = path;
        _filterQuery = string.Empty;

        var navigation = ++_navigation;
        CancelFolderCounts();
        _loading = true;
        _entries = [];
        StateHasChanged();

        var supportedExts = ImportService.SupportedExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);

        MediaFolderListing listing;
        HashSet<string> existingInDb;
        try
        {
            listing = await FolderReader.ReadAsync(path, supportedExts);
            existingInDb = await MediaRepository.GetExistingFilePathsAsync(listing.Files.Select(f => f.FullPath).ToList());
            if (navigation != _navigation) return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            if (navigation != _navigation) return;
            _entries = [];
            _loading = false;
            return;
        }

        var dirs = listing.Folders
            .Select(d => new FileEntry(d.FullPath, Path.GetFileName(d.FullPath), true, string.Empty, false, 0, d.Modified, null, null))
            .OrderBy(e => e.Name)
            .ToList();

        var files = listing.Files
            .Select(f => new FileEntry(
                f.FullPath,
                Path.GetFileName(f.FullPath),
                false,
                Path.GetExtension(f.FullPath).TrimStart('.'),
                existingInDb.Contains(f.FullPath),
                f.Size,
                f.Modified,
                null,
                null))
            .OrderBy(e => e.Name)
            .ToList();

        // Every supported file, .cdg and audio included, which is all a pairing reads.
        _siblings = new SiblingFiles(listing.Files.Select(f => f.FullPath));

        var parent = Directory.GetParent(path);
        var parentEntry = new FileEntry(parent?.FullName ?? string.Empty, "..", true, string.Empty, false, 0, DateTime.MinValue, null, null);

        files = GroupKaraokePairs(files);

        _entries = [parentEntry, ..dirs, ..files];
        _loading = false;

        if (dirs.Count > 0)
        {
            _countCts = new CancellationTokenSource();
            _ = CountFolderFilesAsync(dirs.Select(d => d.FullPath).ToList(), supportedExts, _countCts.Token);
        }
    }

    /// <summary>Fills in each subfolder's count once the listing is up: counting walks every
    /// subfolder, which on a network share is the slow part.</summary>
    private async Task CountFolderFilesAsync(
        IReadOnlyList<string> folders, IReadOnlySet<string> extensions, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, int> counts;
        try
        {
            counts = await FolderReader.CountFilesAsync(folders, extensions, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Matched by path, so counts for a folder already left change nothing on screen.
        await InvokeAsync(() =>
        {
            _entries = _entries
                .Select(e => e.IsDirectory && e.Name != ".." && counts.TryGetValue(e.FullPath, out var n) && n > 0
                    ? e with { SupportedFileCount = n }
                    : e)
                .ToList();
            StateHasChanged();
        });
    }

    private void CancelFolderCounts()
    {
        _countCts?.Cancel();
        _countCts?.Dispose();
        _countCts = null;
    }

    private async Task GoUpAsync()
    {
        if (_currentPath is null)
            return;

        var parent = Directory.GetParent(_currentPath);
        if (parent is null)
            LoadDrives();
        else
            await NavigateToAsync(parent.FullName);
    }

    internal static List<FileEntry> GroupKaraokePairs(List<FileEntry> files)
    {
        var result = new List<FileEntry>();
        var processedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var groups = files
            .GroupBy(f => Path.GetFileNameWithoutExtension(f.FullPath), StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var group in groups)
        {
            var groupFiles = group.ToList();

            var cdgFile = groupFiles.FirstOrDefault(f => MediaFormats.IsGraphicsOnlyKaraoke(f.FullPath));

            // The rule the importer and the player use, so a row shown as a pair is one they play.
            var audioPath = cdgFile is null
                ? null
                : MediaFormats.FindKaraokeAudioAmong(cdgFile.FullPath, groupFiles.Select(f => f.FullPath));
            var audioFile = groupFiles.FirstOrDefault(f => f.FullPath == audioPath);

            if (cdgFile is not null && audioFile is not null)
            {
                result.Add(cdgFile with
                {
                    Name = $"{group.Key} (CDG + {audioFile.Extension.ToUpperInvariant()})",
                    PairedPaths = [cdgFile.FullPath, audioFile.FullPath],
                });

                processedPaths.Add(cdgFile.FullPath);
                processedPaths.Add(audioFile.FullPath);
            }

            foreach (var file in groupFiles)
            {
                if (processedPaths.Add(file.FullPath))
                    result.Add(file);
            }
        }

        return result;
    }

    private async Task RefreshAsync()
    {
        if (_currentPath is null)
            LoadDrives();
        else
            await NavigateToAsync(_currentPath);
    }

    private static string FormatFileSize(long bytes)
    {
        string[] sizes = ["B", "KB", "MB", "GB"];
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len = len / 1024;
        }
        return $"{len:0.##} {sizes[order]}";
    }

    private string GetParsedMetadataTooltip(FileEntry entry)
    {
        if (entry.IsDirectory)
            return entry.SupportedFileCount is not null ? $"{entry.Name} ({entry.SupportedFileCount})" : entry.Name;

        // The filename parse is synchronous, so a background Task.Run per uncached row only bought
        // a render storm on first paint for no real work.
        if (!_parsedMetadataCache.TryGetValue(entry.FullPath, out var cached))
        {
            cached = ParsingService.GetTitleAndArtistFromFilename(entry.FullPath);
            _parsedMetadataCache[entry.FullPath] = cached;
        }

        return $"{cached.Title} - {cached.Artist ?? "Unknown"}";
    }

    private void OnSortColumnClicked(SortColumn column)
    {
        if (_sortColumn == column)
            _sortAsc = !_sortAsc;
        else
        {
            _sortColumn = column;
            _sortAsc = true;
        }
    }

    private async Task OnPathInputKeyDownAsync(KeyboardEventArgs e)
    {
        if (e.Key != "Enter" || string.IsNullOrWhiteSpace(_pathInput))
            return;

        try
        {
            if (await FolderReader.ExistsAsync(_pathInput))
                await NavigateToAsync(_pathInput);
            else
                _pathInput = _currentPath ?? string.Empty;
        }
        catch
        {
            _pathInput = _currentPath ?? string.Empty;
        }
    }

    private async Task OnEntryClickAsync(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            if (string.IsNullOrEmpty(entry.FullPath))
                LoadDrives();
            else
                await NavigateToAsync(entry.FullPath);
        }
        else if (!entry.AlreadyImported)
            ToggleSelection(entry);
    }

    private void ToggleFolderSelection(FileEntry entry)
    {
        if (!_selectedFolderPaths.Remove(entry.FullPath))
            _selectedFolderPaths.Add(entry.FullPath);
    }

    private void ToggleSelection(FileEntry entry)
    {
        if (entry.AlreadyImported)
            return;

        var pathsToToggle = entry.PairedPaths ?? new List<string> { entry.FullPath };

        bool allSelected = pathsToToggle.All(p => _selectedPaths.Contains(p));

        if (allSelected)
        {
            foreach (var path in pathsToToggle)
                _selectedPaths.Remove(path);
        }
        else
        {
            foreach (var path in pathsToToggle)
                _selectedPaths.Add(path);
        }
    }

    private void OnSelectAllClicked()
    {
        if (AllNewSelected)
        {
            foreach (var entry in FilteredEntries.Where(e => !e.IsDirectory))
                foreach (var path in (entry.PairedPaths ?? [entry.FullPath]))
                    _selectedPaths.Remove(path);
            foreach (var entry in FilteredEntries.Where(e => e.IsDirectory && e.Name != ".."))
                _selectedFolderPaths.Remove(entry.FullPath);
        }
        else
        {
            // Matches ToggleSelection and the deselect branch above, or a CDG pair's .mp3 half
            // is left unselected by select-all.
            foreach (var entry in FilteredEntries.Where(e => !e.IsDirectory && !e.AlreadyImported))
                foreach (var path in (entry.PairedPaths ?? [entry.FullPath]))
                    _selectedPaths.Add(path);
            foreach (var entry in FilteredEntries.Where(e => e.IsDirectory && e.Name != ".."))
                _selectedFolderPaths.Add(entry.FullPath);
        }
    }

    /// <summary>Drawn from the function the import asks, so a row can't disagree with the library.</summary>
    private string IconFor(FileEntry entry) => TypeFor(entry) switch
    {
        // Somebody sings this one, which is what separates it from the record beside it.
        MediaType.Karaoke => "mic-fill",
        MediaType.Audio => "file-earmark-music",
        MediaType.Image => "file-earmark-image",
        _ => "file-earmark-play",
    };

    /// <summary>Only two answers: a disagreeing row settles itself, no third mode left stuck on.</summary>
    private enum VideoImportKind { Karaoke, Ads }

    private VideoImportKind _videoKind = VideoImportKind.Karaoke;

    private static string DescribeVideoKind(VideoImportKind kind)
        => kind == VideoImportKind.Karaoke ? "Karaoke songs" : "Ads and other video";

    /// <summary>Drops the row-by-row answers: they disagreed with the old batch, not this one.</summary>
    private void ChooseVideoKind(VideoImportKind kind)
    {
        _videoKind = kind;
        VideoIsKaraoke = kind == VideoImportKind.Karaoke;

        ImportService.TypeOverrides.Clear();
    }

    /// <summary>"Music" rather than "Audio", since the Karaoke row beside it is audio too.</summary>
    private static string DescribeType(MediaType type) => type switch
    {
        MediaType.Karaoke => "Karaoke",
        MediaType.Audio => "Music",
        MediaType.Image => "Image",
        _ => "Ads",
    };

    /// <summary>Only a picture track is ambiguous: a karaoke video and an ad clip share formats.</summary>
    private bool IsChoosable(FileEntry entry)
        => !entry.IsDirectory
           && MediaFormats.VideoExtensions.Contains(Path.GetExtension(entry.FullPath).ToLowerInvariant());

    /// <summary>Whether the host has spoken for this row, as opposed to it taking the batch answer.</summary>
    private bool IsOverridden(FileEntry entry) => ImportService.TypeOverrides.ContainsKey(entry.FullPath);

    /// <summary>What this file is being imported as, with the host's own answer taking precedence.</summary>
    private MediaType TypeFor(FileEntry entry)
        => ImportService.TypeOverrides.TryGetValue(entry.FullPath, out var chosen)
            ? chosen
            : MediaFormats.TypeForFile(entry.FullPath, _siblings, VideoIsKaraoke);

    /// <summary>Flips to the batch answer, not the other one; agreeing with it clears the mark.</summary>
    private void FlipTypeFor(FileEntry entry)
    {
        var flipped = TypeFor(entry) == MediaType.Karaoke ? MediaType.Video : MediaType.Karaoke;
        var batch = MediaFormats.TypeForFile(entry.FullPath, _siblings, VideoIsKaraoke);

        if (flipped == batch)
            ImportService.TypeOverrides.Remove(entry.FullPath);
        else
            ImportService.TypeOverrides[entry.FullPath] = flipped;
    }

    /// <summary>The parenthesised counts on the Import button, or empty when nothing is selected.</summary>
    private string ImportSelectionSummary
    {
        get
        {
            var parts = new List<string>();
            if (_selectedPaths.Count > 0) parts.Add($"{_selectedPaths.Count} file{(_selectedPaths.Count == 1 ? "" : "s")}");
            if (_selectedFolderPaths.Count > 0) parts.Add($"{_selectedFolderPaths.Count} folder{(_selectedFolderPaths.Count == 1 ? "" : "s")}");
            return parts.Count > 0 ? $" ({string.Join(", ", parts)})" : "";
        }
    }

    /// <summary>Only worth asking where it changes something: stills have no video to call ads.</summary>
    private bool SelectionMayHoldVideo
        => _selectedFolderPaths.Count > 0
           || _selectedPaths.Any(path => MediaFormats.VideoExtensions.Contains(
               Path.GetExtension(path).ToLowerInvariant()));

    /// <summary>Bound through the service, not kept here: a local copy would survive navigating.</summary>
    private bool VideoIsKaraoke
    {
        get => ImportService.VideoIsKaraoke;
        set => ImportService.VideoIsKaraoke = value;
    }

    private async Task StartImportAsync()
    {
        if (_selectedPaths.Count == 0 && _selectedFolderPaths.Count == 0)
            return;

        var filePaths = new HashSet<string>(_selectedPaths, StringComparer.OrdinalIgnoreCase);
        _selectedPaths.Clear();

        var folderPaths = _selectedFolderPaths.ToList();
        _selectedFolderPaths.Clear();

        if (folderPaths.Count > 0)
        {
            var supportedExts = ImportService.SupportedExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var walk = await FolderReader.ReadFilesBelowAsync(folderPaths, supportedExts);

            foreach (var f in walk.Files)
                filePaths.Add(f);

            // Said rather than swallowed: "N imported" alone reads as the whole folder.
            if (walk.UnreadableFolders > 0)
            {
                var count = walk.UnreadableFolders;
                Flash.Show(
                    $"{count} folder{(count == 1 ? "" : "s")} could not be read and {(count == 1 ? "was" : "were")} skipped.",
                    FlashType.Warning);
            }
        }

        await ImportService.StartAsync(filePaths);
    }

    private void OnImportStateChanged(MediaImportChanged message) =>
        InvokeAsync(async () =>
        {
            var state = ImportService.State;
            var justFinished = _prevImportState != ImportState.Idle && state == ImportState.Idle;

            _prevImportState = state;

            if (justFinished && _currentPath is not null)
            {
                await NavigateToAsync(_currentPath);
                await OnImportCompleted.InvokeAsync();
            }

            StateHasChanged();
        }).LogFailures(Logger);

    public void Dispose()
    {
        _subscriptions.Dispose();
        CancelFolderCounts();
    }

    private readonly record struct FilteredRow(FileEntry Entry, bool Striped);

    internal sealed record FileEntry(
        string FullPath,
        string Name,
        bool IsDirectory,
        string Extension,
        bool AlreadyImported,
        long Size,
        DateTime ModifiedDate,
        int? SupportedFileCount,
        List<string>? PairedPaths);
}
