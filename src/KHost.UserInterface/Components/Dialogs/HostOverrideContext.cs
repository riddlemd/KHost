using System.Reflection;
using System.Text.Json;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>What the venue dialog knows about tonight's host, cascaded to every row tag and section:
/// which settings are the host's own, which the host has handed back, and which rows changed.</summary>
/// <remarks>Rows name the dialog field they edit (<see cref="HostOverrideTag"/>); a field maps to its
/// venue setting by name (<see cref="EditVenueModel.SettingsKeys"/>), so nothing here knows any one
/// setting.
///
/// <para>The form shows tonight's view: the venue with the host's settings on. Tags mark the settings
/// the host keeps as saved, less any dropped with "↩ Venue's"; a changed row is nobody's until Save
/// picks where it goes. A change is a field that differs from the view as it opened: a field the
/// dialog merely tidied on reading is no change.</para></remarks>
public sealed class HostOverrideContext
{
    private static readonly JsonSerializerOptions _options = new();

    private readonly HashSet<string> _saved;
    private readonly HashSet<string> _dropped = new(StringComparer.Ordinal);
    private readonly Func<EditVenueModel> _hostView;
    private readonly Func<EditVenueModel> _venueView;
    private readonly Func<string, Task> _afterDrop;

    /// <param name="hostName">Tonight's host, as the tags name them.</param>
    /// <param name="savedKeys">The settings the host overrides as saved.</param>
    /// <param name="hostView">The form's model: the venue with the host's settings on.</param>
    /// <param name="opened">A second, separate model of the same, kept as the dialog opened.</param>
    /// <param name="venueView">A fresh model of the venue's own settings, for "↩ Venue's".</param>
    /// <param name="dropped">Called with the field after a drop, so the dialog redraws (and, for the
    /// layout, puts it on the room's screen when the draft shows there).</param>
    public HostOverrideContext(string hostName, IEnumerable<string> savedKeys, Func<EditVenueModel> hostView,
        EditVenueModel opened, Func<EditVenueModel> venueView, Func<string, Task> dropped)
    {
        HostName = hostName;
        _saved = new HashSet<string>(savedKeys, StringComparer.Ordinal);
        _hostView = hostView;
        Opened = opened;
        _venueView = venueView;
        _afterDrop = dropped;
    }

    public string HostName { get; }

    /// <summary>The model holding tonight's view: the form's own.</summary>
    private EditVenueModel HostView => _hostView();

    /// <summary>Tonight's view as the dialog opened, less any field dropped since.</summary>
    private EditVenueModel Opened { get; }

    /// <summary>Whether the row editing <paramref name="field"/> shows the host's tag.</summary>
    public bool IsOverridden(string field)
        => EditVenueModel.SettingsKeyOf(field) is { } key && KeepsSaved(key);

    /// <summary>The settings changed since the dialog opened.</summary>
    public IReadOnlyList<string> ChangedKeys()
        => [.. EditVenueModel.SettingsKeys.Where(pair => Changed(pair.Key)).Select(pair => pair.Value)];

    /// <summary>The dialog fields of the settings changed since the dialog opened.</summary>
    public IReadOnlyList<string> ChangedFields()
        => [.. EditVenueModel.SettingsKeys.Keys.Where(Changed)];

    /// <summary>The settings handed back with "↩ Venue's" since the dialog opened.</summary>
    public IReadOnlyList<string> DroppedKeys() => [.. _dropped];

    /// <summary>Whether the host keeps <paramref name="key"/> as saved and undropped.</summary>
    public bool KeepsSaved(string key) => _saved.Contains(key) && !_dropped.Contains(key);

    /// <summary>"↩ Venue's": the field follows the venue again, showing the venue's own value.</summary>
    public Task DropAsync(string field)
    {
        if (EditVenueModel.SettingsKeyOf(field) is not { } key || Property(field) is not { } property)
            return Task.CompletedTask;

        _dropped.Add(key);

        // Two fresh reads, so the edited view and the opened one never share a list or a layout.
        property.SetValue(HostView, property.GetValue(_venueView()));
        property.SetValue(Opened, property.GetValue(_venueView()));

        return _afterDrop(field);
    }

    private bool Changed(string field)
        => Property(field) is { } property
           && JsonSerializer.Serialize(property.GetValue(HostView), _options) != JsonSerializer.Serialize(property.GetValue(Opened), _options);

    private static PropertyInfo? Property(string field) => typeof(EditVenueModel).GetProperty(field);
}
