namespace KHost.DataAccess.Repositories;

using KHost.Abstractions.Models;

/// <summary>Tips recorded against singers.</summary>
/// <remarks>
/// <para>Host-implemented. A plugin goes through <see cref="KHost.Abstractions.Services.ITipsService"/>, which
/// announces <see cref="KHost.Abstractions.Messaging.Messages.TipsChanged"/>, refuses a tip with no singer, and stamps
/// the selected venue on a new tip that names none.</para>
/// <para>Search matches the tip's notes, case- and accent-insensitive. Sort keys:
/// <c>createdDate</c> (default, newest first), <c>amount</c>, <c>paymentMethod</c>.</para>
/// </remarks>
public interface ITipsRepository : IRepository<Tip>, ISearchable<Tip>
{
    /// <summary>Every tip from one singer, newest first; empty when there are none.</summary>
    Task<IReadOnlyList<Tip>> GetByUserIdAsync(Guid userId);

    /// <summary>Total in whole cents.</summary>
    /// <param name="userId">The singer whose tips are summed.</param>
    /// <param name="from">UTC, inclusive; null for no lower bound.</param>
    /// <param name="to">UTC, inclusive; null for no upper bound.</param>
    /// <returns>Zero when the singer has no tips in range.</returns>
    Task<int> GetTotalInCentsByUserIdAsync(Guid userId, DateTime? from = null, DateTime? to = null);

    /// <summary>Each singer's total in whole cents, in one query: a page of singers reads its
    /// totals together rather than one query per row.</summary>
    /// <returns>An entry only for a singer who has tips.</returns>
    Task<IReadOnlyDictionary<Guid, int>> GetTotalsInCentsByUserIdsAsync(IEnumerable<Guid> userIds);
}
