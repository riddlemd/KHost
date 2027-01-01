using System.Collections.Concurrent;
using KHost.Abstractions.Exceptions;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging;
using KHost.Common.Media;

namespace KHost.Domain.Services;

public class MediaImportService : BaseService, IMediaImportService
{
    // Everything the host can already play, not just songs: a venue's break music, its ad clips
    // and the card it puts up between singers are all ordinary library rows too.
    private static readonly string[] _supportedExtensions =
    [
        MediaFormats.KaraokeGraphicsExtension,
        MediaFormats.KaraokeArchiveExtension,
        .. MediaFormats.VideoExtensions,
        .. MediaFormats.AudioExtensions,
        .. MediaFormats.ImageExtensions,
    ];

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private static readonly TimeSpan ProgressThrottle = TimeSpan.FromMilliseconds(250);

    /// <summary>Files checked against the library (and then imported) per round: small enough that the
    /// first rows appear within seconds on a slow drive, large enough that the library is asked once per
    /// hundred files rather than once per file.</summary>
    private const int CheckBatchSize = 100;

    /// <summary>A single file that has not answered in this long is given up on and counted failed: a
    /// stalled network read would otherwise hold the whole run.</summary>
    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(1);

    private readonly IMediaFileParsingService _parser;
    private readonly IMessageBroker _broker;
    private readonly IMediaFolderWalker _walker;
    private readonly IMediaRepository _repository;
    private readonly IMediaFingerprintService _fingerprints;
    private readonly IAnalyticsService _analytics;
    private readonly IFFmpegService _ffmpeg;
    private readonly IFlashService _flash;
    private readonly TimeProvider _time;

    private CancellationTokenSource? _cts;
    private readonly Lock _startLock = new();
    private long? _lastNotified;
    private bool _libraryChangedUnannounced;

    public ImportState State { get; private set; } = ImportState.Idle;
    public ImportPhase Phase { get; private set; } = ImportPhase.Finding;
    public int FoundCount { get; private set; }
    public int CheckedCount { get; private set; }
    public int TotalCount { get; private set; }
    public int ImportedCount { get; private set; }
    public int FailedCount { get; private set; }
    public string? CurrentFilePath { get; private set; }
    // The built-in formats plus whatever loaded plugins declare: asserting the host can already play it,
    // so the scanner stops skipping their output. Computed once: plugins are fixed until restart.
    public IReadOnlyList<string> SupportedExtensions { get; }

    /// <summary>Karaoke or ad clip: the two share formats, so the host names the folder.</summary>
    public bool VideoIsKaraoke { get; set; } = true;

    /// <inheritdoc />
    /// <remarks>Case-insensitive: a path typed by a host and one read from a listing differ.
    /// Concurrent: the import reads it per file in the background while the host may flip a row's
    /// type in the browser.</remarks>
    public IDictionary<string, MediaType> TypeOverrides { get; } =
        new ConcurrentDictionary<string, MediaType>(StringComparer.OrdinalIgnoreCase);

    /// <summary>How a run reads a folder the walk did not hand over; a test counts or fakes the reads here.
    /// </summary>
    internal Func<string, FolderEntries> ReadFolder { get; init; } = FolderEntries.Read;

    public MediaImportService(
        ILogger<MediaImportService> logger,
        IMediaFileParsingService parser,
        IMediaRepository repository,
        IMediaFingerprintService fingerprints,
        IAnalyticsService analytics,
        IPluginRegistry plugins,
        IFFmpegService ffmpeg,
        IFlashService flash,
        IMessageBroker broker,
        IMediaFolderWalker walker,
        TimeProvider? time = null)
        : base(logger)
    {
        _time = time ?? TimeProvider.System;
        _ffmpeg = ffmpeg;
        _flash = flash;
        _broker = broker;
        _walker = walker;
        _parser = parser;
        _repository = repository;
        _fingerprints = fingerprints;
        _analytics = analytics;

        SupportedExtensions = NormalizeExtensions(_supportedExtensions.Concat(
            plugins.Plugins
                // Loaded only: an unloaded plugin's format has no owner to have produced it.
                .Where(plugin => plugin.Status == PluginStatus.Loaded)
                .SelectMany(plugin => plugin.Manifest?.ImportFormats ?? [])));
    }

    /// <summary>Leading-dot, lowercase, de-duped: a plugin may hand back "khv", "*.KHV", ".Khv".</summary>
    private static IReadOnlyList<string> NormalizeExtensions(IEnumerable<string> extensions) =>
    [
        .. extensions
            .Select(extension => "." + extension.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant())
            .Where(extension => extension.Length > 1)
            .Distinct()
    ];

    public Task StartAsync(IEnumerable<string> filePaths) => StartAsync([], filePaths);

    public Task StartAsync(IReadOnlyList<string> folders, IEnumerable<string> filePaths)
    {
        // Copied, as the run reads them after this returns.
        var chosen = filePaths.ToList();
        folders = [.. folders];
        if (folders.Count == 0 && chosen.Count == 0)
            return Task.CompletedTask;

        lock (_startLock)
        {
            // Not while the last run is still canceling either: its ending would set Idle under
            // this one's feet.
            if (State != ImportState.Idle)
                return Task.CompletedTask;

            _cts = new CancellationTokenSource();
            TotalCount = 0;
            FoundCount = chosen.Count;
            CheckedCount = 0;
            ImportedCount = 0;
            FailedCount = 0;
            CurrentFilePath = null;
            Phase = ImportPhase.Finding;
            State = ImportState.Running;
            _lastNotified = null;
        }

        _broker.Announce(new MediaImportChanged());
        WarnIfFfprobeIsMissing();
        var cts = _cts!;
        _ = Task.Run(() => RunImportAsync(folders, chosen, cts));

        return Task.CompletedTask;
    }

    /// <summary>Drops the audio half of a karaoke pair, keeping the .cdg as the row.</summary>
    /// <remarks>A .cdg proves the pair is karaoke; an .mp3 alone proves nothing, which is why the
    /// graphics file is the one that becomes the row. Imported on its own the .mp3 is a second row
    /// for the same song that plays the backing track against a blank screen. A zipped pair carries
    /// its audio inside, so it is never an audio file here and always passes. Each folder is listed
    /// once, not once per file: through the run's shared listings when a run is asking, so a folder the
    /// walk read is not read again.</remarks>
    internal static IEnumerable<string> WithoutPairedAudio(IEnumerable<string> filePaths)
    {
        var listings = FolderListings.Current ?? new FolderListings();

        return filePaths.Where(path =>
            !MediaFormats.IsAudioFile(path)
            || MediaFormats.FindKaraokeGraphics(path, listings.For(path)) is null);
    }

    /// <summary>Said once per run: without ffprobe every row imports with no length or tags, and a
    /// warning per file in a log nobody reads is how that went unnoticed.</summary>
    private void WarnIfFfprobeIsMissing()
    {
        if (_ffmpeg.Locate(FFmpegTool.FFprobe) is not null)
            return;

        Logger.LogWarning("ffprobe not found; this import's rows will have no length, tracks or tags");
        _flash.Show(
            "FFprobe is missing, so these files import without their length or tags. Install FFmpeg from App Settings.",
            FlashType.Warning);
    }

    private static KHostException? ZipRefusal(string zipPath)
    {
        try
        {
            KaraokeZip.Validate(zipPath);
            return null;
        }
        catch (KHostException ex)
        {
            return ex;
        }
    }

    /// <remarks>Under the start lock, as is the run's ending: a Cancel landing as the last file
    /// finished could otherwise write Cancelling after the ending wrote Idle and leave the importer
    /// stuck, or cancel a source the ending had just disposed.</remarks>
    public void Cancel()
    {
        lock (_startLock)
        {
            if (State != ImportState.Running)
                return;

            State = ImportState.Cancelling;
            _cts?.Cancel();
        }

        _broker.Announce(new MediaImportChanged());
    }

    private void AnnounceThrottled()
    {
        var now = _time.GetTimestamp();
        if (_lastNotified is { } last && _time.GetElapsedTime(last, now) < ProgressThrottle)
            return;

        _lastNotified = now;
        _broker.Announce(new MediaImportChanged());
        AnnounceLibraryChangedIfPending();
    }

    private void AnnounceLibraryChangedIfPending()
    {
        if (!_libraryChangedUnannounced)
            return;

        _libraryChangedUnannounced = false;
        _broker.Announce(new MediaLibraryChanged());
    }

    private async Task ImportOneFileAsync(ImportCandidate candidate, CancellationToken ct)
    {
        try
        {
            // Each check may list the file's folder, and a listing on a dropped share can hang for
            // minutes: off this thread, so Cancel is not held up, and under the file's time limit.
            var check = await WithinFileTimeoutAsync(() => CheckFile(candidate.Path), ct);

            if (check.NoAudioBeside)
            {
                FailedCount++;
                _analytics.RecordImportFilesProcessed(1, "failed");
                Logger.LogWarning(
                    "Skipping {FilePath}: no audio file beside it, so the pair is incomplete",
                    candidate.Path);
                return;
            }

            if (check.ZipRefusal is { } refusal)
            {
                FailedCount++;
                _analytics.RecordImportFilesProcessed(1, "failed");
                Logger.LogWarning("Skipping {FilePath}: {Reason} ({Code})", candidate.Path, refusal.WhatHappened, refusal.ReferenceCode);
                return;
            }

            // Off this thread too: a parser or hasher may open the file before its first await.
            var media = await WithinFileTimeoutAsync(() => _parser.LoadAndParseAsync(candidate.Path, check.Type), ct);

            media.FileSize = candidate.Size;
            media.SampledHash = candidate.SampledHash
                ?? await WithinFileTimeoutAsync(() => _fingerprints.ComputeSampledHashAsync(candidate.Path, ct), ct);
            media.ContentHash = candidate.ContentHash;

            // The repository, not IMediaService: its create announces MediaLibraryChanged per row, and
            // every library panel re-reads on each, so a bulk import announces on the throttle instead.
            // Saved here, file by file: a cancel or a failure later in the run loses nothing already made.
            await _repository.CreateAsync(media);
            _libraryChangedUnannounced = true;
            ImportedCount++;
            _analytics.RecordImportFilesProcessed(1, "imported");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            FailedCount++;
            _analytics.RecordImportFilesProcessed(1, "failed");
            Logger.LogWarning(ex, "Failed to import {FilePath}", candidate.Path);
        }
    }

    /// <summary>The checks a file must pass before it is read: what it is, and whether it is a whole song.
    /// </summary>
    private FileCheck CheckFile(string path)
    {
        // Asked rather than assumed: nothing in a picture-track file settles karaoke vs. ad clip, so
        // the host's own answer for this file beats anything worked out from its name.
        var type = TypeOverrides.TryGetValue(path, out var chosen)
            ? chosen
            : FolderListings.TypeForFile(path, VideoIsKaraoke);

        // Half a song is not a row. A .cdg carries the words and no sound, so without the audio
        // beside it there is nothing to play — and imported anyway it reached the room as
        // silence, which is the one symptom that never points at its own cause.
        if (MediaFormats.IsGraphicsOnlyKaraoke(path) && FolderListings.FindKaraokeAudio(path) is null)
            return new FileCheck(type, NoAudioBeside: true, ZipRefusal: null);

        // A zip is a song only when it holds one flat pair; anything else is skipped the same way.
        return new FileCheck(type, NoAudioBeside: false, MediaFormats.IsKaraokeArchive(path) ? ZipRefusal(path) : null);
    }

    /// <summary>One step of one file, off the run's thread and given up on (as a <see cref="TimeoutException"/>,
    /// which counts the file failed) when it runs past <see cref="FileTimeout"/>.</summary>
    /// <remarks>A step given up on may still be running: it hands back a verdict and changes nothing of the
    /// run's own, so finishing late does no harm.</remarks>
    private Task<T> WithinFileTimeoutAsync<T>(Func<T> step, CancellationToken ct)
        => Task.Run(step, ct).WaitAsync(FileTimeout, _time, ct);

    /// <inheritdoc cref="WithinFileTimeoutAsync{T}(Func{T}, CancellationToken)"/>
    private Task<T> WithinFileTimeoutAsync<T>(Func<Task<T>> step, CancellationToken ct)
        => Task.Run(step, ct).WaitAsync(FileTimeout, _time, ct);

    private async Task RunImportAsync(IReadOnlyList<string> folders, List<string> chosen, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var activity = _analytics.StartActivity(AnalyticActivities.ImportBatch);

        // Every file of a folder is paired against one listing of it, the probe's ask included.
        using var listings = FolderListings.Share(ReadFolder);

        try
        {
            var paths = await FindAsync(folders, chosen, ct);
            activity.SetTag("total_files", paths.Count);
            await CheckAndImportAsync(paths, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unhandled error in import background task");
        }
        finally
        {
            _analytics.RecordImportDuration(sw.Elapsed.TotalMilliseconds);
            CurrentFilePath = null;
            AnnounceLibraryChangedIfPending();

            // Disposing the field (rather than this captured instance) risks tearing down a fresh
            // CTS a concurrent StartAsync already installed; nulling it unconditionally would then
            // strand that run with no token source at all. Under the start lock, so neither a
            // StartAsync nor a Cancel sees the teardown half done.
            lock (_startLock)
            {
                cts.Dispose();
                if (ReferenceEquals(_cts, cts))
                    _cts = null;
                Phase = ImportPhase.Finding;
                State = ImportState.Idle;
            }

            _broker.Announce(new MediaImportChanged());
        }
    }

    /// <summary>The first phase: walks the chosen folders, adds the files chosen directly and sets aside
    /// the audio half of each karaoke pair, announcing the count as it grows.</summary>
    private async Task<List<string>> FindAsync(
        IReadOnlyList<string> folders, List<string> chosen, CancellationToken ct)
    {
        var paths = chosen;

        if (folders.Count > 0)
        {
            var extensions = SupportedExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var walk = await _walker.WalkAsync(folders, extensions, found =>
            {
                FoundCount = chosen.Count + found;
                AnnounceThrottled();
            }, ct);

            // The walk's own reads are the run's listings: no folder is read twice.
            if (walk.Listings is { } listings)
                FolderListings.Current?.Keep(listings);

            // A folder and a file picked inside it name the same path; the comparer is the one
            // the library matches paths with.
            paths = [.. chosen.Concat(walk.Files).Distinct(PathComparer)];
            FoundCount = paths.Count;
            _broker.Announce(new MediaImportChanged());

            // Said rather than swallowed: "N imported" alone reads as the whole folder.
            if (walk.UnreadableFolders > 0)
            {
                var count = walk.UnreadableFolders;
                _flash.Show(
                    $"{count} folder{(count == 1 ? "" : "s")} could not be read and {(count == 1 ? "was" : "were")} skipped.",
                    FlashType.Warning);
            }
        }

        // Each folder is listed once to pair audio with graphics, through the run's listings (a folder
        // the walk read is not read again): a slow share is waited on off this thread, so Cancel is not
        // held up by it.
        return await Task.Run(() => WithoutPairedAudio(paths).ToList()).WaitAsync(ct);
    }

    /// <summary>The second and third phases, a batch at a time: each batch is checked against the library and
    /// then imported before the next is looked at, so the counter moves from the first batch and a cancel
    /// or failure keeps every row made so far.</summary>
    private async Task CheckAndImportAsync(List<string> paths, CancellationToken ct)
    {
        TotalCount = paths.Count;
        CheckedCount = 0;
        Phase = ImportPhase.Checking;
        _broker.Announce(new MediaImportChanged());

        await MeasureUnsizedLibraryRowsAsync(ct);

        var known = new KnownContent();
        var skipped = 0;

        foreach (var batch in paths.Chunk(CheckBatchSize))
        {
            ct.ThrowIfCancellationRequested();

            var toImport = await CheckBatchAsync(batch, known, ct);

            var setAside = batch.Length - toImport.Count;
            if (setAside > 0)
            {
                skipped += setAside;
                _analytics.RecordImportFilesProcessed(setAside, "skipped");
            }

            CheckedCount += batch.Length;

            // Until something is to be imported the total stays what is being checked, so "300 / 10000"
            // does not shrink under the reader; after that it is what will be imported.
            if (toImport.Count > 0)
                Phase = ImportPhase.Importing;
            if (Phase == ImportPhase.Importing)
                TotalCount = paths.Count - skipped;
            AnnounceThrottled();

            await ImportBatchAsync(toImport, ct);
        }
    }

    /// <summary>Sets aside the files the library already holds. A failure here is never a reason to stop: the
    /// files it could not judge go on to the import, which reports each one's real failure.</summary>
    private async Task<List<ImportCandidate>> CheckBatchAsync(string[] batch, KnownContent known, CancellationToken ct)
    {
        IReadOnlyCollection<string> unseen = batch;
        try
        {
            var existing = await _repository.GetExistingFilePathsAsync(batch);
            unseen = [.. batch.Where(p => !existing.Contains(p))];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Could not check {Count} files against the library by path; importing them unchecked", batch.Length);
        }

        try
        {
            return await FilterKnownContentAsync(unseen, known, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Could not check {Count} files against the library by content; importing them unchecked", unseen.Count);
            return [.. unseen.Select(path => new ImportCandidate(path, null, null, null))];
        }
    }

    /// <summary>Drops files already in the library; a size collision pays for a sampled hash.</summary>
    private async Task<List<ImportCandidate>> FilterKnownContentAsync(
        IReadOnlyCollection<string> paths, KnownContent known, CancellationToken ct)
    {
        // A stat on a network drive can sit for minutes on a dropped share: it runs off this thread and is
        // abandoned on cancel.
        var sizes = await Task.Run(() => MeasureSizes(paths, ct)).WaitAsync(ct);

        // Only sizes this run has not met yet: the rest are already in the buckets, along with the files
        // accepted from earlier batches, so identical files in different batches still meet. Marked met
        // only once the library has answered, so a failed lookup is asked again by the next batch.
        var unmet = sizes.Values.Distinct().Where(size => !known.LoadedSizes.Contains(size)).ToList();
        foreach (var row in await _repository.GetByFileSizesAsync(unmet))
        {
            BucketFor(known.Buckets, row.FileSize!.Value).Add(
                new Fingerprint(row.FilePath, row) { Sampled = row.SampledHash, Full = row.ContentHash });
        }

        known.LoadedSizes.UnionWith(unmet);

        var accepted = new List<ImportCandidate>(paths.Count);
        var updatedRows = new HashSet<Media>();

        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();

            if (!sizes.TryGetValue(path, out var size))
            {
                // Unreadable right now. Let the import run and report the real failure.
                accepted.Add(new ImportCandidate(path, null, null, null));
                continue;
            }

            // The incoming file joins its own bucket once accepted, so two identical files inside
            // one selection dedup against each other and not just against the library.
            var bucket = BucketFor(known.Buckets, size);
            var incoming = new Fingerprint(path, Row: null);

            bool matched;
            try
            {
                matched = await MatchesKnownContentWithinFileTimeoutAsync(incoming, bucket, updatedRows, ct);
            }
            catch (TimeoutException)
            {
                // Not judged, so not a verdict on the file: it goes on to the import, which gives up on it
                // in its own time if it is still stuck.
                Logger.LogWarning("Could not compare {FilePath} with the library in time; importing it unchecked", path);
                accepted.Add(new ImportCandidate(path, size, null, null));
                continue;
            }

            if (matched)
                continue;

            bucket.Add(incoming);
            accepted.Add(new ImportCandidate(path, size, incoming.Sampled, incoming.Full));
        }

        // The hashes worked out for library rows are kept to save the work next time; failing to keep
        // them changes no verdict already made.
        List<Media> toKeep;
        lock (updatedRows)
            toKeep = [.. updatedRows];

        try
        {
            await _repository.UpdateFingerprintsAsync(toKeep);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Could not keep the hashes of {Count} library files; they are worked out again next time", toKeep.Count);
        }

        return accepted;
    }

    private Dictionary<string, long> MeasureSizes(IEnumerable<string> paths, CancellationToken ct)
    {
        var sizes = new Dictionary<string, long>();
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (_fingerprints.TryGetSize(path) is { } size)
                    sizes[path] = size;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Left out like any unreadable file: the import reports it.
                Logger.LogDebug(ex, "Could not measure {FilePath}", path);
            }
        }

        return sizes;
    }

    /// <summary>The content check of one file, off the run's thread and under the file's time limit, like
    /// the import's own steps: a hash of a file on a dropped share can stall for minutes.</summary>
    /// <remarks>Given up on, the check is told to stop, and compares against its own copy of the bucket, so
    /// finishing late changes nothing the run is still using (a library row's hash it worked out is still
    /// that row's, and is kept under a lock).</remarks>
    /// <exception cref="TimeoutException">The check ran past <see cref="FileTimeout"/>.</exception>
    private async Task<bool> MatchesKnownContentWithinFileTimeoutAsync(
        Fingerprint incoming, List<Fingerprint> bucket, HashSet<Media> updatedRows, CancellationToken ct)
    {
        // Nothing to compare against, so leave the hash to the import itself. Same total work either way,
        // but filtering a large fresh library does no file I/O, so progress starts moving immediately.
        if (bucket.Count == 0)
            return false;

        using var abandon = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Fingerprint[] compared = [.. bucket];

        try
        {
            return await Task.Run(() => MatchesKnownContentAsync(incoming, compared, updatedRows, abandon.Token), abandon.Token)
                .WaitAsync(FileTimeout, _time, ct);
        }
        catch (TimeoutException)
        {
            await abandon.CancelAsync();
            throw;
        }
    }

    private async Task<bool> MatchesKnownContentAsync(
        Fingerprint incoming, IReadOnlyList<Fingerprint> bucket, HashSet<Media> updatedRows, CancellationToken ct)
    {
        incoming.Sampled = await _fingerprints.ComputeSampledHashAsync(incoming.FilePath, ct);
        if (incoming.Sampled is null)
            return false;

        foreach (var known in bucket)
        {
            ct.ThrowIfCancellationRequested();

            if (known.Sampled is null && !await FillAsync(
                known, updatedRows, _fingerprints.ComputeSampledHashAsync,
                (fp, hash) => fp.Sampled = hash, (row, hash) => row.SampledHash = hash, ct))
                continue;

            if (known.Sampled != incoming.Sampled)
                continue;

            incoming.Full ??= await _fingerprints.ComputeFullHashAsync(incoming.FilePath, ct);
            if (incoming.Full is null)
                return false;

            if (known.Full is null && !await FillAsync(
                known, updatedRows, _fingerprints.ComputeFullHashAsync,
                (fp, hash) => fp.Full = hash, (row, hash) => row.ContentHash = hash, ct))
                continue;

            if (known.Full != incoming.Full)
                continue;

            Logger.LogInformation(
                "Skipping {FilePath}: identical to {ExistingFilePath} already in the library",
                incoming.FilePath, known.FilePath);
            return true;
        }

        return false;
    }

    /// <summary>Computes whichever tier of hash is missing and stamps it on both the in-memory
    /// fingerprint and the library row it came from, one caller for the sampled and full tiers.</summary>
    private static async Task<bool> FillAsync(
        Fingerprint known,
        HashSet<Media> updatedRows,
        Func<string, CancellationToken, Task<string?>> hasher,
        Action<Fingerprint, string> setOnFingerprint,
        Action<Media, string> setOnRow,
        CancellationToken ct)
    {
        var hash = await hasher(known.FilePath, ct);
        if (hash is null)
            return false;

        // A check given up on while hashing writes nothing.
        ct.ThrowIfCancellationRequested();

        setOnFingerprint(known, hash);

        if (known.Row is not null)
        {
            setOnRow(known.Row, hash);
            lock (updatedRows)
                updatedRows.Add(known.Row);
        }

        return true;
    }

    // MIGRATION: media rows with no FileSize (imported before content dedup, 2.0.0) -> measured size;
    //   remove when no supported update path starts before 2.0.0
    /// <summary>Gives pre-dedup rows a size to match on; a missing file is left alone, not marked.</summary>
    private async Task MeasureUnsizedLibraryRowsAsync(CancellationToken ct)
    {
        try
        {
            var unsized = await _repository.GetWithoutFileSizeAsync();
            if (unsized.Count == 0)
                return;

            var sizes = await Task.Run(() => MeasureSizes(unsized.Select(row => row.FilePath), ct)).WaitAsync(ct);

            var measured = new List<Media>(unsized.Count);
            foreach (var row in unsized)
            {
                if (!sizes.TryGetValue(row.FilePath, out var size))
                    continue;

                row.FileSize = size;
                measured.Add(row);
            }

            if (measured.Count == 0)
                return;

            await _repository.UpdateFingerprintsAsync(measured);
            Logger.LogInformation("Measured {Count} library file(s) that predate content dedup", measured.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Those rows only lose a size to match on; the import is not worth stopping for them.
            Logger.LogWarning(ex, "Could not measure the library files that predate content dedup");
        }
    }

    private static List<Fingerprint> BucketFor(Dictionary<long, List<Fingerprint>> buckets, long size)
    {
        if (!buckets.TryGetValue(size, out var bucket))
            buckets[size] = bucket = [];

        return bucket;
    }

    private async Task ImportBatchAsync(IReadOnlyList<ImportCandidate> toImport, CancellationToken ct)
    {
        foreach (var candidate in toImport)
        {
            if (ct.IsCancellationRequested)
                break;

            CurrentFilePath = candidate.Path;
            AnnounceThrottled();

            await ImportOneFileAsync(candidate, ct);

            AnnounceThrottled();
        }
    }

    /// <summary>What a run has met so far, by size, so every batch compares against the library and against
    /// the files accepted before it.</summary>
    private sealed class KnownContent
    {
        public Dictionary<long, List<Fingerprint>> Buckets { get; } = [];
        public HashSet<long> LoadedSizes { get; } = [];
    }

    private sealed record ImportCandidate(string Path, long? Size, string? SampledHash, string? ContentHash);

    /// <summary>What a file's checks found: its type, and why it is not a song, if it is not.</summary>
    private sealed record FileCheck(MediaType Type, bool NoAudioBeside, KHostException? ZipRefusal);

    /// <summary>A files hashes, filled in on demand. Row is null for a file being imported.</summary>
    private sealed record Fingerprint(string FilePath, Media? Row)
    {
        public string? Sampled { get; set; }
        public string? Full { get; set; }
    }

    private static class AnalyticActivities
    {
        public const string ImportBatch = "media.import.batch";
    }
}
