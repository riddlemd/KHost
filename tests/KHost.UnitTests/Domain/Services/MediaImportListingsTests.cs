using System.Collections.Concurrent;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>An import reads each folder once, and never on its own thread: a listing of a folder on a
/// dropped share can hang for minutes, and Cancel and the per-file time limit must still work while it
/// does.</summary>
public class MediaImportListingsTests
{
    private readonly IMediaFileParsingService _parser = Substitute.For<IMediaFileParsingService>();
    private readonly IMediaRepository _repository = Substitute.For<IMediaRepository>();
    private readonly IMediaFingerprintService _fingerprints = Substitute.For<IMediaFingerprintService>();
    private readonly IPluginRegistry _plugins = Substitute.For<IPluginRegistry>();
    private readonly IFFmpegService _ffmpeg = Substitute.For<IFFmpegService>();
    private readonly IAnalyticsService _analytics = Substitute.For<IAnalyticsService>();
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentDictionary<string, int> _reads = new();

    public MediaImportListingsTests()
    {
        _plugins.Plugins.Returns((IReadOnlyList<KHost.Abstractions.Models.Plugins.DiscoveredPlugin>)[]);
        _ffmpeg.Locate(FFmpegTool.FFprobe).Returns("/tools/ffprobe");
        _analytics.StartActivity(Arg.Any<string>()).Returns(Substitute.For<IAnalyticsActivity>());

        _repository.GetExistingFilePathsAsync(Arg.Any<IEnumerable<string>>()).Returns(new HashSet<string>());
        _repository.GetByFileSizesAsync(Arg.Any<IEnumerable<long>>()).Returns((IReadOnlyList<Media>)[]);
        _repository.GetWithoutFileSizeAsync().Returns((IReadOnlyList<Media>)[]);
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(call => new Media { FilePath = call.Arg<string>(), Title = "A" });
    }

    /// <summary>The bug this exists for: the import step listed the file's folder on the run's own
    /// thread, so a canceled run stayed canceling until the share answered.</summary>
    [Fact]
    public async Task Cancel_WhileAFolderListingHangs_EndsTheRun()
    {
        using var stuck = new ManualResetEventSlim();
        var reached = new TaskCompletionSource();
        var service = Build(read: folder =>
        {
            reached.TrySetResult();
            stuck.Wait(TimeSpan.FromSeconds(30));
            return new FolderEntries([], []);
        });

        try
        {
            await service.StartAsync([Rooted("nas", "stuck", "a.mp4")]);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));

            service.Cancel();

            await EventuallyAsync(() => service.State == ImportState.Idle);
            await _parser.DidNotReceiveWithAnyArgs().LoadAndParseAsync(default!, default);
        }
        finally
        {
            stuck.Set();
        }
    }

    /// <summary>A folder that never answers costs its own files, like a stalled read or hash, and the
    /// run carries on with the rest.</summary>
    [Fact]
    public async Task Import_AFolderListingThatNeverAnswers_TimesOutAsFailedAndTheRestCarryOn()
    {
        using var stuck = new ManualResetEventSlim();
        var service = Build(read: folder =>
        {
            if (folder.EndsWith("stuck", StringComparison.Ordinal))
                stuck.Wait(TimeSpan.FromSeconds(30));
            return new FolderEntries([], []);
        });

        try
        {
            await service.StartAsync([Rooted("nas", "stuck", "a.mp4"), Rooted("nas", "ok", "b.mp4"), Rooted("nas", "ok", "c.mp4")]);

            // The time limit's timer starts only once the check is under way: small steps, capped.
            var advanced = TimeSpan.Zero;
            await EventuallyAsync(() =>
            {
                if (advanced < TimeSpan.FromMinutes(5))
                {
                    _time.Advance(TimeSpan.FromSeconds(5));
                    advanced += TimeSpan.FromSeconds(5);
                }

                return service.State == ImportState.Idle;
            });

            Assert.Equal(2, service.ImportedCount);
            Assert.Equal(1, service.FailedCount);
            await _parser.DidNotReceive().LoadAndParseAsync(Rooted("nas", "stuck", "a.mp4"), Arg.Any<MediaType>());
        }
        finally
        {
            stuck.Set();
        }
    }

    /// <summary>The walk, the pairing of audio with graphics, the import's checks and the probe all
    /// work from one read of each folder; a folder holding only files chosen on their own is read once
    /// too. Up to four reads per folder before.</summary>
    [Fact]
    public async Task AFolderImport_ReadsEachFolderOnce_AcrossTheWalkThePairingAndTheImport()
    {
        // Nowhere on disk, so a read that went around the run's listings would find nothing.
        var root = Path.Combine(Path.GetTempPath(), "khost-no-such-library-" + Guid.NewGuid().ToString("N"));
        var pairs = Path.Combine(root, "pairs");
        var music = Path.Combine(root, "music");
        var other = root + "-other";
        var loose = root + "-loose";
        var tree = new Dictionary<string, FolderEntries>
        {
            [root] = new([Path.Combine(root, "intro.mp4")], [pairs, music]),
            [pairs] = new([.. new[] { "one.cdg", "one.mp3", "two.cdg", "two.MP3", "notes.txt" }.Select(f => Path.Combine(pairs, f))], []),
            [music] = new([Path.Combine(music, "bed.mp3")], []),
            [other] = new([Path.Combine(other, "three.cdg"), Path.Combine(other, "three.mp3")], []),
            [loose] = new([Path.Combine(loose, "solo.mp4")], []),
        };
        FolderEntries Read(string folder) => tree.TryGetValue(folder, out var entries)
            ? entries
            : throw new DirectoryNotFoundException(folder);

        var service = Build(read: Read, walkFolders: true);

        await service.StartAsync(
            [root],
            [Path.Combine(other, "three.cdg"), Path.Combine(other, "three.mp3"), Path.Combine(loose, "solo.mp4")]);
        await EventuallyAsync(() => service.State == ImportState.Idle);

        var imported = _parser.ReceivedCalls().Select(call => (string)call.GetArguments()[0]!).Order().ToList();
        var expected = new[]
        {
            Path.Combine(root, "intro.mp4"), Path.Combine(pairs, "one.cdg"), Path.Combine(pairs, "two.cdg"),
            Path.Combine(music, "bed.mp3"), Path.Combine(other, "three.cdg"), Path.Combine(loose, "solo.mp4"),
        }.Order().ToList();
        Assert.Equal(expected, imported);
        Assert.Equal((6, 0), (service.ImportedCount, service.FailedCount));
        Assert.Equal(
            tree.Keys.Order().Select(folder => (folder, 1)),
            _reads.OrderBy(read => read.Key).Select(read => (read.Key, read.Value)));
    }

    /// <param name="walkFolders">A real walker, reading through the same counter, so every read of the
    /// run is seen.</param>
    private MediaImportService Build(Func<string, FolderEntries> read, bool walkFolders = false)
    {
        FolderEntries Counted(string folder)
        {
            _reads.AddOrUpdate(folder, 1, (_, count) => count + 1);
            return read(folder);
        }

        IMediaFolderWalker walker = walkFolders ? new MediaFolderWalker(Counted) : Substitute.For<IMediaFolderWalker>();

        return new MediaImportService(
            NullLogger<MediaImportService>.Instance, _parser, _repository, _fingerprints, _analytics,
            _plugins, _ffmpeg, Substitute.For<IFlashService>(),
            new MessageBroker(NullLogger<MessageBroker>.Instance), walker, _time)
        {
            ReadFolder = Counted,
        };
    }

    private static string Rooted(params string[] parts)
        => Path.Combine([Path.GetPathRoot(Path.GetTempPath())!, .. parts]);

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition());
    }
}
