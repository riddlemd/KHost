using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.VideoEncoding;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;


namespace KHost.UserInterface.Components.Pages.Settings;

public partial class AppSettingsPage : IDisposable
{
    private static readonly IReadOnlyList<UpdateChannel> UpdateChannels = Enum.GetValues<UpdateChannel>();

    [Inject] private IAppSettingsService AppSettings { get; set; } = default!;
    [Inject] private IFlashService Flash { get; set; } = default!;
    [Inject] private IDialogService Dialog { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IFFmpegService FFmpeg { get; set; } = default!;
    [Inject] private TimeProvider Clock { get; set; } = default!;
    [Inject] private IMessageBroker Broker { get; set; } = default!;
    [Inject] private IBreakMusicService BreakMusic { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private ILogger<AppSettingsPage> Logger { get; set; } = default!;

    /// <summary>One area down the left: its key, title, icon and its panels, top to bottom (the jumps
    /// under it while it is shown).</summary>
    internal sealed record Area(string Key, string Title, string Icon, IReadOnlyList<string> Panels);

    internal static readonly IReadOnlyList<Area> Areas =
    [
        new("console", "Console", "sliders", ["Interface", "Lyrics", "Pagination"]),
        new("playback", "Screen & playback", "tv-fill", ["Screens", "Video", "Break music", "Ads"]),
        new("venues", "New venues", "geo-alt-fill", ["New venues"]),
        new("system", "Media & system", "hdd-fill", ["Media", "FFmpeg", "Updates"]),
        new("beta", "Beta", "cone-striped", ["Beta"]),
    ];

    // The area shown.
    private string _area = "console";

    // settings-search.js lands them: with a search on, an area button goes to that area's matches,
    // and a jump to a panel the search hid clears the search first.
    private async Task ShowAreaAsync(string key)
    {
        _area = key;
        // The page scrolls as a whole, in the shell around settings pages.
        await JS.InvokeVoidAsync("KHostSettingsSearch.showArea", ".kh-shell", $".kh-app-settings__area[data-area='{key}']");
    }

    private Task JumpToAsync(string panel)
        => JS.InvokeVoidAsync("KHostSettingsSearch.jumpTo", "#" + PanelId(panel)).AsTask();

    /// <summary>A panel's element id, from its title.</summary>
    internal static string PanelId(string title)
        => "app-settings-panel-" + string.Join('-', System.Text.RegularExpressions.Regex.Split(title.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0));


    // Optional: only the windowed host registers it.
    private AppUpdateService? Updates { get; set; }

    private readonly SubscriptionSet _subscriptions = new();

    private IDisposable? _navigationGuard;

    // Set while leaving on the host's answer, so the guard does not stop the navigation it asked for.
    private bool _leaving;

    private AppSettings _model = new();
    private bool _restartRequired;
    private bool _saving;
    private string? _error;
    private string? _defaultMediaDirectory;
    private FFmpegStatus _ffmpegStatus = default!;
    private bool _checkingFFmpeg;
    private DateTimeOffset? _ffmpegCheckedAt;

    // The bounds the service clamps to on save, so the control and the store cannot disagree.
    // Qualified: the injected service is also called AppSettings on this page.
    private const int MinPageSize = KHost.UserInterface.Services.AppSettings.MinPageSize;
    private const int MaxPageSize = KHost.UserInterface.Services.AppSettings.MaxPageSize;

    protected override void OnInitialized()
    {
        _model = AppSettings.Current;
        _restartRequired = AppSettings.RestartRequired;
        _defaultMediaDirectory = AppSettings.DefaultMediaDirectory;
        _ffmpegStatus = FFmpeg.Status;

        Updates = Services.GetService<AppUpdateService>();
        if (Updates is not null)
            Updates.Changed += OnUpdateChanged;

        _subscriptions.Add(Broker.Subscribe<FFmpegChanged>(changed =>
        {
            _ffmpegStatus = FFmpeg.Status;
            _ = InvokeAsync(StateHasChanged);
        }));

        // Registered here rather than on first render: a navigation can be asked for before the
        // page has painted, and an unguarded one loses the edits without a word.
        _navigationGuard = Navigation.RegisterLocationChangingHandler(OnLocationChangingAsync);
    }

    private void OnUpdateChanged() => _ = InvokeAsync(StateHasChanged);

    private bool UpdateBusy => Updates?.Status is AppUpdateService.UpdateStatus.Checking or AppUpdateService.UpdateStatus.Downloading;

    /// <summary>The button's own words: what it is doing while it works, so greyed out never reads as broken.</summary>
    private string UpdateButtonText => Updates?.Status switch
    {
        AppUpdateService.UpdateStatus.Checking => "Checking…",
        AppUpdateService.UpdateStatus.Downloading => $"Downloading {Updates.Progress}%",
        _ => "Check for updates",
    };

    private Task CheckForUpdatesAsync() => Updates?.CheckNowAsync() ?? Task.CompletedTask;

    /// <summary>What the button's last press found, in words; null before it is pressed.</summary>
    private string? UpdateStatusText => Updates is not { } updates ? null : updates.Status switch
    {
        AppUpdateService.UpdateStatus.Unavailable => "Only an installed copy of KHost can update itself.",
        AppUpdateService.UpdateStatus.Checking => "Checking for a new version…",
        AppUpdateService.UpdateStatus.UpToDate => "KHost is up to date.",
        AppUpdateService.UpdateStatus.Downloading => $"Downloading KHost {updates.StatusVersion}: {updates.Progress}%",
        AppUpdateService.UpdateStatus.Ready => updates.InstallsOnClose
            ? $"KHost {updates.StatusVersion} is downloaded. It installs when you close KHost."
            : $"KHost {updates.StatusVersion} is downloaded. It installs the next time KHost starts.",
        AppUpdateService.UpdateStatus.Failed => $"Couldn't update: {updates.StatusMessage}",
        _ => null,
    };

    /// <summary>Compares to what is stored, so a field edited and put back reads as not dirty.</summary>
    private bool HasUnsavedChanges => _model != AppSettings.Current;

    private async ValueTask OnLocationChangingAsync(LocationChangingContext context)
    {
        if (_leaving || !HasUnsavedChanges) return;

        // Held rather than cancelled: the host has not chosen yet, and the target has to survive
        // long enough to be navigated to once they do.
        context.PreventNavigation();

        var target = context.TargetLocation;

        await Dialog.ShowUnsavedChangesAsync(
            onSave: async () =>
            {
                await SaveAsync();

                // A refused save keeps the host here with the reason on screen, rather than
                // carrying them away from settings that did not take.
                if (_error is null) LeaveTo(target);
            },
            onDiscard: () =>
            {
                LeaveTo(target);
                return Task.CompletedTask;
            });
    }

    private void LeaveTo(string target)
    {
        _leaving = true;
        Navigation.NavigateTo(target);
    }

    public void Dispose()
    {
        _navigationGuard?.Dispose();
        if (Updates is not null)
            Updates.Changed -= OnUpdateChanged;
        _subscriptions.Dispose();
    }

    private async Task InstallFFmpegAsync()
    {
        _ffmpegStatus = await FFmpeg.InstallAsync();

        if (_ffmpegStatus.Install.State == FFmpegInstallState.Succeeded)
            Flash.Show("FFmpeg installed. The next song uses it.");
    }

    private async Task CheckFFmpegAsync()
    {
        _checkingFFmpeg = true;
        try
        {
            _ffmpegStatus = await FFmpeg.CheckAsync();
            _ffmpegCheckedAt = Clock.GetLocalNow();
        }
        finally
        {
            _checkingFFmpeg = false;
        }
    }

    /// <summary>The FFmpeg directory's example, in this computer's own form: a Windows host shown
    /// <c>/usr/local/bin</c> has nothing to go on.</summary>
    internal static string FFmpegDirectoryExample(bool windows)
        => windows ? @"C:\ffmpeg\bin" : "/usr/local/bin";

    private string CheckSummary(DateTimeOffset checkedAt)
    {
        var missing = new[] { (_ffmpegStatus.FFmpeg, "FFmpeg"), (_ffmpegStatus.FFprobe, "FFprobe") }
            .Where(t => !t.Item1.IsUsable).Select(t => t.Item2).ToList();
        var outcome = missing.Count switch
        {
            0 => "FFmpeg and FFprobe found.",
            1 => $"{missing[0]} missing.",
            _ => "FFmpeg and FFprobe missing.",
        };
        return $"Checked at {checkedAt:T}: {outcome}";
    }

    // Qualified: the injected service is also called AppSettings on this page.
    private static IReadOnlyList<int> LeadInGraceChoices => KHost.UserInterface.Services.AppSettings.LeadInGraceChoices;

    private static string LeadInGraceLabel(int seconds) => seconds == 0 ? "Off" : $"{seconds} seconds";

    private static IReadOnlyList<double> AdDurationChoices => KHost.UserInterface.Services.AppSettings.AdDurationChoices;

    private static string AdDurationLabel(double seconds) => $"{seconds:0} seconds";

    // Every whole second the service accepts, so a stored value is always one of them.
    private static IReadOnlyList<int> SegmentSecondsChoices => [.. Enumerable.Range(
        KHost.UserInterface.Services.AppSettings.MinSegmentSeconds,
        KHost.UserInterface.Services.AppSettings.MaxSegmentSeconds - KHost.UserInterface.Services.AppSettings.MinSegmentSeconds + 1)];

    private static string SecondsLabel(int seconds) => seconds == 1 ? "1 second" : $"{seconds} seconds";

    private static IReadOnlyList<int> DynamicLeadInPauseChoices => KHost.UserInterface.Services.AppSettings.DynamicLeadInPauseChoices;

    /// <summary>Every loaded provider, plus the saved one when it is not loaded: an unmatched select
    /// value renders blank, and saving that would quietly pick something else.</summary>
    private IReadOnlyList<string> BreakMusicChoices
    {
        get
        {
            var loaded = BreakMusic.Providers.Select(provider => provider.SourceName).ToList();

            return AppSettings.Current.BreakMusicProvider is { } saved
                   && !loaded.Contains(saved, StringComparer.OrdinalIgnoreCase)
                ? [saved, .. loaded]
                : loaded;
        }
    }

    /// <summary>The host's own playlists read as such; a plugin's provider names itself.</summary>
    private string BreakMusicLabel(string source)
        => BreakMusic.Providers.FirstOrDefault(p => string.Equals(p.SourceName, source, StringComparison.OrdinalIgnoreCase)) is { } provider
            ? ReferenceEquals(provider, BreakMusic.LibraryProvider) ? $"{provider.DisplayName} playlist" : provider.DisplayName
            : $"{source}: not loaded";

    private static IReadOnlyList<int> GraphicsScaleChoices => GraphicsScaling.Heights;

    private static IReadOnlyList<VideoEncoderPreference> VideoEncoderChoices =>
        [VideoEncoderPreference.Auto, VideoEncoderPreference.Hardware, VideoEncoderPreference.Software];

    private static string VideoEncoderLabel(VideoEncoderPreference preference) => preference.ToString();

    private static IReadOnlyList<VenueBackgrounds> VenueBackgroundsChoices => [VenueBackgrounds.Basic, VenueBackgrounds.Advanced];

    private static string VenueBackgroundsLabel(VenueBackgrounds backgrounds) => $"{backgrounds} Backgrounds";

    private static string GraphicsScaleLabel(int height) => height switch
    {
        GraphicsScaling.Off => "Off",
        2160 => "4K",
        _ => $"{height}p",
    };

    private async Task SaveAsync()
    {
        _saving = true;
        _error = null;

        try
        {
            var result = await AppSettings.SaveAsync(_model);

            if (result.Saved)
            {
                Flash.Show("App settings saved.");
            }
            else
            {
                _error = result.Error;
                Flash.Show(_error ?? "App settings were not saved.", FlashType.Warning);
                // A refused setting must not keep looking changed, but every other edit stays as
                // typed to be saved again: putting back the whole page lost them all.
                if (result.Field is { } field)
                    PutBack(field);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not a refusal: the file could not be written, or a change it set off failed. Said here
            // and Save let go, or the button stays "Saving…" until the page is opened again; the
            // error keeps a save-and-leave on the page.
            Logger.LogWarning(ex, "App settings could not be saved");
            _error = "App settings could not be saved.";
            Flash.Show(_error, FlashType.Warning);
        }
        finally
        {
            _restartRequired = AppSettings.RestartRequired;
            _saving = false;
        }
    }

    /// <summary>Puts one setting back as stored; a name no setting has puts back nothing.</summary>
    private void PutBack(string field)
    {
        // Qualified: the injected service is also called AppSettings on this page.
        if (typeof(KHost.UserInterface.Services.AppSettings).GetProperty(field) is { CanRead: true, CanWrite: true } property)
            property.SetValue(_model, property.GetValue(AppSettings.Current));
    }
}
