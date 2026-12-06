using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>"Move <song> to…": tonight's singer queue, minus the singer who has the song now, each
/// with how many songs they have waiting, under a search box that has focus as it opens. Picking one hands the choice back; DialogHost closes it.</summary>
public partial class MoveToSingerDialog
{
    private const string _rootClassName = "kh-move-to-singer";

    [Inject] private ISingerQueueService SingerQueue { get; set; } = default!;
    [Inject] private IPerformanceService Performances { get; set; } = default!;

    [Parameter] public string SongTitle { get; set; } = "";
    [Parameter] public Guid FromSingerId { get; set; }
    [Parameter] public Func<Guid, Task>? OnPick { get; set; }

    private List<KHostUser> _singers = [];
    private Dictionary<Guid, int> _counts = [];
    private string _search = "";

    protected override async Task OnInitializedAsync()
    {
        _singers = [.. SingerQueue.Users.Where(u => u.Id != FromSingerId)];
        _counts = (await Performances.ReadQueuedAsync())
            .GroupBy(p => p.SingerId)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private List<KHostUser> Shown()
        => string.IsNullOrWhiteSpace(_search)
            ? _singers
            : [.. _singers.Where(u => u.Name.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase))];

    /// <summary>Answers once; DialogHost closes after, since a close here would also report a
    /// dismissal to a caller whose song has just moved.</summary>
    private async Task PickAsync(Guid singerId)
    {
        if (OnPick is not null)
            await OnPick(singerId);
    }

    public record DialogRequest(string SongTitle, Guid FromSingerId, Func<Guid, Task> OnPick, Action? OnClose) : BaseDialogRequest(OnClose);
}
