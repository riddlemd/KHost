using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace KHost.UserInterface.Components;

/// <summary>Type-to-search replacement for a native select, binding the chosen item, not a key.</summary>
/// <typeparam name="TItem">Whatever is being chosen.</typeparam>
public partial class ComboBox<TItem> : IAsyncDisposable
{
    /// <summary>Long enough to not search on every keystroke, short enough to feel immediate.</summary>
    private const int DebounceMilliseconds = 150;

    /// <summary>The box is for finding one row; past this the host is told to keep typing.</summary>
    private const int MaxRows = 12;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    /// <summary>Finds the rows for what was typed. The box shows at most twelve, and says when it cut.</summary>
    [Parameter, EditorRequired] public Func<string, Task<IReadOnlyList<TItem>>>? Search { get; set; }

    /// <summary>What to show for a row, in the menu and in the field once it is chosen.</summary>
    [Parameter, EditorRequired] public Func<TItem, string> DisplayName { get; set; } = _ => "";

    /// <summary>Which group a row belongs to; the caller groups by sorting, not this component.</summary>
    [Parameter] public Func<TItem, string?>? GroupName { get; set; }

    /// <summary>Characters needed before the menu opens.</summary>
    [Parameter] public int MinimumSearchLength { get; set; } = 3;

    /// <summary>Opens the menu on focus while empty. Off by default to not bury a big list.</summary>
    [Parameter] public bool OpenWhenEmpty { get; set; }

    [Parameter] public TItem? Value { get; set; }
    [Parameter] public EventCallback<TItem?> ValueChanged { get; set; }

    /// <summary>What is in the field. Bind it to accept unmatched text, or clear it from outside.</summary>
    [Parameter] public string? Text { get; set; }

    [Parameter] public EventCallback<string> TextChanged { get; set; }
    [Parameter] public string Placeholder { get; set; } = "Search…";
    [Parameter] public string Class { get; set; } = "";

    /// <summary>Names this input for the focus shortcut in shortcuts.js.</summary>
    [Parameter] public string? ShortcutId { get; set; }

    private ElementReference _inputRef;
    private IJSObjectReference? _module;
    private IJSObjectReference? _handle;

    private string _query = "";
    private List<TItem> _results = [];
    private bool _isOpen;
    private bool _isSearching;
    private bool _truncated;
    private bool _revealHighlighted;
    private bool _revealMenu;
    private int _highlighted;

    private TItem? _bound;
    private string? _boundText;
    private CancellationTokenSource? _debounce;

    protected override void OnParametersSet()
    {
        // A changed row wins over changed text: picking one is what set the other.
        if (!EqualityComparer<TItem>.Default.Equals(Value, _bound))
        {
            _bound = Value;
            SetQuery(Value is null ? "" : DisplayName(Value));
            Dismiss();
        }
        else if (Text is not null && Text != _boundText)
        {
            SetQuery(Text);
            Dismiss();
        }
    }

    private void SetQuery(string text)
    {
        _query = text;
        _boundText = text;
    }

    private async Task SetTextAsync(string text)
    {
        SetQuery(text);

        await TextChanged.InvokeAsync(text);
    }

    /// <summary>Puts the caret in the field: without it, opening the box costs a second click.</summary>
    public ValueTask FocusAsync() => _inputRef.FocusAsync();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _module = await JS.InvokeAsync<IJSObjectReference>("import", "/js/combobox-keys.js");
            _handle = await _module.InvokeAsync<IJSObjectReference>("init", _inputRef);
        }

        // The menu shows three rows, so the arrow keys walk the highlight out of sight without this.
        // A menu just opened is brought into view whole: inside a scrolling dialog it can open
        // below the fold, and the overlay that dismisses it keeps the wheel from scrolling there.
        if ((_revealHighlighted || _revealMenu) && _handle is not null)
        {
            var wholeMenu = _revealMenu;
            _revealHighlighted = false;
            _revealMenu = false;
            await _handle.InvokeVoidAsync("reveal", wholeMenu);
        }
    }

    /// <summary>The chevron: the whole list whatever is typed, so a chosen value can be swapped.</summary>
    private async Task ToggleAsync()
    {
        if (_isOpen)
        {
            Close();
            return;
        }

        // The field holds focus so the arrow keys work and leaving it closes the menu as usual.
        await FocusAsync();
        await SearchAsync("", BeginSearch());
    }

    private bool CanSearch => _query.Trim().Length >= MinimumSearchLength;

    /// <summary>Rows that answer the text in the field. While a newer search is pending, the rows on
    /// show answer the text before it: they stay in view, but Enter neither picks one nor is taken
    /// from the form, so a name typed quickly is submitted as typed.</summary>
    private bool HasCurrentRows => _results.Count > 0 && !_isSearching;

    private void OnFocusOut() => Close();

    /// <summary>Only while empty: reopening after a pick would cover what was chosen.</summary>
    private async Task OnFocusAsync()
    {
        if (!OpenWhenEmpty || _query.Trim().Length > 0)
            return;

        await SearchAsync("", BeginSearch());
    }

    private async Task OnQueryChangedAsync(ChangeEventArgs e)
    {
        await SetTextAsync(e.Value?.ToString() ?? "");

        // The text and the bound value must never disagree, or a form saves the row that was
        // chosen before the name was edited.
        await SetValueAsync(default);

        CancelPendingSearch();

        if (!CanSearch)
        {
            // Or the menu reopens later still showing answers to a query that has been deleted.
            _results = [];
            Close();
            return;
        }

        var token = BeginSearch();

        _isSearching = true;
        _isOpen = true;

        try
        {
            await Task.Delay(DebounceMilliseconds, token);
            await SearchAsync(_query, token);
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke owns the search now.
        }
    }

    private async Task SearchAsync(string query, CancellationToken token = default)
    {
        if (Search is null) return;

        _isSearching = true;

        var results = await Search(query ?? "");

        if (token.IsCancellationRequested) return;

        _results = [.. results.Take(MaxRows)];
        _truncated = results.Count > MaxRows;
        _highlighted = 0;
        _revealMenu = true;
        _isSearching = false;
        _isOpen = true;

        StateHasChanged();
    }

    private async Task OnKeyDownAsync(KeyboardEventArgs e)
    {
        switch (e.Key)
        {
            case "ArrowDown" when _isOpen && _results.Count > 0:
                _highlighted = (_highlighted + 1) % _results.Count;
                _revealHighlighted = true;
                break;

            case "ArrowUp" when _isOpen && _results.Count > 0:
                _highlighted = (_highlighted - 1 + _results.Count) % _results.Count;
                _revealHighlighted = true;
                break;

            case "Enter" when _isOpen && HasCurrentRows && _highlighted < _results.Count:
                await SelectAsync(_results[_highlighted]);
                break;

            case "Escape":
                Close();
                break;

            case "ArrowDown" when !_isOpen && CanSearch:
                await SearchAsync(_query, BeginSearch());
                break;
        }
    }

    /// <summary>A heading is drawn where a row's group differs from the row above it.</summary>
    private bool StartsGroup(int index)
    {
        if (GroupName is null) return false;

        var group = GroupName(_results[index]);
        if (string.IsNullOrEmpty(group)) return false;

        return index == 0 || GroupName(_results[index - 1]) != group;
    }

    private string? GroupOf(int index) => GroupName?.Invoke(_results[index]);

    private async Task SelectAsync(TItem item)
    {
        await SetTextAsync(DisplayName(item));
        await SetValueAsync(item);
        Close();
    }

    private async Task SetValueAsync(TItem? value)
    {
        if (EqualityComparer<TItem>.Default.Equals(Value, value)) return;

        // Ahead of the callback: the parent echoes the value straight back, and OnParametersSet
        // would read that as an outside change and rewrite the field.
        _bound = value;
        _boundText = _query;
        Value = value;

        await ValueChanged.InvokeAsync(value);
    }

    /// <summary>Only for a change from the caller: the menu's answer no longer matches the text.</summary>
    private void Dismiss()
    {
        _results = [];
        Close();
    }

    private void Close()
    {
        // A search still in flight would reopen the menu after a blur or Escape, with no focusout
        // left to close it again, and the next stray click would land on one of its rows.
        CancelPendingSearch();
        _isOpen = false;
        _isSearching = false;
    }

    private CancellationToken BeginSearch()
    {
        CancelPendingSearch();
        _debounce = new CancellationTokenSource();
        return _debounce.Token;
    }

    private void CancelPendingSearch()
    {
        _debounce?.Cancel();
        _debounce?.Dispose();
        // Cleared, not just disposed: cancelling a disposed source throws out of DisposeAsync,
        // which kills the circuit.
        _debounce = null;
    }

    public async ValueTask DisposeAsync()
    {
        _debounce?.Cancel();
        _debounce?.Dispose();

        try
        {
            if (_handle is not null)
            {
                await _handle.InvokeVoidAsync("dispose");
                await _handle.DisposeAsync();
            }
            if (_module is not null)
                await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The circuit went away before the component did; there is nothing left to detach from.
        }

        GC.SuppressFinalize(this);
    }
}
