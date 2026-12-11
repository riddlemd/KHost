using System.Reflection;
using System.Text.Json;
using KHost.UserInterface.Models;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>What the venue dialog knows about tonight's host, cascaded to every row tag and section:
/// whose settings the dialog is saving, and which settings are (or are becoming) the host's own.</summary>
/// <remarks>Rows name the dialog field they edit (<see cref="HostOverrideTag"/>); a field maps to its
/// venue setting by name (<see cref="EditVenueModel.SettingsKeys"/>), so nothing here knows any one
/// setting.
///
/// <para>Venue mode marks the settings the host has saved as their own. Host mode marks those (less
/// any dropped with "↩ Venue's") plus every field changed since the dialog opened, compared field by
/// field with the host's view as it opened: a field the dialog merely tidied on reading is no
/// change.</para></remarks>
public sealed class HostOverrideContext
{
    private static readonly JsonSerializerOptions _options = new();

    private readonly HashSet<string> _saved;
    private readonly HashSet<string> _dropped = new(StringComparer.Ordinal);
    private readonly Func<EditVenueModel> _hostView;
    private readonly Func<EditVenueModel> _venueView;
    private readonly Action _changed;

    /// <param name="hostName">Tonight's host, as the tags name them.</param>
    /// <param name="savedKeys">The settings the host overrides as saved.</param>
    /// <param name="hostView">Where the host's view is now: the venue with the host's settings on.</param>
    /// <param name="opened">A second, separate model of the same, kept as the dialog opened.</param>
    /// <param name="venueView">A fresh model of the venue's own settings, for "↩ Venue's".</param>
    /// <param name="changed">Called after a drop, so the dialog redraws.</param>
    public HostOverrideContext(string hostName, IEnumerable<string> savedKeys, Func<EditVenueModel> hostView,
        EditVenueModel opened, Func<EditVenueModel> venueView, Action changed)
    {
        HostName = hostName;
        _saved = new HashSet<string>(savedKeys, StringComparer.Ordinal);
        _hostView = hostView;
        Opened = opened;
        _venueView = venueView;
        _changed = changed;
    }

    public string HostName { get; }

    /// <summary>Saving to the host (true) or the venue (false).</summary>
    public bool HostMode { get; set; }

    /// <summary>The model holding the host's view: the form's own while host mode shows it.</summary>
    private EditVenueModel HostView => _hostView();

    /// <summary>The host's view as the dialog opened, less any field dropped since.</summary>
    private EditVenueModel Opened { get; }

    /// <summary>Whether the row editing <paramref name="field"/> shows the host's tag.</summary>
    public bool IsOverridden(string field)
    {
        if (EditVenueModel.SettingsKeyOf(field) is not { } key)
            return false;

        if (!HostMode)
            return _saved.Contains(key);

        return (_saved.Contains(key) && !_dropped.Contains(key)) || Changed(field);
    }

    /// <summary>Every setting that is the host's once host mode saves: kept, plus changed.</summary>
    public IReadOnlyList<string> HostKeys()
        => [.. EditVenueModel.SettingsKeys
            .Where(pair => (_saved.Contains(pair.Value) && !_dropped.Contains(pair.Value)) || Changed(pair.Key))
            .Select(pair => pair.Value)];

    /// <summary>The settings changed in host mode since the dialog opened.</summary>
    public IReadOnlyList<string> ChangedKeys()
        => [.. EditVenueModel.SettingsKeys.Where(pair => Changed(pair.Key)).Select(pair => pair.Value)];

    /// <summary>Whether the host keeps <paramref name="key"/> as saved, undropped and unchanged.</summary>
    public bool KeepsSaved(string key) => _saved.Contains(key) && !_dropped.Contains(key);

    /// <summary>"↩ Venue's": the field follows the venue again, showing the venue's own value.</summary>
    public void Drop(string field)
    {
        if (EditVenueModel.SettingsKeyOf(field) is not { } key || Property(field) is not { } property)
            return;

        _dropped.Add(key);

        // Two fresh reads, so the edited view and the opened one never share a list or a layout.
        property.SetValue(HostView, property.GetValue(_venueView()));
        property.SetValue(Opened, property.GetValue(_venueView()));

        _changed();
    }

    private bool Changed(string field)
        => Property(field) is { } property
           && JsonSerializer.Serialize(property.GetValue(HostView), _options) != JsonSerializer.Serialize(property.GetValue(Opened), _options);

    private static PropertyInfo? Property(string field) => typeof(EditVenueModel).GetProperty(field);
}
