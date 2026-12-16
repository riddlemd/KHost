using Bunit;
using KHost.UserInterface.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The menus' positioning script loads when a menu first opens, once per menu, never per
/// render: a results table draws a menu per row and most never open.</summary>
public class DropdownMenuScriptTests : BunitContext
{
    private readonly BunitJSModuleInterop _menuScript;

    public DropdownMenuScriptTests()
    {
        this.AddKHostTestDefaults();
        _menuScript = JSInterop.SetupModule("/js/dropdown-menu.js");
        _menuScript.Mode = JSRuntimeMode.Loose;
    }

    private int MenuScriptImports()
        => JSInterop.Invocations.Count(i => i.Identifier == "import" && Equals(i.Arguments.FirstOrDefault(), "/js/dropdown-menu.js"));

    private IRenderedComponent<DropdownMenu> RenderMenu()
        => Render<DropdownMenu>(p => p
            .Add(m => m.Trigger, (RenderFragment)(b => b.AddContent(0, "Menu")))
            .Add(m => m.Items, (RenderFragment)(b => b.AddMarkupContent(0, "<button class=\"kh-dropdown__item\">One</button>"))));

    [Fact]
    public void AClosedMenu_LoadsNoMenuScript()
    {
        RenderMenu();

        Assert.Equal(0, MenuScriptImports());
    }

    [Fact]
    public void OpeningTheMenu_LoadsTheMenuScriptOnce_AndPlacesTheMenuEachTime()
    {
        var cut = RenderMenu();

        cut.Find(".kh-dropdown__trigger").Click();
        cut.Find(".kh-dropdown__trigger").Click();
        cut.Find(".kh-dropdown__trigger").Click();

        Assert.Equal(1, MenuScriptImports());
        Assert.Equal(2, _menuScript.Invocations.Count(i => i.Identifier == "positionMenu"));
    }

    /// <summary>Two places while the import is still on its way share that one import.</summary>
    [Fact]
    public async Task TwoPlacesDuringTheImport_ImportOnce()
    {
        var js = new HeldImportRuntime();
        var script = new DropdownMenuScript(js);

        var first = script.PositionMenuAsync(default, default);
        var second = script.PositionMenuAsync(default, default);
        js.Import.SetResult(js.Module);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, js.Imports);
        Assert.Equal(2, js.Module.Calls.Count(c => c == "positionMenu"));
    }

    /// <summary>A menu gone while its script was still importing releases the script once it lands
    /// and places nothing.</summary>
    [Fact]
    public async Task DisposedDuringTheImport_ReleasesTheScriptWhenItLands()
    {
        var js = new HeldImportRuntime();
        var script = new DropdownMenuScript(js);

        var placing = script.PositionMenuAsync(default, default);
        var disposing = script.DisposeAsync().AsTask();
        js.Import.SetResult(js.Module);
        await Task.WhenAll(placing, disposing).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(js.Module.Disposed);
        Assert.DoesNotContain("positionMenu", js.Module.Calls);
    }

    private sealed class HeldImportRuntime : IJSRuntime
    {
        public TaskCompletionSource<IJSObjectReference> Import { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public RecordingModule Module { get; } = new();
        public int Imports { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Assert.Equal("import", identifier);
            Imports++;
            return (TValue)await Import.Task;
        }
    }

    private sealed class RecordingModule : IJSObjectReference
    {
        public List<string> Calls { get; } = [];
        public bool Disposed { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Calls.Add(identifier);
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
