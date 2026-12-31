using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>A big library on a slow drive: the check against the library runs a batch at a time so the
/// counter moves within seconds, every row is saved as its file is read so a cancel or a failure keeps
/// what was done, and one file that cannot be read never ends the run.</summary>
public class MediaImportBatchTests
{
    private const int Batch = 100;

    private readonly IMediaFileParsingService _parser = Substitute.For<IMediaFileParsingService>();
    private readonly IMediaRepository _repository = Substitute.For<IMediaRepository>();
    private readonly IMediaFingerprintService _fingerprints = Substitute.For<IMediaFingerprintService>();
    private readonly FakeTimeProvider _time = new();
    private readonly MediaImportService _service;

    public MediaImportBatchTests()
    {
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns((IReadOnlyList<KHost.Abstractions.Models.Plugins.DiscoveredPlugin>)[]);
        var ffmpeg = Substitute.For<IFFmpegService>();
        ffmpeg.Locate(FFmpegTool.FFprobe).Returns("/tools/ffprobe");
        var analytics = Substitute.For<IAnalyticsService>();
        analytics.StartActivity(Arg.Any<string>()).Returns(Substitute.For<IAnalyticsActivity>());

        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>()).Returns(new HashSet<string>());
        _repository.GetByFileSizesAsync(Arg.Any<IEnumerable<long>>()).Returns((IReadOnlyList<Media>)[]);
        _repository.GetWithoutFileSizeAsync().Returns((IReadOnlyList<Media>)[]);
        // Every file its own size and content, as a library of different songs is.
        _fingerprints.TryGetSize(Arg.Any<string>()).Returns(call => (long)Math.Abs(call.Arg<string>().GetHashCode()));
        _fingerprints.ComputeSampledHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<string>());
        _fingerprints.ComputeFullHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<string>());
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(call => new Media { FilePath = call.Arg<string>(), Title = "A" });

        _service = new MediaImportService(
            NullLogger<MediaImportService>.Instance, _parser, _repository, _fingerprints, analytics,
            plugins, ffmpeg, Substitute.For<IFlashService>(),
            new MessageBroker(NullLogger<MessageBroker>.Instance), Substitute.For<IMediaFolderWalker>(), _time);
    }

    /// <summary>The first batch is imported before the second is even looked at, so a library that
    /// takes minutes to check is already filling up.</summary>
    [Fact]
    public async Task Import_StartsImportingAfterTheFirstBatchIsChecked_NotAfterTheLastOne()
    {
        var secondBatch = new TaskCompletionSource<HashSet<string>>();
        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
            .Returns(Task.FromResult(new HashSet<string>()), secondBatch.Task);

        await _service.StartAsync(Paths(250));

        await EventuallyAsync(() => _service.ImportedCount == Batch);
        Assert.Equal(ImportPhase.Importing, _service.Phase);
        Assert.Equal(Batch, _service.CheckedCount);

        secondBatch.SetResult([]);
        await EventuallyAsync(() => _service.State == ImportState.Idle);
        Assert.Equal(250, _service.ImportedCount);
        Assert.Equal(250, _service.CheckedCount);
    }

    [Fact]
    public async Task Import_WhileNothingNewHasBeenFoundYet_IsCheckingAndCountsHowFarItHasGot()
    {
        var all = Paths(250);
        var secondBatch = new TaskCompletionSource<HashSet<string>>();
        var asked = 0;
        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
            .Returns(call => ++asked == 2
                ? secondBatch.Task
                : Task.FromResult(call.Arg<IEnumerable<string>>().ToHashSet()));

        await _service.StartAsync(all);

        await EventuallyAsync(() => _service.CheckedCount == Batch);
        Assert.Equal(ImportPhase.Checking, _service.Phase);
        Assert.Equal(250, _service.TotalCount);
        Assert.Equal(0, _service.ImportedCount);

        secondBatch.SetResult([]);
        await EventuallyAsync(() => _service.State == ImportState.Idle);
    }

    /// <summary>The total moves down as files turn out to be in the library already, ending at what was
    /// really imported.</summary>
    [Fact]
    public async Task Import_FilesAlreadyInTheLibrary_AreLeftOutOfTheTotal()
    {
        var all = Paths(150);
        var known = all.Take(40).ToHashSet();
        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
            .Returns(call => call.Arg<IEnumerable<string>>().Where(known.Contains).ToHashSet());

        await _service.StartAsync(all);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(110, _service.ImportedCount);
        Assert.Equal(110, _service.TotalCount);
        Assert.Equal(150, _service.CheckedCount);
    }

    /// <summary>Ten thousand paths in one query was the slow, silent stretch (and a variable limit).</summary>
    [Fact]
    public async Task Import_AsksTheLibraryAboutOneBatchAtATime()
    {
        await _service.StartAsync(Paths(450));
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        var sizes = _repository.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IMediaRepository.GetExistingFilePathsAsync))
            .Select(call => ((IEnumerable<string>)call.GetArguments()[0]!).Count())
            .ToList();
        Assert.Equal([Batch, Batch, Batch, Batch, 50], sizes);
    }

    [Fact]
    public async Task Import_TwoIdenticalFilesInDifferentBatches_ImportOnlyTheFirst()
    {
        var all = Paths(150);
        // Same size, same content hash: everything collides, so only the first can pass.
        _fingerprints.TryGetSize(Arg.Any<string>()).Returns(1234L);
        _fingerprints.ComputeSampledHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("same");
        _fingerprints.ComputeFullHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("same");

        await _service.StartAsync(all);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(1, _service.ImportedCount);
    }

    /// <summary>Cancel in the check: a stat of a file on a dropped share can block for minutes, and the
    /// run must still end at once.</summary>
    [Fact]
    public async Task Cancel_WhileChecking_EndsTheRunEvenIfAFileStatIsStuck()
    {
        using var stuck = new ManualResetEventSlim();
        var reached = new TaskCompletionSource();
        _fingerprints.TryGetSize(Arg.Any<string>()).Returns(_ =>
        {
            reached.TrySetResult();
            stuck.Wait(TimeSpan.FromSeconds(30));
            return 1L;
        });

        try
        {
            await _service.StartAsync(Paths(250));
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ImportPhase.Checking, _service.Phase);

            _service.Cancel();

            await EventuallyAsync(() => _service.State == ImportState.Idle);
            await _parser.DidNotReceiveWithAnyArgs().LoadAndParseAsync(default!, default);
        }
        finally
        {
            stuck.Set();
        }
    }

    [Fact]
    public async Task Cancel_WhileImporting_KeepsEveryRowAlreadySaved()
    {
        var saved = 0;
        _repository.CreateAsync(Arg.Any<Media>()).Returns(call =>
        {
            if (Interlocked.Increment(ref saved) == 7)
                _service.Cancel();
            return Task.FromResult(call.Arg<Media>());
        });

        await _service.StartAsync(Paths(250));
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(7, saved);
        Assert.Equal(7, _service.ImportedCount);
        await _repository.DidNotReceive().DeleteAsync(Arg.Any<Guid>());
    }

    /// <summary>The row is written as each file is read, not at the end of a batch, so there is nothing a
    /// failure partway through can lose.</summary>
    [Fact]
    public async Task Import_SavesEachRowAsItsFileIsRead_NotAtTheEndOfABatch()
    {
        var parsedBeforeFirstSave = -1;
        var parsed = 0;
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>()).Returns(call =>
        {
            Interlocked.Increment(ref parsed);
            return new Media { FilePath = call.Arg<string>(), Title = "A" };
        });
        _repository.CreateAsync(Arg.Any<Media>()).Returns(call =>
        {
            Interlocked.CompareExchange(ref parsedBeforeFirstSave, parsed, -1);
            return Task.FromResult(call.Arg<Media>());
        });

        await _service.StartAsync(Paths(50));
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(1, parsedBeforeFirstSave);
    }

    [Fact]
    public async Task Import_AFileThatCannotBeRead_CountsAsFailedAndTheRestCarryOn()
    {
        var all = Paths(5);
        _parser.LoadAndParseAsync(all[1], Arg.Any<MediaType>())
            .Returns<Task<Media>>(_ => throw new IOException("The network name is no longer available."));

        await _service.StartAsync(all);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(4, _service.ImportedCount);
        Assert.Equal(1, _service.FailedCount);
    }

    [Fact]
    public async Task Import_AFileThatNeverAnswers_TimesOutAsFailedAndTheRestCarryOn()
    {
        var all = Paths(3);
        var hung = new TaskCompletionSource<Media>();
        _parser.LoadAndParseAsync(all[0], Arg.Any<MediaType>()).Returns(hung.Task);

        await _service.StartAsync(all);

        // The timeout's timer starts only after the parser call returns, so a single early Advance can land before
        // it exists and never fire. Small steps, capped at the old single jump, so a far longer timeout still fails.
        var advanced = TimeSpan.Zero;
        await EventuallyAsync(() =>
        {
            if (advanced < TimeSpan.FromMinutes(5))
            {
                _time.Advance(TimeSpan.FromSeconds(5));
                advanced += TimeSpan.FromSeconds(5);
            }

            return _service.State == ImportState.Idle;
        });

        Assert.Equal(2, _service.ImportedCount);
        Assert.Equal(1, _service.FailedCount);
    }

    /// <summary>The content check has the same time limit as the import's own steps: a file whose hash
    /// stalls is not judged, and goes on to the import, which reads it once it answers.</summary>
    [Fact]
    public async Task Import_AContentCheckThatNeverAnswers_SendsTheFileOnToTheImportAndTheRestCarryOn()
    {
        var all = Paths(3);
        // Every file the size of a library row, so each one's content is compared.
        _fingerprints.TryGetSize(Arg.Any<string>()).Returns(1234L);
        _repository.GetByFileSizesAsync(Arg.Any<IEnumerable<long>>())
            .Returns((IReadOnlyList<Media>)[new Media { FilePath = "/lib/other.mp4", Title = "Other", FileSize = 1234, SampledHash = "other", ContentHash = "other-full" }]);
        var hung = new TaskCompletionSource<string?>();
        _fingerprints.ComputeSampledHashAsync(all[0], Arg.Any<CancellationToken>())
            .Returns(hung.Task, Task.FromResult<string?>("first"));

        await _service.StartAsync(all);

        var advanced = TimeSpan.Zero;
        await EventuallyAsync(() =>
        {
            if (advanced < TimeSpan.FromMinutes(5))
            {
                _time.Advance(TimeSpan.FromSeconds(5));
                advanced += TimeSpan.FromSeconds(5);
            }

            return _service.State == ImportState.Idle;
        });

        Assert.Equal(3, _service.ImportedCount);
        Assert.Equal(0, _service.FailedCount);
    }

    /// <summary>A stat that throws (a dropped share) is not a verdict on the file: it goes on to the import,
    /// which reports the real failure.</summary>
    [Fact]
    public async Task Import_AStatThatThrows_DoesNotStopTheBatchBeingChecked()
    {
        var all = Paths(5);
        _fingerprints.TryGetSize(all[2]).Returns(_ => throw new IOException("share dropped"));

        await _service.StartAsync(all);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(5, _service.ImportedCount);
    }

    [Fact]
    public async Task Import_ALibraryLookupThatFailsForOneBatch_ImportsThatBatchAndCarriesOn()
    {
        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>())
            .Returns(
                _ => throw new InvalidOperationException("database is locked"),
                _ => new HashSet<string>());

        await _service.StartAsync(Paths(150));
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(150, _service.ImportedCount);
    }

    /// <summary>Saving the hashes worked out for library rows comes after every verdict is made; when
    /// that save fails, the verdicts still stand, so copies of one song are not imported as new rows.</summary>
    [Fact]
    public async Task Import_AHashSaveThatFails_StillSetsAsideTheCopies()
    {
        // A library row of the same size and other content, so its hashes are worked out and saved.
        _repository.GetByFileSizesAsync(Arg.Any<IEnumerable<long>>())
            .Returns((IReadOnlyList<Media>)[new Media { FilePath = "/lib/other.mp4", Title = "Other", FileSize = 1234 }]);
        _fingerprints.TryGetSize(Arg.Any<string>()).Returns(1234L);
        _fingerprints.ComputeSampledHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<string>() == "/lib/other.mp4" ? "other" : "same");
        _fingerprints.ComputeFullHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<string>() == "/lib/other.mp4" ? "other-full" : "same-full");
        _repository.UpdateFingerprintsAsync(Arg.Any<IEnumerable<Media>>())
            .Returns(_ => Task.FromException(new InvalidOperationException("database is locked")));

        await _service.StartAsync(["/nas/copy-1.mp4", "/nas/copy-2.mp4", "/nas/copy-3.mp4"]);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(1, _service.ImportedCount);
    }

    /// <summary>A size whose library lookup failed is asked about again by the next batch, so a copy
    /// of a library song there is still set aside.</summary>
    [Fact]
    public async Task Import_ASizeLookupThatFailsForOneBatch_IsAskedAgainByTheNext()
    {
        var all = Paths(Batch * 2);
        var copy = all[Batch];
        _fingerprints.TryGetSize(all[0]).Returns(777L);
        _fingerprints.TryGetSize(copy).Returns(777L);
        foreach (var path in (string[])[copy, "/lib/song.mp4"])
        {
            _fingerprints.ComputeSampledHashAsync(path, Arg.Any<CancellationToken>()).Returns("song");
            _fingerprints.ComputeFullHashAsync(path, Arg.Any<CancellationToken>()).Returns("song-full");
        }

        var song = new Media { FilePath = "/lib/song.mp4", Title = "Song", FileSize = 777 };
        _repository.GetByFileSizesAsync(Arg.Any<IEnumerable<long>>())
            .Returns(
                _ => throw new InvalidOperationException("database is locked"),
                call => call.Arg<IEnumerable<long>>().Contains(777L) ? [song] : []);

        await _service.StartAsync(all);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(Batch * 2 - 1, _service.ImportedCount);
        await _parser.DidNotReceive().LoadAndParseAsync(copy, Arg.Any<MediaType>());
    }

    private static List<string> Paths(int count)
        => [.. Enumerable.Range(0, count).Select(i => $"/nas/songs/song-{i:00000}.mp4")];

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition());
    }
}
