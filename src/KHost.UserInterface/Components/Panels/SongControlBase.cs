using System.Globalization;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Panels;

/// <summary>What the dial and the slider share: the value, its range and step, how it reads, and
/// the two events. Each draws it its own way, through <c>@inherits</c> on its <c>.razor</c>.</summary>
public abstract class SongControlBase : ComponentBase
{
    [Parameter] public string Label { get; set; } = "";
    [Parameter] public string? AriaLabel { get; set; }
    [Parameter] public int Value { get; set; }
    [Parameter] public int Min { get; set; }
    [Parameter] public int Max { get; set; }
    [Parameter] public int Step { get; set; } = 1;

    /// <summary>Hover text for the whole control, when it has more to say than its name.</summary>
    [Parameter] public string? Hint { get; set; }

    /// <summary>Where the control rests, which its colour is painted from: zero for most.</summary>
    [Parameter] public int Rest { get; set; }
    [Parameter] public Func<int, string> Format { get; set; } = v => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>Every value the drag passes over, for the readout.</summary>
    [Parameter] public EventCallback<int> ValueInput { get; set; }

    /// <summary>Only the value it was let go of on, for the service.</summary>
    [Parameter] public EventCallback<int> ValueCommitted { get; set; }

    /// <summary>Shown but not movable, for values somebody else owns right now.</summary>
    [Parameter] public bool Disabled { get; set; }

    protected SongControlSpan Span => SongControlSpan.For(Value, Min, Max, Rest);

    protected Task OnInputAsync(ChangeEventArgs e) => ValueInput.InvokeAsync(Parse(e));

    protected Task OnChangeAsync(ChangeEventArgs e) => ValueCommitted.InvokeAsync(Parse(e));

    // Read off the event, not the parameter: a change can arrive with no input before it, and the
    // parameter then still holds the value the drag started from.
    private int Parse(ChangeEventArgs e) =>
        int.TryParse(e.Value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : Value;
}
