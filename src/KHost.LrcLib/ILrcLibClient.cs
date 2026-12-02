using KHost.LrcLib.Models;

namespace KHost.LrcLib;

public interface ILrcLibClient
{
    Task<IReadOnlyList<LyricsRecord>> SearchAsync(SearchLyricsRequest request, CancellationToken cancellationToken = default);
}
