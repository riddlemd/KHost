using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.Domain.Services;

/// <summary>Choosing folders starts the run at once: the walk is its first phase, so a big or slow
/// library shows "finding" with a count and Cancel stops it, instead of the console sitting silent
/// before the importer has even started.</summary>
public class MediaImportFolderPhaseTests
{
    private readonly IMediaFileParsingService _parser = Substitute.For<IMediaFileParsingService>();
    private readonly IMediaRepository _repository = Substitute.For<IMediaRepository>();
    private readonly IMediaFingerprintService _fingerprints = Substitute.For<IMediaFingerprintService>();
    private readonly IFlashService _flash = Substitute.For<IFlashService>();
    private readonly IMediaFolderWalker _walker = Substitute.For<IMediaFolderWalker>();
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);
    private readonly MediaImportService _service;
    private int _announced;

    public MediaImportFolderPhaseTests()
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
        _parser.LoadAndParseAsync(Arg.Any<string>(), Arg.Any<MediaType>())
            .Returns(call => new Media { FilePath = call.Arg<string>(), Title = "A" });

        _broker.Subscribe<MediaImportChanged>(_ => Interlocked.Increment(ref _announced));

        _service = new MediaImportService(
            NullLogger<MediaImportService>.Instance, _parser, _repository, _fingerprints, analytics,
            plugins, ffmpeg, _flash, _broker, _walker);
    }

    [Fact]
    public async Task StartAsync_Folders_IsFindingFromTheMomentItStarts_AndCountsWhatTheWalkFinds()
    {
        var release = new TaskCompletionSource<MediaFolderWalk>();
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(call =>
            {
                call.ArgAt<Action<int>>(2)(3);
                return release.Task;
            });

        await _service.StartAsync(["/lib"], []);

        await EventuallyAsync(() => _service.FoundCount == 3);
        Assert.Equal(ImportState.Running, _service.State);
        Assert.Equal(ImportPhase.Finding, _service.Phase);
        Assert.True(_announced >= 2, "starting and the first count each announce");

        release.SetResult(new MediaFolderWalk([], 0));
        await EventuallyAsync(() => _service.State == ImportState.Idle);
    }

    [Fact]
    public async Task Cancel_WhileFinding_EndsTheRunBeforeAnythingIsImported()
    {
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(call => Task.Delay(Timeout.Infinite, call.ArgAt<CancellationToken>(3))
                .ContinueWith<MediaFolderWalk>(_ => throw new InvalidOperationException("unreachable")));

        await _service.StartAsync(["/lib"], []);
        await EventuallyAsync(() => _walker.ReceivedCalls().Any());
        _service.Cancel();

        await EventuallyAsync(() => _service.State == ImportState.Idle);
        await _parser.DidNotReceiveWithAnyArgs().LoadAndParseAsync(default!, default);
    }

    [Fact]
    public async Task StartAsync_Folders_ImportsTheFilesTheWalkFoundAndTheOnesChosenBesideThem()
    {
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(new MediaFolderWalk(["/lib/a.mp4", "/lib/b.mp4"], 0));

        await _service.StartAsync(["/lib"], ["/loose/c.mp4"]);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(3, _service.ImportedCount);
    }

    /// <summary>A file picked inside a folder that is picked too is one file, imported once.</summary>
    [Fact]
    public async Task StartAsync_AFileChosenInsideAChosenFolder_IsImportedOnce()
    {
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(new MediaFolderWalk(["/lib/a.mp4"], 0));

        await _service.StartAsync(["/lib"], ["/lib/a.mp4"]);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(1, _service.ImportedCount);
        await _parser.Received(1).LoadAndParseAsync("/lib/a.mp4", Arg.Any<MediaType>());
    }

    /// <summary>The walk runs after StartAsync returns, so it works from its own copy of the folders: a
    /// caller that changes its list afterwards changes nothing.</summary>
    [Fact]
    public async Task StartAsync_Folders_ACallerChangingItsListAfterwards_ChangesNothing()
    {
        IReadOnlyList<string>? walked = null;
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(call =>
            {
                walked = call.ArgAt<IReadOnlyList<string>>(0);
                return new MediaFolderWalk([], 0);
            });
        var folders = new List<string> { "/lib" };

        await _service.StartAsync(folders, []);
        folders.Clear();
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        Assert.Equal(["/lib"], walked!);
    }

    [Fact]
    public async Task StartAsync_Folders_OnlyLooksForWhatTheImporterAccepts()
    {
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(new MediaFolderWalk([], 0));

        await _service.StartAsync(["/lib"], []);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        await _walker.Received(1).WalkAsync(
            Arg.Is<IReadOnlyList<string>>(folders => folders.SequenceEqual(new[] { "/lib" })),
            Arg.Is<IReadOnlySet<string>>(extensions => extensions.Contains(".cdg") && extensions.Contains(".MP3")),
            Arg.Any<Action<int>>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartAsync_Folders_SaysHowManyFoldersCouldNotBeRead()
    {
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs(new MediaFolderWalk(["/lib/a.mp4"], 2));

        await _service.StartAsync(["/lib"], []);
        await EventuallyAsync(() => _service.State == ImportState.Idle);

        _flash.Received(1).Show(Arg.Is<string>(text => text.Contains("2 folders")), FlashType.Warning);
    }

    [Fact]
    public async Task StartAsync_Folders_AWalkThatFails_EndsTheRunInsteadOfLeavingItRunning()
    {
        _walker.WalkAsync(default!, default!, default!, default)
            .ReturnsForAnyArgs<Task<MediaFolderWalk>>(_ => throw new InvalidOperationException("boom"));

        await _service.StartAsync(["/lib"], []);

        await EventuallyAsync(() => _service.State == ImportState.Idle);
    }

    [Fact]
    public async Task StartAsync_NothingChosen_DoesNotStart()
    {
        await _service.StartAsync([], []);

        Assert.Equal(ImportState.Idle, _service.State);
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition());
    }
}
