using System.Reflection;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

public class MediaImportServiceTests
{
    private readonly IMediaFileParsingService _parser = Substitute.For<IMediaFileParsingService>();
    private readonly IMediaRepository _repository = Substitute.For<IMediaRepository>();
    private readonly IMediaFingerprintService _fingerprints = Substitute.For<IMediaFingerprintService>();
    private readonly IAnalyticsService _analytics = Substitute.For<IAnalyticsService>();
    private readonly IPluginRegistry _plugins = Substitute.For<IPluginRegistry>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly FakeTimeProvider _time = new();
    private readonly IFFmpegService _ffmpeg = Substitute.For<IFFmpegService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly IMediaFolderWalker _walker = Substitute.For<IMediaFolderWalker>();
    private readonly MediaImportService _service;

    public MediaImportServiceTests()
    {
        _plugins.Plugins.Returns((IReadOnlyList<DiscoveredPlugin>)[]);
        _ffmpeg.Locate(FFmpegTool.FFprobe).Returns("/tools/ffprobe");

        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
            .Returns(new HashSet<string>());
        _repository.GetByFileSizesAsync(Arg.Any<IEnumerable<long>>())
            .Returns((IReadOnlyList<Media>)[]);
        _repository.GetWithoutFileSizeAsync()
            .Returns((IReadOnlyList<Media>)[]);
        _analytics.StartActivity(Arg.Any<string>())
            .Returns(Substitute.For<IAnalyticsActivity>());
        _service = new MediaImportService(
            NullLogger<MediaImportService>.Instance,
            _parser,
            _repository,
            _fingerprints,
            _analytics,
            _plugins,
            _ffmpeg,
            _flash,
            _broker,
            _walker,
            _time);
    }

    /// <summary>Without ffprobe every row imports with no length or tags; the host hears it once.</summary>
    [Fact]
    public async Task StartAsync_FfprobeMissing_SaysSoOncePerRun()
    {
        _ffmpeg.Locate(FFmpegTool.FFprobe).Returns((string?)null);

        await _service.StartAsync(["/room/a.mp3", "/room/b.mp3"]);

        _flash.Received(1).Show(Arg.Is<string>(text => text.Contains("FFprobe is missing")), FlashType.Warning);
    }

    [Fact]
    public async Task StartAsync_FfprobeFound_SaysNothing()
    {
        await _service.StartAsync(["/room/a.mp3"]);

        _flash.DidNotReceive().Show(Arg.Any<string>(), Arg.Any<FlashType>());
    }

    [Fact]
    public async Task StartAsync_DoesNothing_WhenPathListIsEmpty()
    {
        await _service.StartAsync([]);

        Assert.Equal(ImportState.Idle, _service.State);
        await _repository.DidNotReceive().GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>());
    }

    /// <summary>Mistyping a still or ad as karaoke gives it a fallback artist in song search.</summary>
    [Theory]
    [InlineData("/room/venue-card.jpg", MediaType.Image)]
    [InlineData("/room/free-fallin.mp3", MediaType.Audio)]
    [InlineData("/room/livin-on-a-prayer.mp4", MediaType.Karaoke)]
    public async Task StartAsync_ImportsEachFileAsWhatItIs(string path, MediaType expected)
    {
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(new Media { FilePath = path, Title = "A" });

        await _service.StartAsync([path]);
        await WaitForIdleAsync();

        await _parser.Received(1).LoadAndParseAsync(path, expected);
    }

    /// <summary>Video and ad share formats; a per-file answer beats the name-derived one.</summary>
    [Fact]
    public async Task StartAsync_TheHostAnsweredForThisFile_UsesThatRatherThanTheBatchAnswer()
    {
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(new Media { FilePath = "/room/spot.mp4", Title = "A" });

        _service.VideoIsKaraoke = true;
        _service.TypeOverrides["/room/spot.mp4"] = MediaType.Video;

        await _service.StartAsync(["/room/spot.mp4"]);
        await WaitForIdleAsync();

        await _parser.Received(1).LoadAndParseAsync("/room/spot.mp4", MediaType.Video);
    }

    /// <summary>The batch answer still decides every file the host did not speak for.</summary>
    [Fact]
    public async Task StartAsync_TheHostSaidTheseAreAds_TypesVideoThatWay()
    {
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(new Media { FilePath = "/room/spot.mp4", Title = "A" });

        _service.VideoIsKaraoke = false;

        await _service.StartAsync(["/room/spot.mp4"]);
        await WaitForIdleAsync();

        await _parser.Received(1).LoadAndParseAsync("/room/spot.mp4", MediaType.Video);
    }

    [Fact]
    public async Task StartAsync_SetsRunningState_ThenIdleWhenDone()
    {
        _parser.LoadAndParseAsync(Arg.Any<string>())
            .Returns(new Media { FilePath = "/a.mp4", Title = "A" });

        await _service.StartAsync(["/a.mp4"]);
        await WaitForIdleAsync();

        Assert.Equal(ImportState.Idle, _service.State);
    }

    [Fact]
    public async Task Cancel_SetsCancelingState()
    {
        var tcs = new TaskCompletionSource<Media>();
        _parser.LoadAndParseAsync(Arg.Any<string>()).Returns(_ => tcs.Task);

        await _service.StartAsync(["/a.mp4", "/b.mp4"]);

        _service.Cancel();

        Assert.Equal(ImportState.Cancelling, _service.State);
        tcs.SetResult(new Media { FilePath = "/a.mp4", Title = "A" });
        await WaitForIdleAsync();
    }

    /// <summary>A run that ends keeps its figures for the console to report, and its phase is back to
    /// Finding, as the contract says it is while idle.</summary>
    [Fact]
    public async Task ARunThatEnds_KeepsItsCounts_AndIsBackToFinding()
    {
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(call => new Media { FilePath = call.Arg<string>(), Title = "A" });

        await _service.StartAsync(["/a.mp4", "/b.mp4"]);
        await WaitForIdleAsync();

        Assert.Equal(ImportPhase.Finding, _service.Phase);
        Assert.Equal(2, _service.CheckedCount);
        Assert.Equal(2, _service.TotalCount);
        Assert.Equal(2, _service.ImportedCount);
        Assert.Equal(0, _service.FailedCount);
        Assert.Null(_service.CurrentFilePath);
    }

    /// <summary>A canceled run keeps the rows it made and their count, and its phase is back to Finding.</summary>
    [Fact]
    public async Task ARunThatIsCanceled_KeepsWhatItImported_AndIsBackToFinding()
    {
        // Held in the save, which a cancel cannot interrupt, so the first file lands and the second never starts.
        var save = new TaskCompletionSource<Media>();
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(call => new Media { FilePath = call.Arg<string>(), Title = "A" });
        _repository.CreateAsync(Arg.Any<Media>()).Returns(_ => save.Task);

        await _service.StartAsync(["/a.mp4", "/b.mp4"]);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_repository.ReceivedCalls().All(call => call.GetMethodInfo().Name != nameof(IMediaRepository.CreateAsync))
               && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        _service.Cancel();
        save.SetResult(new Media { FilePath = "/a.mp4", Title = "A" });
        await WaitForIdleAsync();

        Assert.Equal(ImportPhase.Finding, _service.Phase);
        Assert.Equal(1, _service.ImportedCount);
        Assert.Equal(2, _service.CheckedCount);
        Assert.Null(_service.CurrentFilePath);
        await _parser.DidNotReceive().LoadAndParseAsync("/b.mp4", Arg.Any<MediaType>());
    }

    /// <summary>Pairing runs inside the run, so a selection of only the audio half of a pair starts a
    /// run that imports nothing.</summary>
    [Fact]
    public async Task StartAsync_OnlyTheAudioHalfOfAPair_StartsARunThatImportsNothing()
    {
        var folder = Directory.CreateTempSubdirectory("khost-import-pair-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "song.cdg"), "g");
            var audio = Path.Combine(folder.FullName, "song.mp3");
            File.WriteAllText(audio, "a");

            // Held before the end, so the run is seen running.
            var measure = new TaskCompletionSource<IReadOnlyList<Media>>();
            _repository.GetWithoutFileSizeAsync().Returns(measure.Task);

            await _service.StartAsync([audio]);
            Assert.Equal(ImportState.Running, _service.State);
            measure.SetResult([]);
            await WaitForIdleAsync();

            Assert.Equal(0, _service.ImportedCount);
            Assert.Equal(0, _service.FailedCount);
            await _parser.DidNotReceiveWithAnyArgs().LoadAndParseAsync(default!, default);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>The bug this exists for: the finally block used to set Idle, then dispose and null
    /// the field unconditionally, so a StartAsync that raced into the gap had its brand-new CTS
    /// disposed and its own field entry wiped out from under it. The field is poked directly to
    /// stand in for that race, since the real one is a same-instant multi-thread race with no seam
    /// to trigger deterministically.</summary>
    [Fact]
    public async Task RunImportAsync_LeavesANewerCts_WhenAStartAsyncRacedTheCleanup()
    {
        var tcs = new TaskCompletionSource<Media>();
        _parser.LoadAndParseAsync(Arg.Any<string>()).Returns(_ => tcs.Task);

        await _service.StartAsync(["/a.mp4"]);

        var ctsField = typeof(MediaImportService)
            .GetField("_cts", BindingFlags.NonPublic | BindingFlags.Instance)!;
        using var impostor = new CancellationTokenSource();
        ctsField.SetValue(_service, impostor);

        tcs.SetResult(new Media { FilePath = "/a.mp4", Title = "A" });
        await WaitForIdleAsync();

        // Left alone: not disposed (Cancel would throw ObjectDisposedException otherwise), and
        // not nulled out from under whichever run actually owns it.
        Assert.Same(impostor, ctsField.GetValue(_service));
        impostor.Cancel();
    }

    /// <summary>A second run started over one still canceling had its state set to Idle by the first
    /// one's ending while it was still importing.</summary>
    [Fact]
    public async Task StartAsync_WhileTheLastImportIsCanceling_StartsNothing()
    {
        // Held in the save, which a cancel cannot interrupt: the run stays Cancelling until it returns.
        var tcs = new TaskCompletionSource<Media>();
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(new Media { FilePath = "/a.mp4", Title = "A" });
        _repository.CreateAsync(Arg.Any<Media>()).Returns(_ => tcs.Task);

        await _service.StartAsync(["/a.mp4"]);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_repository.ReceivedCalls().All(call => call.GetMethodInfo().Name != nameof(IMediaRepository.CreateAsync))
               && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        _service.Cancel();

        await _service.StartAsync(["/b.mp4"]);

        Assert.Equal(ImportState.Cancelling, _service.State);
        tcs.SetResult(new Media { FilePath = "/a.mp4", Title = "A" });
        await WaitForIdleAsync();
        await _parser.DidNotReceive().LoadAndParseAsync("/b.mp4", Arg.Any<MediaType>());
    }

    [Fact]
    public void Cancel_DoesNothing_WhenNotRunning()
    {
        _service.Cancel();

        Assert.Equal(ImportState.Idle, _service.State);
    }

    [Fact]
    public async Task RunImportAsync_ImportsAllFiles_WhenNoExistingFiles()
    {
        var paths = new List<string> { "/a.mp4", "/b.mp4" };
        _parser.LoadAndParseAsync(Arg.Any<string>())
            .Returns(args => new Media { FilePath = (string)args[0], Title = "T" });

        await _service.StartAsync(paths);
        await WaitForIdleAsync();

        Assert.Equal(2, _service.ImportedCount);
        Assert.Equal(0, _service.FailedCount);
    }

    [Fact]
    public async Task RunImportAsync_SkipsExistingPaths()
    {
        var paths = new List<string> { "/a.mp4", "/b.mp4" };
        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
            .Returns(new HashSet<string> { "/a.mp4" });
        _parser.LoadAndParseAsync("/b.mp4")
            .Returns(new Media { FilePath = "/b.mp4", Title = "B" });

        await _service.StartAsync(paths);
        await WaitForIdleAsync();

        Assert.Equal(1, _service.ImportedCount);
        await _parser.DidNotReceive().LoadAndParseAsync("/a.mp4");
    }

    [Fact]
    public async Task RunImportAsync_ContinuesAfterIndividualFileFailure()
    {
        var paths = new List<string> { "/bad.mp4", "/good.mp4" };
        _parser.LoadAndParseAsync("/bad.mp4")
            .Returns(Task.FromException<Media>(new InvalidOperationException("parse failed")));
        _parser.LoadAndParseAsync("/good.mp4")
            .Returns(new Media { FilePath = "/good.mp4", Title = "Good" });

        await _service.StartAsync(paths);
        await WaitForIdleAsync();

        Assert.Equal(1, _service.ImportedCount);
        Assert.Equal(1, _service.FailedCount);
        Assert.Equal(ImportState.Idle, _service.State);
    }

    [Fact]
    public async Task RunImportAsync_SkipsAFileWhoseBytesAreAlreadyInTheLibrary()
    {
        GivenLibrary(Row("/library/song.mp4", size: 100, sampled: "s", full: "f"));
        GivenFile("/new/copy.mp4", size: 100, sampled: "s", full: "f");

        await ImportAsync("/new/copy.mp4");

        Assert.Equal(0, _service.ImportedCount);
        await _parser.DidNotReceive().LoadAndParseAsync("/new/copy.mp4");
    }

    [Fact]
    public async Task RunImportAsync_ImportsAFile_WhenTheSampledHashCollidesButTheBytesDiffer()
    {
        GivenLibrary(Row("/library/song.mp4", size: 100, sampled: "s", full: "f"));
        GivenFile("/new/other.mp4", size: 100, sampled: "s", full: "DIFFERENT");
        GivenParsed("/new/other.mp4");

        await ImportAsync("/new/other.mp4");

        Assert.Equal(1, _service.ImportedCount);
    }

    [Fact]
    public async Task RunImportAsync_ImportsAFile_WhenNoLibraryRowSharesItsSize()
    {
        GivenLibrary(Row("/library/song.mp4", size: 100, sampled: "s", full: "f"));
        GivenFile("/new/other.mp4", size: 999, sampled: "s", full: "f");
        GivenParsed("/new/other.mp4");

        await ImportAsync("/new/other.mp4");

        Assert.Equal(1, _service.ImportedCount);

        // The size prefilter answered it, so the expensive tier never ran on either file.
        await _fingerprints.DidNotReceive().ComputeFullHashAsync("/new/other.mp4", Arg.Any<CancellationToken>());
        await _fingerprints.DidNotReceive().ComputeSampledHashAsync("/library/song.mp4", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunImportAsync_SkipsTheSecondOfTwoIdenticalFilesInOneSelection()
    {
        GivenFile("/new/a.mp4", size: 100, sampled: "s", full: "f");
        GivenFile("/new/b.mp4", size: 100, sampled: "s", full: "f");
        GivenParsed("/new/a.mp4");

        await ImportAsync("/new/a.mp4", "/new/b.mp4");

        Assert.Equal(1, _service.ImportedCount);
        await _parser.DidNotReceive().LoadAndParseAsync("/new/b.mp4");
    }

    [Fact]
    public async Task RunImportAsync_StampsTheSizeAndSampledHashOnTheImportedRow()
    {
        GivenFile("/new/song.mp4", size: 100, sampled: "s", full: "f");
        GivenParsed("/new/song.mp4");

        await ImportAsync("/new/song.mp4");

        await _repository.Received(1).CreateAsync(
            Arg.Is<Media>(m => m.FileSize == 100 && m.SampledHash == "s"));
    }

    // MIGRATION: test of MeasureUnsizedLibraryRowsAsync (rows imported before content dedup); remove with it (no supported update path before 2.0.0)
    [Fact]
    public async Task RunImportAsync_MeasuresLibraryRowsThatHaveNoSizeYet()
    {
        var unmeasured = Row("/library/old.mp4", size: null, sampled: null, full: null);
        _repository.GetWithoutFileSizeAsync().Returns((IReadOnlyList<Media>)[unmeasured]);
        _fingerprints.TryGetSize("/library/old.mp4").Returns(512);
        GivenFile("/new/song.mp4", size: 100, sampled: "s", full: "f");
        GivenParsed("/new/song.mp4");

        await ImportAsync("/new/song.mp4");

        Assert.Equal(512, unmeasured.FileSize);
        await _repository.Received().UpdateFingerprintsAsync(
            Arg.Is<IEnumerable<Media>>(rows => rows.Contains(unmeasured)));
    }

    [Fact]
    public async Task RunImportAsync_PersistsAHashItHadToComputeForAnExistingRow()
    {
        var row = Row("/library/song.mp4", size: 100, sampled: null, full: null);
        GivenLibrary(row);
        GivenFile("/library/song.mp4", size: 100, sampled: "s", full: "f");
        GivenFile("/new/copy.mp4", size: 100, sampled: "s", full: "f");

        await ImportAsync("/new/copy.mp4");

        Assert.Equal("s", row.SampledHash);
        Assert.Equal("f", row.ContentHash);
        await _repository.Received().UpdateFingerprintsAsync(
            Arg.Is<IEnumerable<Media>>(rows => rows.Contains(row)));
    }

    [Fact]
    public async Task RunImportAsync_ImportsAFileItCannotMeasure()
    {
        GivenLibrary(Row("/library/song.mp4", size: 100, sampled: "s", full: "f"));
        _fingerprints.TryGetSize("/new/unreadable.mp4").Returns((long?)null);
        GivenParsed("/new/unreadable.mp4");

        await ImportAsync("/new/unreadable.mp4");

        Assert.Equal(1, _service.ImportedCount);
    }

    private static Media Row(string path, long? size, string? sampled, string? full)
        => new() { FilePath = path, Title = "T", FileSize = size, SampledHash = sampled, ContentHash = full };

    private void GivenLibrary(params Media[] rows)
        => _repository.GetByFileSizesAsync(Arg.Any<IEnumerable<long>>())
            .Returns(call => (IReadOnlyList<Media>)rows
                .Where(r => r.FileSize is not null && call.Arg<IEnumerable<long>>().Contains(r.FileSize!.Value))
                .ToList());

    private void GivenFile(string path, long size, string sampled, string full)
    {
        _fingerprints.TryGetSize(path).Returns(size);
        _fingerprints.ComputeSampledHashAsync(path, Arg.Any<CancellationToken>()).Returns(sampled);
        _fingerprints.ComputeFullHashAsync(path, Arg.Any<CancellationToken>()).Returns(full);
    }

    private void GivenParsed(string path)
        => _parser.LoadAndParseAsync(path).Returns(_ => new Media { FilePath = path, Title = "T" });

    /// <summary>Every library panel re-reads on MediaLibraryChanged, so a folder of files must not
    /// announce it once per row.</summary>
    [Fact]
    public async Task StartAsync_ManyFiles_AnnouncesTheLibraryOnTheProgressThrottleAndOnceAfterTheLastRow()
    {
        const int files = 20;
        var events = new List<string>();
        void Record(string what) { lock (events) events.Add(what); }

        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(call => new Media { FilePath = call.Arg<string>(), Title = "T" });
        // Slow enough that the 250 ms progress throttle ticks mid-run, so its library announce is exercised.
        _repository.CreateAsync(Arg.Any<Media>()).Returns(call =>
        {
            _time.Advance(TimeSpan.FromMilliseconds(30));
            Record("row");
            return call.Arg<Media>();
        });
        using var library = _broker.Subscribe<MediaLibraryChanged>(_ => Record("library"));
        using var progress = _broker.Subscribe<MediaImportChanged>(_ => Record("progress"));

        await ImportAsync([.. Enumerable.Range(0, files).Select(i => $"/room/song{i}.mp4")]);

        List<string> seen;
        lock (events) seen = [.. events];
        var libraryAt = Enumerable.Range(0, seen.Count).Where(i => seen[i] == "library").ToList();

        Assert.Equal(files, seen.Count(e => e == "row"));
        Assert.InRange(libraryAt.Count, 2, files - 1);
        Assert.True(libraryAt[^1] > seen.LastIndexOf("row"), "the last library announce must follow the last row");
        Assert.All(libraryAt.SkipLast(1), i => Assert.Equal("progress", seen[i - 1]));
    }

    [Fact]
    public async Task StartAsync_ARunThatAddsNoRows_DoesNotAnnounceTheLibrary()
    {
        GivenParsed("/room/good.mp4");
        _parser.LoadAndParseAsync("/room/bad.mp4", Arg.Any<MediaType>())
            .Returns<Task<Media>>(_ => throw new InvalidDataException("unreadable"));
        await ImportAsync("/room/good.mp4");

        var announced = 0;
        using var library = _broker.Subscribe<MediaLibraryChanged>(_ => Interlocked.Increment(ref announced));
        await ImportAsync("/room/bad.mp4");

        Assert.Equal(1, _service.FailedCount);
        Assert.Equal(0, announced);
    }

    private async Task ImportAsync(params string[] paths)
    {
        await _service.StartAsync(paths);
        await WaitForIdleAsync();
    }

    /// <summary>The zip is the row, so a rescan finds its path already taken and skips it.</summary>
    [Fact]
    public async Task StartAsync_AZippedPair_IsOneKaraokeRowNamingTheZip_AndIsSkippedOnReimport()
    {
        var directory = Directory.CreateTempSubdirectory("khost-zipimport").FullName;

        try
        {
            var zip = KaraokeZipFixture.Write(directory, "Song.zip",
                ("Song.cdg", KaraokeZipFixture.Graphics), ("Song.mp3", KaraokeZipFixture.Audio));
            _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
                .Returns(call => new Media { FilePath = call.Arg<string>(), Title = "Song" });
            _service.VideoIsKaraoke = false;

            await _service.StartAsync([zip]);
            await WaitForIdleAsync();

            await _parser.Received(1).LoadAndParseAsync(zip, MediaType.Karaoke);
            await _repository.Received(1).CreateAsync(Arg.Is<Media>(m => m.FilePath == zip));
            Assert.Equal((1, 0), (_service.ImportedCount, _service.FailedCount));

            _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
                .Returns(new HashSet<string> { zip });
            _parser.ClearReceivedCalls();

            await _service.StartAsync([zip]);
            await WaitForIdleAsync();

            await _parser.DidNotReceiveWithAnyArgs().LoadAndParseAsync(default!, default);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>A zip that is not one song is half a song's cousin: skipped and counted failed.</summary>
    [Fact]
    public async Task StartAsync_AZipThatIsNotOneSong_IsCountedFailedAndNotParsed()
    {
        var directory = Directory.CreateTempSubdirectory("khost-zipimport").FullName;

        try
        {
            var zip = KaraokeZipFixture.Write(directory, "Song.zip",
                ("Song/Song.cdg", KaraokeZipFixture.Graphics), ("Song/Song.mp3", KaraokeZipFixture.Audio));

            await _service.StartAsync([zip]);
            await WaitForIdleAsync();

            Assert.Equal((0, 1), (_service.ImportedCount, _service.FailedCount));
            await _parser.DidNotReceiveWithAnyArgs().LoadAndParseAsync(default!, default);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void SupportedExtensions_IncludeTheZippedPair()
        => Assert.Contains(".zip", Build().SupportedExtensions);

    private async Task WaitForIdleAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_service.State != ImportState.Idle && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.Equal(ImportState.Idle, _service.State);
    }

    [Fact]
    public void SupportedExtensions_IncludeTheBuiltInFormats()
        => Assert.Superset(new HashSet<string> { ".mp4", ".mkv", ".cdg" }, Build().SupportedExtensions.ToHashSet());

    [Fact]
    public void SupportedExtensions_IncludeALoadedPluginsImportFormats()
    {
        var service = Build(Plugin(PluginStatus.Loaded, ".khv"));

        Assert.Contains(".khv", service.SupportedExtensions);
    }

    [Fact]
    public void SupportedExtensions_ExcludeAnUnloadedPluginsImportFormats()
    {
        var service = Build(Plugin(PluginStatus.Disabled, ".khv"));

        Assert.DoesNotContain(".khv", service.SupportedExtensions);
    }

    /// <summary>A plugin may hand back any casing, with or without a dot; all one extension.</summary>
    [Fact]
    public void SupportedExtensions_NormalizeAndDeduplicatePluginFormats()
    {
        var service = Build(Plugin(PluginStatus.Loaded, "KHV", "*.khv", ".Khv"));

        // Three spellings collapse to exactly one entry, lower-cased with a leading dot.
        var khv = service.SupportedExtensions
            .Where(extension => extension.Equals(".khv", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal([".khv"], khv);
    }

    private MediaImportService Build(params DiscoveredPlugin[] plugins)
    {
        var registry = Substitute.For<IPluginRegistry>();
        registry.Plugins.Returns(plugins);
        return new MediaImportService(
            NullLogger<MediaImportService>.Instance, _parser, _repository,
            _fingerprints, _analytics, registry, _ffmpeg, _flash, _broker, _walker);
    }

    private static DiscoveredPlugin Plugin(PluginStatus status, params string[] importFormats) => new()
    {
        Directory = "/plugins/x",
        Status = status,
        Manifest = new PluginManifest
        {
            Id = Guid.NewGuid(),
            Name = "X",
            Version = "1.0.0",
            EntryAssembly = "X.dll",
            ImportFormats = [.. importFormats],
        },
    };
}
