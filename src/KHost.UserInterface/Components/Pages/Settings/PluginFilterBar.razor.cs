using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Pages.Settings;

/// <summary>The search box and the type and status dropdowns above a Plugins Manager list. It keeps
/// no state of its own: the list that owns it holds the values and does the filtering.</summary>
public partial class PluginFilterBar
{
    [Parameter] public string Query { get; set; } = "";
    [Parameter] public EventCallback<string> QueryChanged { get; set; }
    [Parameter] public string Type { get; set; } = "";
    [Parameter] public EventCallback<string> TypeChanged { get; set; }
    [Parameter] public string Status { get; set; } = "";
    [Parameter] public EventCallback<string> StatusChanged { get; set; }

    [Parameter] public IReadOnlyList<string> Types { get; set; } = [];
    [Parameter] public IReadOnlyList<string> Statuses { get; set; } = [];
    [Parameter] public string Placeholder { get; set; } = "Search plugins…";

    /// <summary>How many rows pass, and how many there are, for the "3 of 10" note.</summary>
    [Parameter] public int Shown { get; set; }
    [Parameter] public int Total { get; set; }

    private bool IsFiltering => IsActive(Query, Type, Status);

    /// <summary>True when any of the three narrows the list.</summary>
    internal static bool IsActive(string? query, string? type, string? status)
        => !string.IsNullOrWhiteSpace(query) || !string.IsNullOrEmpty(type) || !string.IsNullOrEmpty(status);

    private Task OnQueryInputAsync(ChangeEventArgs e) => QueryChanged.InvokeAsync(e.Value?.ToString() ?? "");

    private Task ClearQueryAsync() => QueryChanged.InvokeAsync("");

    private Task OnTypeChangedAsync(ChangeEventArgs e) => TypeChanged.InvokeAsync(e.Value?.ToString() ?? "");

    private Task OnStatusChangedAsync(ChangeEventArgs e) => StatusChanged.InvokeAsync(e.Value?.ToString() ?? "");

    private async Task ClearAllAsync()
    {
        await QueryChanged.InvokeAsync("");
        await TypeChanged.InvokeAsync("");
        await StatusChanged.InvokeAsync("");
    }
}
