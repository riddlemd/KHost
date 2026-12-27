using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>Asked when the console window closes: Close clears the queue, Restart keeps it.</summary>
/// <remarks>Replaced the venue's clear-on-close settings: the choice is made each night, at the door.</remarks>
public partial class CloseKHostDialog
{
    [Parameter] public bool IsOpen { get; set; }

    [Parameter] public int SingerCount { get; set; }

    [Parameter] public int SongCount { get; set; }

    [Parameter] public EventCallback OnCloseKHost { get; set; }

    [Parameter] public EventCallback OnRestart { get; set; }

    /// <summary>Cancel, Esc and the header X: KHost stays open.</summary>
    [Parameter] public EventCallback OnCancel { get; set; }

    private Task CloseAsync() => OnCloseKHost.InvokeAsync();

    private Task RestartAsync() => OnRestart.InvokeAsync();

    private Task CancelAsync() => OnCancel.InvokeAsync();

    /// <summary>The queue in a line: who Close would clear.</summary>
    internal static string QueueLine(int singers, int songs)
    {
        if (singers <= 0) return "Nobody is waiting in the queue.";

        var who = singers == 1 ? "1 singer is" : $"{singers} singers are";
        var what = songs switch
        {
            <= 0 => "with no songs queued",
            1 => "with 1 song queued",
            _ => $"with {songs} songs queued",
        };

        return $"{who} waiting, {what}.";
    }

    public record DialogRequest : BaseDialogRequest
    {
        public DialogRequest(int singerCount, int songCount, Func<Task> onCloseKHost, Func<Task> onRestart, Action? onCancel)
            : base(onCancel)
        {
            SingerCount = singerCount;
            SongCount = songCount;
            OnCloseKHost = onCloseKHost;
            OnRestart = onRestart;
        }

        public int SingerCount { get; }
        public int SongCount { get; }
        public Func<Task> OnCloseKHost { get; }
        public Func<Task> OnRestart { get; }
    }
}
