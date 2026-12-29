using Bunit;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

// Global-using'd in both test projects, so no fixture needs a using to reach it.
namespace KHost.Tests.Shared;

/// <summary>What <see cref="KHostTestDefaults.AddKHostTestDefaults"/> registered, for a fixture to
/// stub or assert on.</summary>
internal sealed record KHostTestServices(
    IMessageBroker Broker,
    IFlashService Flash,
    IDialogService Dialogs,
    IUsersService Users,
    IMediaService Media);

/// <summary>The setup nearly every console component fixture repeats. An extension, not a base class:
/// <see cref="BunitContext"/>'s <c>Dispose</c> is not virtual, so a shared base could not own cleanup,
/// and a fixture whose setup differs simply does not call it.</summary>
internal static class KHostTestDefaults
{
    /// <summary>What App Settings reads as from now on, for a fixture on the default registration.</summary>
    public static void UseAppSettings(this BunitContext context, AppSettings settings)
    {
        // Read off the registration, not resolved: a fixture calls this while still adding services.
        var held = (AppSettingsHolder)context.Services.Last(d => d.ServiceType == typeof(AppSettingsHolder)).ImplementationInstance!;
        held.Value = settings;
    }

    /// <summary>Loose JS interop, a real broker, and a substitute for each service the record names.
    /// Pass a fixture's own instance to have that one registered instead. Call it first: a service
    /// registered afterwards replaces the default, one registered before is replaced by it.</summary>
    public static KHostTestServices AddKHostTestDefaults(
        this BunitContext context,
        IMessageBroker? broker = null,
        IFlashService? flash = null,
        IDialogService? dialogs = null,
        IUsersService? users = null,
        IMediaService? media = null)
    {
        // Panels call JS on first render; strict mode throws on every call nothing planned for.
        context.JSInterop.Mode = JSRuntimeMode.Loose;

        var services = new KHostTestServices(
            broker ?? new MessageBroker(NullLogger<MessageBroker>.Instance),
            flash ?? Substitute.For<IFlashService>(),
            dialogs ?? Substitute.For<IDialogService>(),
            users ?? Substitute.For<IUsersService>(),
            media ?? Substitute.For<IMediaService>());

        context.Services.AddSingleton(services.Broker);
        context.Services.AddSingleton(services.Flash);
        context.Services.AddSingleton(services.Dialogs);
        context.Services.AddSingleton<ICloseIntent>(new CloseIntent());
        // Nothing waiting: MainLayout's WhatsNewOpener stays quiet unless a fixture says otherwise.
        context.Services.AddSingleton(Substitute.For<KHost.UserInterface.Services.WhatsNew.IWhatsNew>());
        context.Services.AddSingleton(services.Users);
        context.Services.AddSingleton(services.Media);

        // Beta: short mode, off as a new install has it. A fixture testing it registers its own.
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.ShortMode.IShortModePlans>());
        context.Services.AddSingleton<KHost.Domain.Services.ShortMode.IShortPlayback>(new KHost.Domain.Services.ShortMode.ShortPlayback(services.Broker));

        // The real clock at its default cut-off: a panel counting tonight's tips needs one, and a
        // fixture testing that registers its own over a fake time.
        context.Services.AddSingleton<IShowNightClock>(
            new ShowNightClock(TimeProvider.System));

        // Every setting at its default; a fixture that needs one set registers its own after this.
        var held = new AppSettingsHolder();
        context.Services.AddSingleton(held);
        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(_ => held.Value with { });
        context.Services.AddSingleton(appSettings);

        // Moving a queued song to another singer: a fixture testing it registers its own.
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.IQueuedSongMover>());
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.NightLog.INightLog>());

        // Every file at its own level unless a test says otherwise.
        var songVolume = Substitute.For<KHost.Domain.Services.Playback.ISongVolumeControl>();
        songVolume.SongVolume.Returns(KHost.Domain.Services.Playback.SongVolumeLevels.Default);
        context.Services.AddSingleton(songVolume);
        var songVolumes = Substitute.For<KHost.Domain.Services.Playback.ISongVolumes>();
        songVolumes.ReadAsync(Arg.Any<Guid>()).Returns(KHost.Domain.Services.Playback.SongVolumeLevels.Default);
        songVolumes.Loaded.Returns(KHost.Domain.Services.Playback.SongVolumeLevels.Default);
        context.Services.AddSingleton(songVolumes);

        // No ad on: an ad fixture names its own.
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.Playback.ICurrentAd>());

        // No host picked, nobody in the Hosts group: the venue's own settings, as a new install has.
        // A fixture testing hosts registers its own.
        var hosts = Substitute.For<KHost.Domain.Services.Hosts.IHostsService>();
        hosts.ReadHostsAsync().Returns(Task.FromResult<IReadOnlyList<KHost.Abstractions.Models.KHostUser>>([]));
        hosts.ReadOverridesAsync(Arg.Any<Guid>()).Returns(_ => Task.FromResult(new System.Text.Json.Nodes.JsonObject()));
        context.Services.AddSingleton(hosts);

        // No venue selected, as a new install has: venue settings read as their defaults. A fixture
        // testing venues registers its own.
        context.Services.AddSingleton(Substitute.For<IVenuesService>());

        // The real per-window share of the selected venue's reading, over whichever venues service
        // the fixture registers.
        context.Services.AddScoped<SelectedVenueChanges>();

        // No media provider loaded: Edit Venue's Default search mode lists only "Remember". A fixture
        // testing search registers its own.
        var search = Substitute.For<IMediaSearchService>();
        search.Providers.Returns(new List<IMediaProvider>());
        context.Services.AddSingleton(search);

        // Remote sign-ups open, as at every launch.
        context.Services.AddSingleton<KHost.Domain.Services.IRemoteSignups>(
            new KHost.Domain.Services.RemoteSignups(services.Broker, NullLogger<KHost.Domain.Services.RemoteSignups>.Instance));

        // No song sung yet: the Sound Board's song row waits.
        context.Services.AddSingleton(Substitute.For<KHost.UserInterface.Services.ISoundBoardSong>());

        // Nobody moved up for a tip; a fixture testing the mark registers its own.
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.ITipMoves>());

        // Nobody pinned: a fixture testing pins registers its own.
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.IPinnedSingers>());
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.ISingerSkips>());

        // Nobody has sung before; a fixture testing the header's last-sang item registers its own.
        var lastSang = Substitute.For<KHost.Domain.Services.NightLog.ISingerLastSang>();
        lastSang.ReadAsync(Arg.Any<Guid>()).Returns((KHost.Domain.Services.NightLog.LastSang?)null);
        context.Services.AddSingleton(lastSang);

        // Nobody counting down to idle removal; a fixture testing the hourglass registers its own.
        var countdown = Substitute.For<KHost.Domain.Services.IIdleSingerCountdown>();
        countdown.TimeLeft(Arg.Any<Guid>()).Returns((TimeSpan?)null);
        context.Services.AddSingleton(countdown);

        // Mixer help off, as it ships (Beta); a fixture testing it registers its own.
        context.Services.AddSingleton(Substitute.For<KHost.Domain.Services.MixerHelp.IMixerHelp>());

        // The OS file dialog never opens in a test; a fixture testing Browse registers its own.
        context.Services.AddSingleton(Substitute.For<KHost.UserInterface.Services.INativeFilePicker>());

        // The real clock, as the host registers it; a fixture timing something registers a fake after this.
        context.Services.AddSingleton(TimeProvider.System);

        // The real shared queue read, over whatever IPerformanceService the fixture registers.
        context.Services.AddScoped<KHost.UserInterface.Services.IQueuedPerformances, KHost.UserInterface.Services.QueuedPerformances>();

        return services;
    }
}

/// <summary>The App Settings a fixture's panels read; see <see cref="KHostTestDefaults.UseAppSettings"/>.</summary>
internal sealed class AppSettingsHolder
{
    public AppSettings Value { get; set; } = new();
}
