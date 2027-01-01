using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Pages;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Pages;

public class HomePageTests : BunitContext
{
    private const string NowPlayingSelector = ".kh-now-playing";

    private readonly ISingerQueueService _queue = Substitute.For<ISingerQueueService>();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly IBreakMusicService _breakMusic = Substitute.For<IBreakMusicService>();

    public HomePageTests()
    {
        this.AddKHostTestDefaults();

        _queue.Users.Returns([]);
        _playback.State.Returns(PlaybackState.Stopped);
        _playback.Position.Returns(TimeSpan.Zero);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings());

        var media = Substitute.For<IMediaService>();
        media.HasAnyAsync().Returns(true);

        // The queue panel labels rows by venue and reads the list on init. NSubstitute hands
        // back a task wrapping null without this, and the panel dereferences Items.
        var venues = Substitute.For<IVenuesService>();
        venues.ReadAllAsync(pageSize: 0).ReturnsForAnyArgs(new PaginatedResult<Venue>());

        Services.AddSingleton(_queue);
        Services.AddSingleton(_playback);
        Services.AddSingleton(Substitute.For<INextSingerCardService>());
        Services.AddSingleton(_breakMusic);
        Services.AddSingleton(media);
        Services.AddSingleton(appSettings);
        Services.AddSingleton(Substitute.For<ICacheService>());
        // The Now Playing panel reads a song's timing to draw who sings where.
        Services.AddSingleton(Substitute.For<ITimedLyricsService>());
        Services.AddSingleton(Substitute.For<IAdService>());
        // Same trap: with a singer queued the panel counts that singer's performances, and a
        // substitute's null list reaches Count() rather than an empty one.
        var performances = Substitute.For<IPerformanceService>();
        performances.ReadQueuedAsync().Returns([]);
        Services.AddSingleton(performances);
        Services.AddSingleton(venues);
    }

    /// <summary>The dashboard still works without panel resizing, but the log says why it is off.</summary>
    [Fact]
    public void APanelResizeScriptThatFails_IsLoggedWithItsCause()
    {
        var logs = this.RecordLogs();
        var failure = new Microsoft.JSInterop.JSException("panel-resize.js failed to load");
        Services.AddSingleton<Microsoft.JSInterop.IJSRuntime>(new ImportFailsJSRuntime("/js/panel-resize.js", failure));

        var page = Render<HomePage>();

        page.WaitForAssertion(() => Assert.Contains(logs.For(failure), entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning), TimeSpan.FromSeconds(5));
        Assert.NotNull(page.Find(NowPlayingSelector));
    }

    /// <summary>The Preview panel lives in the queue column, where the square can be the column's width.</summary>
    [Fact]
    public void Render_ThePreviewSitsUnderTheSingerQueue_NotInNowPlaying()
    {
        // Given the dashboard, with no venue selected (the panel's default is on)
        // When it renders
        var page = Render<HomePage>();

        // Then the queue column holds the queue, then the Preview panel, and Now Playing has no square
        var column = page.Find(".kh-app__col--queue").Children;
        Assert.Contains("kh-singer-queue-panel", column[0].ClassList);
        Assert.Contains("kh-preview-panel", column[1].ClassList);
        Assert.Empty(page.FindAll(".kh-now-playing .kh-host-display"));
    }

    [Fact]
    public void Render_NowPlayingsHeader_PutsThePreviewButtonLeftOfTheColorBlindOne()
    {
        // Given the dashboard
        // When it renders
        var page = Render<HomePage>();

        // Then the header's Preview panel button comes right before the color-blind one
        var buttons = page.FindAll(".kh-now-playing .kh-card__header button").Select(b => b.GetAttribute("aria-label")).ToList();
        var preview = buttons.IndexOf("Preview panel");
        Assert.True(preview >= 0);
        Assert.Equal("Color-blind friendly lyrics", buttons[preview + 1]);
    }

    /// <summary>Wanted most with nobody up, break music must not render only for a selected singer.</summary>
    [Fact]
    public void Render_NoSingersInTheQueue_StillShowsNowPlaying()
    {
        var page = Render<HomePage>();

        Assert.NotNull(page.Find(NowPlayingSelector));
    }

    [Fact]
    public void Render_SingersQueuedButNoneSelected_StillShowsNowPlaying()
    {
        _queue.Users.Returns([new KHostUser { Id = Guid.NewGuid(), Name = "Ada" }]);
        _queue.SelectedUser.Returns((KHostUser?)null);

        var page = Render<HomePage>();

        Assert.NotNull(page.Find(NowPlayingSelector));
    }

    /// <summary>Hands every import a module, as <see cref="ModuleRecordingJSRuntime"/> does, except the
    /// import of one script, which fails.</summary>
    private sealed class ImportFailsJSRuntime(string script, Exception failure) : Microsoft.JSInterop.IJSRuntime
    {
        private readonly ModuleRecordingJSRuntime _others = new();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => identifier == "import" && args is [string path, ..] && path == script
                ? ValueTask.FromException<TValue>(failure)
                : _others.InvokeAsync<TValue>(identifier, cancellationToken, args);
    }
}
