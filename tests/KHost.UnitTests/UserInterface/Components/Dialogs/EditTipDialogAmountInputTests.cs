using Bunit;
using KHost.Abstractions.Models;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The amount field is driven by a JS module the dialog imports on first render.</summary>
public class EditTipDialogAmountInputTests : BunitContext
{
    private readonly KHostTestServices _services;
    private readonly KHostUser _ada = new() { Id = Guid.NewGuid(), Name = "Ada" };

    public EditTipDialogAmountInputTests()
    {
        _services = this.AddKHostTestDefaults();
    }

    /// <summary>The singer's read can finish before the import does, and the render it causes
    /// must not reach for a module that is not there yet.</summary>
    [Fact]
    public void TheSingerArrivingBeforeTheModule_PushesTheAmountOnceTheModuleIsIn()
    {
        var read = new TaskCompletionSource<KHostUser?>();
        _services.Users.ReadAsync(_ada.Id).Returns(read.Task);
        var import = new TaskCompletionSource<IJSObjectReference>();
        var module = new RecordingModule();
        Services.AddSingleton<IJSRuntime>(new PendingImportRuntime(import.Task));

        var cut = Render<EditTipDialog>(ps => ps
            .Add(d => d.IsOpen, true)
            .Add(d => d.Tip, new Tip { Id = Guid.NewGuid(), UserId = _ada.Id, AmountInCents = 500 }));

        cut.InvokeAsync(() => read.SetResult(_ada));
        cut.InvokeAsync(() => import.SetResult(module));

        cut.WaitForAssertion(() => Assert.Contains(module.Calls, call =>
            call.Identifier == "setValue" && call.Args?.Contains(500) == true));
    }

    /// <summary>Answers the import with a task the test completes; bunit's own interop answers
    /// a module import at once.</summary>
    private sealed class PendingImportRuntime(Task<IJSObjectReference> import) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => identifier == "import" ? new ValueTask<TValue>((Task<TValue>)(object)import) : default;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => InvokeAsync<TValue>(identifier, args);
    }

    /// <summary>The currency module: records what it is asked, and hands back a handle from init.</summary>
    private sealed class RecordingModule : IJSObjectReference
    {
        private readonly List<(string Identifier, object?[]? Args)> _calls = [];

        public IReadOnlyList<(string Identifier, object?[]? Args)> Calls
        {
            get { lock (_calls) return [.. _calls]; }
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            lock (_calls) _calls.Add((identifier, args));

            return identifier == "init"
                ? new ValueTask<TValue>((TValue)(object)new RecordingModule())
                : default;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => default;
    }
}
