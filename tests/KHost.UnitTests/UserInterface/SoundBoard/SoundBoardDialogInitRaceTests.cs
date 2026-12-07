using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Board = KHost.UserInterface.Models.SoundBoard;

namespace KHost.UnitTests.UserInterface.SoundBoards;

/// <summary>The board closes while sound-board.js's init is still answering: the handle that lands
/// afterwards must still be told to go, or its document key listener plays the old board's pads.</summary>
public class SoundBoardDialogInitRaceTests : BunitContext
{
    private readonly TaskCompletionSource<IJSObjectReference> _init = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly RecordingRef _module = new();
    private readonly RecordingRef _handle = new();

    public SoundBoardDialogInitRaceTests()
    {
        this.AddKHostTestDefaults();

        var boards = Substitute.For<ISoundBoardService>();
        boards.LoadAsync().Returns(_ => new Board());
        var plugins = Substitute.For<IPluginsService>();
        plugins.Plugins.Returns([]);
        var uploader = Substitute.For<IMediaUploader>();
        uploader.ExtensionsFor(Arg.Any<IEnumerable<MediaType>>()).Returns([".mp3"]);

        _module.OnInit = _init.Task;
        Services.AddSingleton(boards);
        Services.AddSingleton(plugins);
        Services.AddSingleton(uploader);
        Services.AddSingleton<IJSRuntime>(new ImportAnswersAtOnce(_module));
    }

    [Fact]
    public async Task ClosedWhileInitIsInFlight_TheLateHandleIsStillDisposed()
    {
        var cut = Render<SoundBoardDialog>(p => p.Add(d => d.IsOpen, true));
        cut.WaitForAssertion(() => Assert.Contains("init", _module.Calls));

        await DisposeComponentsAsync();
        _init.SetResult(_handle);
        SpinWait.SpinUntil(() => _handle.Disposals > 0, TimeSpan.FromSeconds(5));

        Assert.Equal(1, _module.Disposals);
        Assert.Contains("dispose", _handle.Calls);
        Assert.Equal(1, _handle.Disposals);
    }

    private sealed class ImportAnswersAtOnce(IJSObjectReference module) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => identifier == "import" ? ValueTask.FromResult((TValue)module) : ValueTask.FromResult(default(TValue)!);
    }

    private sealed class RecordingRef : IJSObjectReference
    {
        private int _disposals;

        public List<string> Calls { get; } = [];
        public int Disposals => Volatile.Read(ref _disposals);
        public Task<IJSObjectReference>? OnInit { get; set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            lock (Calls) Calls.Add(identifier);
            if (identifier == "init" && OnInit is not null)
                return (TValue)await OnInit;
            return default!;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposals);
            return ValueTask.CompletedTask;
        }
    }
}
