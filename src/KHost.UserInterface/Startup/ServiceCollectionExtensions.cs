using KHost.Abstractions.Interactions;
using KHost.Abstractions.Interactions.Requests;
using KHost.Abstractions.Models;
using KHost.UserInterface.Interactions;
using KHost.UserInterface.Interactions.Handlers;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.RedirectProviders;
using KHost.UserInterface.Services.WhatsNew;
using KHost.UserInterface.Services.HostDisplay;

namespace KHost.UserInterface.Startup;

/// <summary>The registrations only this host needs — not <c>AddDomain</c>/<c>AddDataAccess</c>/
/// <c>AddPlugins</c>, which a plugin author would also expect to find in <c>ProjectExtensions</c>.</summary>
internal static class ServiceCollectionExtensions
{
    /// <summary>The UI-only services: nothing here is on a plugin's own boundary.</summary>
    internal static void AddUserInterfaceServices(this IServiceCollection services)
    {
        // Scoped, not singleton: a control's pick belongs to the circuit that made it, and a
        // reconnecting browser is a new session rather than one resuming yesterday's choices.
        services.AddScoped<IControlState, ControlState>();
        // Per circuit too: one read of the selected venue per change for every panel in the window.
        services.AddScoped<SelectedVenueChanges>();
        // Per console window too: its panels share one queue read per change.
        services.AddScoped<IQueuedPerformances, QueuedPerformances>();
        // Also by its own type: VenueBreakMusicModeMigration needs members kept off the interface.
        services.AddSingleton<AppSettingsService>();
        services.AddSingleton<IAppSettingsService>(sp => sp.GetRequiredService<AppSettingsService>());
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IAppInfoService, AppInfoService>();
        services.AddSingleton<IExternalLinkService, ExternalLinkService>();
        services.AddSingleton<IFileRevealService, FileRevealService>();
        services.AddSingleton<INativeFilePicker, NativeFilePicker>();
        services.AddSingleton<IMediaFolderReader, MediaFolderReader>();
        services.AddSingleton<IDisplaySwitcher, DisplaySwitcher>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IPluginPageTokens, PluginPageTokens>();
        services.AddSingleton<IReleaseNotesFeed, GithubReleaseNotesFeed>();
        services.AddSingleton<WhatsNewService>();
        services.AddSingleton<IWhatsNew>(sp => sp.GetRequiredService<WhatsNewService>());
        // Started with the host, so a square opened later still gets the theme the screen was sent on connect.
        services.AddSingleton<HostDisplayFeed>();
        services.AddHostedService(sp => sp.GetRequiredService<HostDisplayFeed>());
        services.AddHttpClient(GithubReleaseNotesFeed.HttpClientName, http =>
        {
            http.Timeout = TimeSpan.FromSeconds(20);
            // GitHub's API refuses a request with no User-Agent.
            http.DefaultRequestHeaders.UserAgent.ParseAdd("KHost/2.0 (+https://github.com/riddlemd/KHost)");
        });
        services.AddSingleton<ISoundBoardService, SoundBoardService>();
        // Starts with the host, so it hears the first song even if the board is never opened.
        services.AddSingleton<SoundBoardSong>();
        services.AddSingleton<ISoundBoardSong>(sp => sp.GetRequiredService<SoundBoardSong>());
        services.AddSingleton<KHost.Domain.Services.IStartsWithTheHost>(sp => sp.GetRequiredService<SoundBoardSong>());
        services.AddSingleton<IStartupRedirectProvider, SetupRedirectProvider>();
        services.AddSingleton<IStartupRedirectProvider, CliStartupRedirectProvider>();
    }

    /// <summary>Bridges <see cref="IInteractionDispatcher"/> requests into dialogs.</summary>
    internal static void AddInteractionHandlers(this IServiceCollection services)
    {
        services.AddSingleton<IInteractionDispatcher, DialogInteractionDispatcher>();
        services.AddSingleton<IInteractionHandler<EditMediaRequest, Media?>, EditMediaDialogHandler>();
        services.AddSingleton<IInteractionHandler<ShowLyricsRequest>, ShowLyricsDialogHandler>();
        services.AddSingleton<IInteractionHandler<ShowPluginTableRequest>, ShowPluginTableDialogHandler>();
        services.AddSingleton<IInteractionHandler<ShowPluginPageRequest>, ShowPluginPageDialogHandler>();
        services.AddSingleton<IInteractionHandler<ConfirmDuplicateSongRequest, bool>, ConfirmDuplicateSongHandler>();
        services.AddSingleton<IInteractionHandler<TextPromptRequest, IReadOnlyDictionary<string, string>?>, TextPromptDialogHandler>();
    }
}
