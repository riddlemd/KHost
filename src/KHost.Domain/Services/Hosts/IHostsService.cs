using System.Text.Json.Nodes;
using KHost.Abstractions.Models;

namespace KHost.Domain.Services.Hosts;

/// <summary>Who is hosting tonight, and the venue settings each host keeps as their own.</summary>
/// <remarks>A host is a member of the built-in Hosts group (<see cref="HostsGroup.Id"/>); picking one
/// needs no password. The pick is remembered between launches like the venue. A host's overrides apply
/// at every venue: <see cref="KHost.Abstractions.Services.IVenuesService.ReadSelectedVenueAsync"/>
/// returns the selected venue with them laid on top. Host-only, not a plugin contract.
///
/// <para>A host singleton, callable from any thread. Selecting a host, the selected host's overrides
/// being saved, or the selected host leaving the group announce <see cref="SelectedHostChanged"/>
/// and <see cref="KHost.Abstractions.Messaging.Messages.SelectedVenueChanged"/>, so every reader of
/// the venue reads what is now in effect.</para></remarks>
public interface IHostsService
{
    /// <summary>The host in effect, or null for none (the venue's settings alone).</summary>
    Guid? SelectedHostId { get; }

    /// <summary>The selected host as last read: their id, name and overrides (a copy), or null.</summary>
    HostSelection? Selected { get; }

    /// <summary>Restores the host picked at the last launch. Call once at startup.</summary>
    /// <remarks>A host deleted since, or no longer in the Hosts group, falls back to no host.</remarks>
    Task InitializeAsync();

    /// <summary>Every member of the Hosts group, by name.</summary>
    Task<IReadOnlyList<KHostUser>> ReadHostsAsync();

    /// <summary>Makes <paramref name="userId"/> tonight's host, or picks none with null; remembered.</summary>
    /// <remarks>A user outside the Hosts group is refused: the pick falls back to none.</remarks>
    Task SelectHostAsync(Guid? userId);

    /// <summary>The settings <paramref name="userId"/> overrides, keyed by setting; empty when none.</summary>
    Task<JsonObject> ReadOverridesAsync(Guid userId);

    /// <summary>Stores <paramref name="overrides"/> as everything <paramref name="userId"/> overrides,
    /// replacing what was there. Keys the venue settings do not have are dropped.</summary>
    Task SaveOverridesAsync(Guid userId, JsonObject overrides);
}

/// <summary>The host in effect.</summary>
/// <param name="Id">The host's user id.</param>
/// <param name="Name">The host's name as last read.</param>
/// <param name="Overrides">Their overrides: a copy, the caller's to change.</param>
public sealed record HostSelection(Guid Id, string Name, JsonObject Overrides)
{
    /// <summary>The settings the host overrides that the venue settings still have.</summary>
    public IReadOnlyList<string> Keys => VenueSettingsOverrides.KnownKeys(Overrides);
}

/// <summary>The host in effect changed: another host, none, a rename, or their overrides saved.</summary>
public sealed record SelectedHostChanged;

/// <summary>The built-in group whose members can be picked as tonight's host.</summary>
public static class HostsGroup
{
    /// <summary>Seeded by the <c>AddHosts</c> migration beside the Admins and Regulars groups.</summary>
    public static readonly Guid Id = new("00000000-0000-0000-0000-000000000003");
}
