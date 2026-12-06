using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;
using KHost.Common.Display;
using Microsoft.Extensions.Logging;
using KHost.Common.Media;

namespace KHost.LocalScreen;

/// <summary>The player that puts the song out of a screen, over an HTML &lt;video&gt; on the host's
/// HLS stream: transport, position and level.</summary>
/// <remarks>Nothing is decoded here; every property is a cache of what the page last reported. The
/// transport members ask; the state properties follow once the page reports back, so reading
/// <see cref="IsPlaying"/> straight after <see cref="Play"/> may still say false.</remarks>
internal sealed class StreamMediaPlayer
{
    private readonly ILogger<StreamMediaPlayer> _logger;
    private readonly Lock _lock = new();

    private MediaInfo? _info;
    private TimeSpan _position;
    private TimeSpan _duration;
    private bool _isPlaying;
    private bool _isHolding;
    private float _volume = 1.0f;

    /// <summary>How a payload is spelled for the page, which reads camelCase throughout.</summary>
    /// <remarks>Every hand-written payload here already spells its keys that way; a model sent
    /// whole would otherwise arrive in PascalCase and read as undefined on every field.</remarks>
    private static readonly JsonSerializerOptions _browserJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>How a component's content is spelled for the page: the web defaults (camelCase), with
    /// enums as kebab-case words (a marquee segment's kind is <c>singer</c>, not 1).</summary>
    private static readonly JsonSerializerOptions _contentJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    /// <summary>Song position the current stream's zero maps to; added to reported positions.</summary>
    private TimeSpan _streamStartOffset;

    /// <summary>Stream seconds times this are song seconds. The page never learns of it.</summary>
    private double _rate = 1.0;

    /// <summary>This machine's clock plus this equals the host's. Near zero on the host's own box.</summary>
    private TimeSpan _clockOffset;

    private string? _backgroundUrl;
    private bool _backgroundPlaying;
    private float _backgroundVolume = 1f;

    /// <summary>Host-clock instant <see cref="_position"/> was sampled at, per the page's stamp.</summary>
    private DateTime? _sampledAtUtc;

    /// <summary>The loaded media played to its end; not raised by <see cref="Stop"/>.</summary>
    public event EventHandler? PlaybackEnded;

    /// <summary>A lead-in hold began or ran out. Raised so the host hears it at once rather than on
    /// the next periodic report, which would leave its clock running into the hold meanwhile.</summary>
    public event EventHandler? HoldingChanged;

    /// <summary>The background track played out. How the host knows to pick the next one.</summary>
    public event EventHandler? BackgroundEnded;

    /// <summary>Set by the host once the window exists; delivers a JSON command to the page.</summary>
    public Action<string>? SendToBrowser { get; set; }

    public StreamMediaPlayer(ILogger<StreamMediaPlayer> logger) => _logger = logger;

    /// <summary>What is known about the loaded media, or null if nothing is loaded.</summary>
    public MediaInfo? Info { get { lock (_lock) return _info; } }

    /// <summary>Whether the media is playing now.</summary>
    public bool IsPlaying { get { lock (_lock) return _isPlaying; } }

    /// <summary>Current playback position in the song, as last reported while playing.</summary>
    public TimeSpan Position { get { lock (_lock) return _position; } }

    /// <summary>Total duration of the loaded media; zero when nothing is loaded or the length is not
    /// known yet.</summary>
    public TimeSpan Duration { get { lock (_lock) return _duration; } }

    /// <summary>Whether the page is holding the song back before its start, as last reported.</summary>
    public bool IsHolding { get { lock (_lock) return _isHolding; } }

    /// <summary>Host-clock instant <see cref="Position"/> was sampled at, or null before a report.</summary>
    public DateTime? SampledAtUtc { get { lock (_lock) return _sampledAtUtc; } }

    /// <summary>Output level: 0.0 silent to 1.0 full.</summary>
    public float Volume
    {
        get { lock (_lock) return _volume; }
        set
        {
            lock (_lock) _volume = value;
            Send(new { type = "volume", value });
        }
    }

    /// <summary>Points the page at a host stream rather than a file load: nothing local is opened.</summary>
    /// <remarks>Stems, when there are any, are what the page actually plays — the host has not mixed
    /// them and <paramref name="url"/> is only what a page that cannot mix would fall back to. Null
    /// when there is no fallback at all: the page's own "load" handler never reaches its HLS element
    /// for a stems-only load, so a null here never needs one either.</remarks>
    public void LoadStream(
        string? url,
        TimeSpan streamStartOffset,
        int tempo = 0,
        IReadOnlyList<StemSource>? stems = null,
        bool pixelated = false,
        IReadOnlyList<ShortPiece>? pieces = null,
        bool reload = false)
    {
        var rate = StreamRate.FromTempo(tempo);

        lock (_lock)
        {
            _info = new MediaInfo { FilePath = url ?? string.Empty };
            _streamStartOffset = streamStartOffset;
            _rate = rate;
            _position = streamStartOffset;
            _duration = TimeSpan.Zero;
            _isPlaying = false;
            _isHolding = false;
        }

        _logger.LogInformation(
            "Loading stream {Url} at offset {Offset} with {Stems} stem(s)",
            url, streamStartOffset, stems?.Count ?? 0);

        // The stream's zero against the song, and how fast it runs against it: the words the
        // overlay draws are written in song time, and a stream opened at a seek starts at zero.
        Send(new
        {
            type = "load",
            url,
            songOffsetSeconds = streamStartOffset.TotalSeconds,
            rate,
            pixelated,
            // The same song opened again, which leaves the "Up next" card up; a new one takes it down.
            reload,
            pieces = pieces?.Select(p => new { from = p.From, to = p.To }).ToArray(),
            stems = (stems ?? []).Select(s => new
            {
                role = s.Role.ToString(),
                voice = s.Voice,
                url = s.Url,
                volume = s.Volume,
            }).ToArray(),
        });
    }

    /// <summary>Swaps the short version's pieces mid-song (Beta: short mode).</summary>
    public void SetShortPieces(IReadOnlyList<ShortPiece> pieces)
    {
        _logger.LogInformation("Short version retimed to {Pieces} piece(s)", pieces.Count);
        Send(new { type = "short-pieces", pieces = pieces.Select(p => new { from = p.From, to = p.To }).ToArray() });
    }

    /// <summary>Moves one voice where the page is mixing; nothing is re-encoded.</summary>
    public void SetStemVolume(AudioTrackRole role, string? voice, int volume)
    {
        _logger.LogInformation("Stem {Role} ({Voice}) to {Volume}", role, voice ?? "no voice", volume);
        Send(new { type = "stem-volume", role = role.ToString(), voice, volume });
    }

    /// <summary>Kept here, not in the page: it turns the page's own report stamps into host time.</summary>
    public void SetClockOffset(TimeSpan offset)
    {
        lock (_lock) _clockOffset = offset;

        // ScreenClient already logs each sync at Information, with its round trip.
        _logger.LogDebug("Clock offset to host: {Offset}", offset);
    }

    /// <summary>Points the second channel at a stream with no song position of its own.</summary>
    public void LoadBackground(string url, bool autoPlay)
    {
        lock (_lock)
        {
            _backgroundUrl = url;
            _backgroundPlaying = autoPlay;
        }

        _logger.LogInformation("Loading background stream {Url}", url);
        Send(new { type = "bg-load", url, autoplay = autoPlay });
    }

    public void PlayBackground()
    {
        lock (_lock) _backgroundPlaying = true;
        Send(new { type = "bg-play" });
    }

    public void PauseBackground()
    {
        lock (_lock) _backgroundPlaying = false;
        Send(new { type = "bg-pause" });
    }

    public void StopBackground(TimeSpan? fadeDuration = null)
    {
        lock (_lock)
        {
            _backgroundUrl = null;
            _backgroundPlaying = false;
        }

        Send(new { type = "bg-stop", fadeMs = fadeDuration?.TotalMilliseconds ?? 0 });
    }

    public float BackgroundVolume
    {
        get { lock (_lock) return _backgroundVolume; }
        set
        {
            lock (_lock) _backgroundVolume = value;
            Send(new { type = "bg-volume", value });
        }
    }

    public string? BackgroundUrl { get { lock (_lock) return _backgroundUrl; } }
    public bool IsBackgroundPlaying { get { lock (_lock) return _backgroundPlaying; } }

    /// <summary>Puts a still up: nothing opens or plays, so only the host clock takes it down.</summary>
    /// <remarks>An ad's still is said to be one: the page puts the venue's picture back after a song,
    /// never the ad the song was loaded over.</remarks>
    public void ShowImage(string url, ImageScaling scaling, bool ad = false)
    {
        _logger.LogInformation("Showing {Kind} {Url} scaled {Scaling}", ad ? "ad still" : "still", url, scaling);

        // Lowercased here rather than in the page: the page should not have to know the enum's
        // spelling, only the CSS word it maps to.
        Send(new { type = "show-image", url, scaling = scaling.ToString().ToLowerInvariant(), ad });
    }

    /// <summary>Takes the still down; for a song the page keeps it to put back when the song stops.</summary>
    public void HideImage(bool forSong = false)
    {
        Send(new { type = "hide-image", forSong });
    }

    /// <summary>The whole band in one message.</summary>
    /// <remarks>Recomputed every queue/venue change, sent complete: no partial state to keep.</remarks>
    public void SetTimedLyrics(SetTimedLyricsCommand command)
    {
        _logger.LogInformation("Lyric timing {State}",
            command.Lyrics is null ? "cleared" : $"{(command.Replacing ? "replaced" : "set")}, {command.Lyrics.Pages.Count} page(s)");

        // Sent whole, as the host's own model: the page draws it and nothing here reshapes it.
        Send(new
        {
            type = "timed-lyrics", lyrics = command.Lyrics, intro = command.Intro, leadInSeconds = command.LeadInSeconds,
            replacing = command.Replacing, progress = ProgressMessage(command.Progress),
        });
    }

    /// <summary>The page's own shape for the lyric progress, its mode lowercased. Where it goes is the
    /// layout's (the lyric-progress component), not the progress's.</summary>
    private static object? ProgressMessage(ScreenLyricProgress? progress) => progress is null ? null : new
    {
        mode = progress.Mode.ToString().ToLowerInvariant(),
        lastWordSeconds = progress.LastWordSeconds,
        durationSeconds = progress.DurationSeconds,
        lanes = progress.Lanes.Select(lane => new
        {
            color = lane.Color,
            spans = lane.Spans.Select(span => new { start = span.StartSeconds, end = span.EndSeconds }),
        }),
    };

    public void SetVisualiser(SetVisualiserCommand command)
    {
        _logger.LogInformation("Visualiser {State}",
            command.Enabled
                ? $"on, {(command.VideoUrl is not null ? "a video" : command.BuiltIn is not null ? $"built-in '{command.BuiltIn}'" : command.PresetUrl is null ? $"preset '{command.PresetName}'" : "an imported preset")}"
                  + $" at {command.Brightness}% brightness, {command.Saturation}% colour"
                  + (command.VideoUrl is null ? $", {command.Sensitivity}% sensitivity" : "")
                  + (command.LevelsUrl is null ? "" : ", with host levels")
                : "off");

        Send(VisualiserMessage(command));
    }

    /// <summary>The page's own shape for a visualiser, sent alone for a song and inside the card for
    /// one behind it.</summary>
    private static object VisualiserMessage(SetVisualiserCommand command) => new
    {
        type = "visualiser", enabled = command.Enabled,
        presetName = command.PresetName, presetUrl = command.PresetUrl,
        // Lowercased here, as show-image's scaling is: the page knows its own words, not this enum.
        builtIn = command.BuiltIn, barCount = command.BarCount,
        colourScheme = command.ColourScheme.ToString().ToLowerInvariant(), colour = command.Colour,
        brightness = command.Brightness, saturation = command.Saturation, sensitivity = command.Sensitivity,
        levels = command.LevelsUrl, videoUrl = command.VideoUrl, venuePalette = command.VenuePalette,
    };

    /// <summary>The venue's colours; a null leaves that part in the page's own colour.</summary>
    public void SetScreenTheme(SetScreenThemeCommand command)
    {
        _logger.LogInformation("Screen theme: background {Background}, sung words {Sung}",
            command.Background ?? "own", command.LyricsSung ?? "own");

        Send(new
        {
            type = "screen-theme",
            background = command.Background,
            lyricsSung = command.LyricsSung,
            lyricsUnsung = command.LyricsUnsung,
            lyricsOutline = command.LyricsOutline,
            introText = command.IntroText,
            introOutline = command.IntroOutline,
            nextSingerText = command.NextSingerText,
            nextSingerName = command.NextSingerName,
            nextSingerPanel = command.NextSingerPanel,
            nextSingerPanelEdgeColour = command.NextSingerPanelEdgeColour,
            nextSingerWordEdgeColour = command.NextSingerWordEdgeColour,
            nextSingerPanelOpacity = command.NextSingerPanelOpacity,
            nextSingerPanelBlur = command.NextSingerPanelBlur,
            nextSingerPanelEdge = command.NextSingerPanelEdge,
            nextSingerWordEdge = command.NextSingerWordEdge,
            nextSingerFullStrengthLines = command.NextSingerFullStrengthLines,
            nextSingerNameSize = command.NextSingerNameSize,
            breakMusicCardText = command.BreakMusicCardText,
            breakMusicCardBackground = command.BreakMusicCardBackground,
            qrCodeFrame = command.QrCodeFrame,
            qrCodeCaption = command.QrCodeCaption,
        });
    }

    /// <summary>Where every component goes, how big and when; the page decides the moment itself and
    /// places again on every one of these, a draft's edits included.</summary>
    public void SetScreenLayout(SetScreenLayoutCommand command)
    {
        _logger.LogInformation("Screen layout: {Placed} of {Count} component(s) placed",
            command.Items.Count(p => p.Slot != ScreenSlot.Off), command.Items.Count);

        // In the wire keys ScreenComponents gives each component and moment: the page matches them
        // by name, and a component it cannot name is left out rather than sent as a key it would misread.
        Send(new
        {
            type = "screen-layout",
            items = command.Items
                .Select(p => (Placement: p, Key: ComponentKey(p.Item)))
                .Where(p => p.Key is not null)
                .Select(p => new
                {
                    key = p.Key,
                    name = ScreenComponents.Info(p.Placement.Item).Name,
                    row = WireWord(p.Placement.Slot),
                    order = p.Placement.Order,
                    size = WireWord(p.Placement.Size),
                    moments = ScreenComponents.Moments.Where(m => p.Placement.Moments.HasFlag(m.Moment)).Select(m => m.Key),
                }),
            topGap = command.TopGap,
            bottomGap = command.BottomGap,
            edgeMargins = new { top = command.MarginTop, bottom = command.MarginBottom, left = command.MarginLeft, right = command.MarginRight },
            draft = command.Draft,
        });
    }

    /// <summary>What one component shows now, whole; null content takes it off the screen.</summary>
    public void SetScreenComponent(SetScreenComponentCommand command)
    {
        var key = ComponentKey(command.Item);
        if (key is null)
        {
            _logger.LogWarning("Screen component {Item} has no key this screen knows; not sent", command.Item);
            return;
        }

        _logger.LogInformation("Screen component {Key}: {State}", key, command.Content is null ? "nothing" : command.Content.GetType().Name);

        // The content as the host's own model, in the page's camelCase; the page reads its fields by
        // name and has no use for the type tag that rides along.
        Send(new
        {
            type = "screen-component",
            key,
            content = command.Content is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(command.Content, _contentJson),
        });
    }

    /// <summary>Whether someone is singing: what the page cannot tell from its own clock when it
    /// works out the moment of the night.</summary>
    public void SetScreenState(SetScreenStateCommand command)
    {
        _logger.LogInformation("Screen state: {Performance}",
            command.PerformanceUnderWay ? "performance under way" : "no performance");

        Send(new
        {
            type = "screen-state",
            performanceUnderWay = command.PerformanceUnderWay,
        });
    }

    /// <summary>A component's wire key, or null for one this screen does not know.</summary>
    private static string? ComponentKey(ScreenItem item) => ScreenComponents.All.FirstOrDefault(c => c.Item == item)?.Key;

    /// <summary>An enum value as the page's word: kebab-case (<c>ExtraLarge</c> is <c>extra-large</c>).</summary>
    private static string WireWord<TEnum>(TEnum value) where TEnum : struct, Enum
        => JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    /// <summary>Puts who is up on the screen, in place of the venue's card.</summary>
    /// <remarks>Nothing takes it down: the next thing drawn replaces it, which is how it survives
    /// a host who announces and then waits.</remarks>
    public void HideNextSinger()
    {
        _logger.LogInformation("Next singer card down");
        Send(new { type = "hide-next-singer" });
    }

    public void ShowNextSinger(ShowNextSingerCommand command)
    {
        _logger.LogInformation("Next singer card: {Singer}, over {Background}", command.Singer, command.Background);

        Send(new
        {
            type = "next-singer",
            singer = command.Singer,
            song = command.Song,
            artist = command.Artist,
            background = command.Background.ToString().ToLowerInvariant(),
            visualiser = command.Visualiser is null ? null : VisualiserMessage(command.Visualiser),
        });
    }

    /// <summary>The host is the clock and the only way to stop this screen.</summary>
    /// <remarks>Losing it pauses rather than running unattended, and says so instead of frozen.</remarks>
    public void SetHostLost(bool lost)
    {
        _logger.LogWarning("Host {State}", lost ? "lost" : "back");

        // The bed is paused with the song: nothing here can pick the next track or stop this one
        // while the host is away, so leaving it running would strand it playing to an empty desk.
        if (lost)
        {
            Pause();
            PauseBackground();
        }

        Send(new { type = "hostLost", lost });
    }

    /// <summary>Starts or resumes playback from the current position.</summary>
    public void Play() => Send(new { type = "play" });

    /// <summary>Pauses playback, preserving the current position.</summary>
    public void Pause() => Send(new { type = "pause" });

    /// <summary>Stops playback, fading out over <paramref name="fadeDuration"/>. Null stops at once, as
    /// <c>StopCommand</c> promises: the host waits out only the fade it asked for.</summary>
    public void Stop(TimeSpan? fadeDuration = null)
        => Send(new { type = "stop", fadeMs = fadeDuration?.TotalMilliseconds ?? 0 });

    /// <summary>A move within the stream the page already holds: no encode restart. Stays playing
    /// or paused, whichever it was.</summary>
    public void Seek(TimeSpan position)
    {
        TimeSpan offset;
        double rate;
        lock (_lock) { offset = _streamStartOffset; rate = _rate; }

        var within = (position - offset) / rate;
        Send(new { type = "seek", position = Math.Max(0, within.TotalSeconds) });
    }

    /// <summary>Applies a status report from the page. Returns true if it was understood.</summary>
    public bool HandleBrowserMessage(string message)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            return HandleBrowserMessage(document.RootElement, message);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The same, for a caller that has already parsed the message to route it.</summary>
    public bool HandleBrowserMessage(JsonElement root, string message)
    {
        if (!root.TryGetProperty("type", out var typeProperty)) return false;

        switch (typeProperty.GetString())
        {
            case "state":
                _logger.LogDebug("<- browser {Json}", message);
                bool holdingMoved;
                lock (_lock)
                {
                    var reportedHolding = root.TryGetProperty("holding", out var h) && h.GetBoolean();
                    holdingMoved = reportedHolding != _isHolding;
                    _isHolding = reportedHolding;

                    var reported = TimeSpan.FromSeconds(root.GetProperty("position").GetDouble());
                    _position = ToSongTime(reported);
                    _isPlaying = root.GetProperty("playing").GetBoolean();

                    // The page stamps in its own clock; the offset makes it host-comparable.
                    _sampledAtUtc = root.TryGetProperty("sampledAtEpochMs", out var stamp)
                        ? DateTime.UnixEpoch.AddMilliseconds(stamp.GetDouble()) + _clockOffset
                        : null;

                    // Unknown until the playlist gains an ENDLIST, so zero means "not yet".
                    if (root.TryGetProperty("duration", out var d) && d.GetDouble() > 0)
                        _duration = ToSongTime(TimeSpan.FromSeconds(d.GetDouble()));
                }

                if (holdingMoved) HoldingChanged?.Invoke(this, EventArgs.Empty);
                return true;

            case "ended":
                lock (_lock)
                {
                    _isPlaying = false;
                    _isHolding = false;

                    // Stamped at the end itself, not at the last periodic report: the host drops an
                    // end sampled before its own last seek or rebuild as belonging to the old stream.
                    if (root.TryGetProperty("position", out var endedAt))
                        _position = ToSongTime(TimeSpan.FromSeconds(endedAt.GetDouble()));
                    if (root.TryGetProperty("sampledAtEpochMs", out var endedStamp))
                        _sampledAtUtc = DateTime.UnixEpoch.AddMilliseconds(endedStamp.GetDouble()) + _clockOffset;
                }
                PlaybackEnded?.Invoke(this, EventArgs.Empty);
                return true;

            // Kept off the song's state on purpose: routing this through "ended" would run the
            // singer's performance to completion because a bed track finished.
            case "bg-ended":
                lock (_lock) _backgroundPlaying = false;
                BackgroundEnded?.Invoke(this, EventArgs.Empty);
                return true;

            // Information, not Debug: a screen that goes silent after a sleep is explained only here.
            case "wake":
                _logger.LogInformation(
                    "Screen woke after about {Seconds}s asleep, holding {Holding}",
                    root.TryGetProperty("asleepSeconds", out var asleep) ? asleep.GetDouble() : 0,
                    root.TryGetProperty("holding", out var holding) ? holding.GetString() : "unknown");
                return true;

            case "audio-rebuilt":
                _logger.LogInformation(
                    "Rebuilt the stem mix after a wake at {Position}s, {Transport}, audio {AudioState}",
                    root.TryGetProperty("position", out var at) ? at.GetDouble() : 0,
                    root.TryGetProperty("playing", out var playing) && playing.GetBoolean() ? "playing" : "paused",
                    root.TryGetProperty("audioState", out var audio) ? audio.GetString() : "unknown");
                return true;

            case "error":
                var text = root.TryGetProperty("message", out var m) ? m.GetString() ?? "unknown" : "unknown";
                _logger.LogError("Player error: {Message}", text);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Where a moment in the current stream falls in the song. Call under <see cref="_lock"/>.</summary>
    private TimeSpan ToSongTime(TimeSpan streamTime) => _streamStartOffset + (streamTime * _rate);

    private void Send(object payload)
    {
        var json = JsonSerializer.Serialize(payload, _browserJson);
        _logger.LogDebug("-> browser {Json}", json);
        SendToBrowser?.Invoke(json);
    }

    /// <summary>What is known about the loaded media.</summary>
    internal sealed class MediaInfo
    {
        /// <summary>The path or URL the player loaded.</summary>
        public required string FilePath { get; init; }
    }
}
