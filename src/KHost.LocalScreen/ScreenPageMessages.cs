using System.Text.Json;
using System.Text.Json.Nodes;
using KHost.IPC.SignalR.Contracts;

namespace KHost.LocalScreen;

/// <summary>Page messages the screen app and the venue editor's preview both send the screen page,
/// built once so the preview can never draw what the room would not get.</summary>
public static class ScreenPageMessages
{
    /// <summary>The page reads camelCase throughout.</summary>
    private static readonly JsonSerializerOptions PageJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The venue's colours and the "Up next" card's look: the command whole, each field under
    /// its own name in camelCase, so a field added to the command reaches the page with no copy to update.</summary>
    public static JsonObject Theme(SetScreenThemeCommand command)
    {
        var message = JsonSerializer.SerializeToNode(command, PageJson)!.AsObject();
        message.Insert(0, "type", "screen-theme");
        return message;
    }
}
