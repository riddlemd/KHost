namespace KHost.Domain.Services;

/// <summary>The singer the host chose in the console, as against the one the queue picked itself
/// after a song.</summary>
/// <remarks>Kept off <see cref="KHost.Abstractions.Services.ISingerQueueService"/>, which plugins
/// call, so adding it is no contracts change.</remarks>
public interface IHostSelectedSinger
{
    /// <summary>The selected singer when the host chose them (a click, the add form, a move up or
    /// down), or null when nobody is selected or the queue picked the first singer after a song.</summary>
    Guid? HostSelectedUserId { get; }
}
