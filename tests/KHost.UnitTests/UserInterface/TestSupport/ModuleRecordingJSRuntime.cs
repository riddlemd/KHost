using Microsoft.JSInterop;

namespace KHost.UnitTests.UserInterface;

/// <summary>A JS runtime that hands every <c>import</c> its own module and records whether each was
/// disposed, for a test that a component lets go of the scripts it imported. Every other call
/// answers with the type's default.</summary>
internal sealed class ModuleRecordingJSRuntime : IJSRuntime
{
    public List<RecordingModule> Modules { get; } = [];

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        if (identifier != "import")
            return ValueTask.FromResult(default(TValue)!);

        var module = new RecordingModule();
        Modules.Add(module);
        return ValueTask.FromResult((TValue)(object)module);
    }

    internal sealed class RecordingModule : IJSObjectReference
    {
        public int Disposals { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => ValueTask.FromResult(default(TValue)!);

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.CompletedTask;
        }
    }
}
