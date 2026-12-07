using System.Collections.Concurrent;
using Bunit;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.MixerHelp;
using KHost.Domain.Services.QrCodes;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Work a dialog starts from a broker or field-change handler, which nothing awaits: a
/// failure in it must reach the log rather than vanish with the discarded task.</summary>
public class DialogBackgroundWorkLoggingTests : BunitContext
{
    private readonly MessageBroker _broker = new(NullLogger<MessageBroker>.Instance);

    public DialogBackgroundWorkLoggingTests() => this.AddKHostTestDefaults(broker: _broker);

    [Fact]
    public async Task MixerHelp_AFailedCloseOnTheNextSong_IsLogged()
    {
        var logger = new RecordingLogger<MixerHelpDialog>();
        var playback = Substitute.For<IPlaybackService>();
        var turn = Guid.NewGuid();
        playback.CurrentPerformance.Returns(new Performance { Id = turn });
        Services.AddSingleton(Substitute.For<IMixerHelp>());
        Services.AddSingleton(playback);
        Services.AddSingleton<ILogger<MixerHelpDialog>>(logger);
        var failure = new InvalidOperationException("close failed");
        var dialog = Render<MixerHelpDialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.PerformanceId, turn)
            .Add(d => d.OnClose, () => throw failure));

        playback.CurrentPerformance.Returns(new Performance { Id = Guid.NewGuid() });
        await _broker.PublishAsync(new PlaybackChanged());

        dialog.WaitForAssertion(() => Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception == failure));
    }

    [Fact]
    public async Task MixerHelp_AFailedRefresh_IsLogged()
    {
        var logger = new RecordingLogger<MixerHelpDialog>();
        var help = Substitute.For<IMixerHelp>();
        var song = Guid.NewGuid();
        Services.AddSingleton(help);
        Services.AddSingleton(Substitute.For<IPlaybackService>());
        Services.AddSingleton<ILogger<MixerHelpDialog>>(logger);
        var dialog = Render<MixerHelpDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.MediaId, song));
        var failure = new InvalidOperationException("measurement unreadable");
        help.StatusOf(song).Returns(_ => throw failure);

        await _broker.PublishAsync(new MixerHelpChanged(song));

        dialog.WaitForAssertion(() => Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception == failure));
    }

    /// <summary>Both Edit Venue previews redraw from the form's field changes; a post that fails
    /// (anything but the window going) is logged by each.</summary>
    [Fact]
    public void EditVenuePreviews_AFailedRedrawAfterAFieldChange_IsLogged()
    {
        var upNext = new RecordingLogger<EditVenueNextSinger>();
        var layout = new RecordingLogger<EditVenueScreenLayout>();
        Services.AddSingleton<ILogger<EditVenueNextSinger>>(upNext);
        Services.AddSingleton<ILogger<EditVenueScreenLayout>>(layout);
        var preview = AddEditVenueServices();
        var cut = Render<EditVenueDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Venue, new Venue { Name = "Test Venue", Settings = new Venue.VenueSettings() }));
        cut.WaitForAssertion(() => Assert.Contains(preview.Invocations, i => i.Identifier == "post"));
        var failure = new JSException("the frame went away");
        preview.SetupVoid("post", _ => true).SetException(failure);

        var opacity = cut.Find("#venue-next-panel-opacity");
        opacity.Change(opacity.QuerySelectorAll("option").Select(o => o.GetAttribute("value")).First(v => v != opacity.GetAttribute("value")));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains(upNext.Entries, e => e.Level == LogLevel.Error && e.Exception == failure);
            Assert.Contains(layout.Entries, e => e.Level == LogLevel.Error && e.Exception == failure);
        });
    }

    private BunitJSModuleInterop AddEditVenueServices()
    {
        var preview = JSInterop.SetupModule("/js/screen-preview.js");
        preview.Mode = JSRuntimeMode.Loose;

        Services.AddAppSettings();
        Services.AddScreenLayoutDrafts();
        var mediaPools = Substitute.For<IMediaPoolService>();
        mediaPools.ListsPools();
        var breakMusic = Substitute.For<IBreakMusicService>();
        breakMusic.Providers.Returns(new List<IBreakMusicProvider>());
        var visualisations = Substitute.For<IVisualisationPlaylistService>();
        visualisations.ListsPlaylists();
        var plugins = Substitute.For<IPluginRegistry>();
        plugins.Plugins.Returns([]);
        var uploader = Substitute.For<IMediaUploader>();
        uploader.ExtensionsFor(Arg.Any<IEnumerable<MediaType>>()).Returns([".png"]);
        Services.AddSingleton(breakMusic);
        Services.AddSingleton(Substitute.For<IQrCodePngExporter>());
        Services.AddSingleton(uploader);
        Services.AddSingleton(mediaPools);
        Services.AddSingleton(visualisations);
        Services.AddSingleton(plugins);
        return preview;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<(LogLevel Level, Exception? Exception)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, exception));
    }
}
