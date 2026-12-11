using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Models;
using Microsoft.AspNetCore.Components;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>"Move <song> to…": tonight's singer queue, minus the singer who has the song now, each
/// with how many songs they have waiting, under a search box that has focus as it opens. Typing also
/// finds known singers not in the queue (who join it with the song) and offers the name as a new
/// singer when it is nobody's. Picking one hands the choice back; DialogHost closes it.</summary>
public partial class MoveToSingerDialog
{
    private const string _rootClassName = "kh-move-to-singer";

    /// <summary>Known singers outside the queue shown for a search: the add-singer box's own limit.</summary>
    internal const int OthersLimit = 20;

    [Inject] private ISingerQueueService SingerQueue { get; set; } = default!;
    [Inject] private IPerformanceService Performances { get; set; } = default!;
    [Inject] private IUsersService Users { get; set; } = default!;
    [Inject] private IVenuesService Venues { get; set; } = default!;

    [Parameter] public string SongTitle { get; set; } = "";
    [Parameter] public Guid FromSingerId { get; set; }
    [Parameter] public Func<SongMoveTarget, Task>? OnPick { get; set; }

    private List<KHostUser> _singers = [];
    private Dictionary<Guid, int> _counts = [];
    private List<KHostUser> _others = [];
    private string _search = "";
    private int _searchVersion;

    protected override async Task OnInitializedAsync()
    {
        _singers = [.. SingerQueue.Users.Where(u => u.Id != FromSingerId)];
        _counts = (await Performances.ReadQueuedAsync())
            .GroupBy(p => p.SingerId)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private string Query => _search.Trim();

    private List<KHostUser> Shown()
        => Query.Length == 0
            ? _singers
            : [.. _singers.Where(u => u.Name.Contains(Query, StringComparison.CurrentCultureIgnoreCase))];

    /// <summary>The typed name as a new singer, unless someone listed already has it or it is the
    /// singer who has the song (the move would look the name up and land on them anyway).</summary>
    private string? NewSingerName(List<KHostUser> shown)
    {
        if (Query.Length == 0) return null;

        bool Same(KHostUser user) => string.Equals(user.Name.Trim(), Query, StringComparison.CurrentCultureIgnoreCase);

        return shown.Any(Same) || _others.Any(Same) || SingerQueue.Users.Any(u => u.Id == FromSingerId && Same(u))
            ? null
            : Query;
    }

    /// <summary>Known singers matching the search who aren't in tonight's queue, current venue's
    /// regulars first, as the add-singer box ranks them. Only the latest search's answer is kept.</summary>
    private async Task SearchOthersAsync()
    {
        var version = ++_searchVersion;
        var query = Query;

        if (query.Length == 0)
        {
            _others = [];
            return;
        }

        var inQueue = SingerQueue.Users.Select(u => u.Id).ToHashSet();
        var found = (await Users.SearchAsync(query, 1, OthersLimit, sort: null, new UserSearchOptions { SingersOnly = true }))
            .Items.Where(u => !inQueue.Contains(u.Id)).ToList();

        IReadOnlyList<KHostUser> ranked = found;
        if (found.Count > 1)
        {
            var visits = await Performances.ReadLastVenueBySingersAsync(found.Select(u => u.Id));
            ranked = SingerQueuePanel.RankByVenue(found, visits, Venues.SelectedVenueId);
        }

        if (version != _searchVersion) return;
        _others = [.. ranked];
    }

    /// <summary>Answers once; DialogHost closes after, since a close here would also report a
    /// dismissal to a caller whose song has just moved.</summary>
    private async Task PickAsync(SongMoveTarget to)
    {
        if (OnPick is not null)
            await OnPick(to);
    }

    public record DialogRequest(string SongTitle, Guid FromSingerId, Func<SongMoveTarget, Task> OnPick, Action? OnClose) : BaseDialogRequest(OnClose);
}
