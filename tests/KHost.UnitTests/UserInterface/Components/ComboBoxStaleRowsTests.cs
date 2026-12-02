using Bunit;
using KHost.UserInterface.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>While a new search is pending, the rows on show answer the previous text: Enter must
/// not pick one of them, and the field must not claim Enter from the form around it.</summary>
public class ComboBoxStaleRowsTests : BunitContext
{
    private const string Input = "input.kh-combobox__input";

    private string? _picked;

    // Held until a test lets it answer: a debounce timed against the test's own pace lets the
    // answer for "Mike" land before the test looks, on a machine under load.
    private readonly TaskCompletionSource<IReadOnlyList<string>> _mikeAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ComboBoxStaleRowsTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    [Fact]
    public async Task Enter_BeforeTheNewTextIsAnswered_PicksNothing()
    {
        var cut = RenderAfterTypingMik();

        // The last letter is typed; Enter lands inside the debounce, before "Mike" is answered.
        cut.Find(Input).Input("Mike");
        await cut.Find(Input).KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.Null(_picked);
    }

    [Fact]
    public void RowsForThePreviousText_DoNotClaimEnter()
    {
        var cut = RenderAfterTypingMik();

        // Not awaited: the search for "Mike" is held, so the handler never finishes. The typing is
        // dispatched, not run, by the time Input returns, so wait for its render before looking.
        _ = cut.Find(Input).InputAsync(new ChangeEventArgs { Value = "Mike" });

        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find(Input).GetAttribute("data-has-rows")), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Enter_OnceTheNewTextIsAnswered_PicksItsRow()
    {
        var cut = RenderAfterTypingMik();

        cut.Find(Input).Input("Mike");
        _mikeAnswer.SetResult(["Mike"]);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.kh-combobox__option")), TimeSpan.FromSeconds(5));
        await cut.Find(Input).KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("Mike", _picked);
    }

    private IRenderedComponent<ComboBox<string>> RenderAfterTypingMik()
    {
        Task<IReadOnlyList<string>> Search(string query) => query == "Mike"
            ? _mikeAnswer.Task
            : Task.FromResult<IReadOnlyList<string>>(query == "Mik" ? ["Mikey", "Mike"] : []);

        var cut = Render<ComboBox<string>>(p => p
            .Add(c => c.Search, (Func<string, Task<IReadOnlyList<string>>>)Search)
            .Add(c => c.DisplayName, (Func<string, string>)(s => s))
            .Add(c => c.MinimumSearchLength, 1)
            .Add(c => c.ValueChanged, (string? value) => _picked = value));

        cut.Find(Input).Input("Mik");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button.kh-combobox__option").Count), TimeSpan.FromSeconds(5));
        return cut;
    }
}
