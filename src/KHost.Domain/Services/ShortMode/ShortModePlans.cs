using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using KHost.Abstractions.Messaging;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KHost.Domain.Services.ShortMode;

/// <summary>Announced when a song's short version changes: worked out, re-worked, or a switch flipped.</summary>
public sealed record ShortPlansChanged(Guid MediaId);

/// <summary>Where a song's short version stands, for the console.</summary>
public enum ShortPlanStatus
{
    /// <summary>Not looked at yet, or short mode is off.</summary>
    Unknown,

    /// <summary>The song's timing has no bars (not KaraFun, or a KaraFun plugin too old to send them).</summary>
    NotOffered,

    /// <summary>Being worked out, or waiting its turn.</summary>
    Working,

    /// <summary>Worked out; see the plan for whether there is anything to cut.</summary>
    Ready,

    /// <summary>Could not be worked out; the song plays in full.</summary>
    Failed,
}

/// <summary>Each song's short version: worked out in the background, kept in the cache, and switched
/// by the host (Beta: short mode).</summary>
/// <remarks>One file per song, <c>&lt;cache&gt;/short-mode/&lt;media id&gt;.json</c>, keyed by the
/// media row because that outlives a single-use song's file being deleted and fetched again. A song is
/// worked out again by itself when the rules or its backing track change, keeping a host's "off" on
/// any cut that comes out the same.</remarks>
public interface IShortModePlans
{
    /// <summary>App Settings → Beta → Short mode. Off: nothing is offered or worked out.</summary>
    bool Enabled { get; }

    /// <summary>Where the song stands, without starting anything.</summary>
    ShortPlanStatus StatusOf(Guid mediaId);

    /// <summary>The song's plan as it stands, from memory or its file; null when there is none.</summary>
    ShortPlan? Read(Guid mediaId);

    /// <summary>The song's plan when it was worked out from the backing track in <paramref name="stems"/>;
    /// null when there is none or it came from another track (a single-use song fetched again).</summary>
    Task<ShortPlan?> ReadForAsync(Media media, IReadOnlyList<StemSource> stems, CancellationToken cancellationToken = default);

    /// <summary>Whether the song can have a short version: its timing has bars. Read once, then
    /// remembered; a read that failed is asked again next time.</summary>
    Task<bool> IsOfferedAsync(Media media, CancellationToken cancellationToken = default);

    /// <summary>Starts working the song out in the background unless a current plan is already kept
    /// or one is under way. Returns at once; <see cref="ShortPlansChanged"/> says when it is done.</summary>
    void Request(Media media);

    /// <summary>Switches the intro trim; null when the song has no plan or no intro trim.</summary>
    Task<ShortPlan?> SetIntroAsync(Guid mediaId, bool on);

    /// <summary>Switches cut <paramref name="index"/> (song order); null when there is no such cut.</summary>
    Task<ShortPlan?> SetCutAsync(Guid mediaId, int index, bool on);

    /// <summary>Every switch back on. Nothing is listened to again.</summary>
    Task<ShortPlan?> ResetAsync(Guid mediaId);

    /// <summary>The timeline <paramref name="performance"/> would play to, or null to play in full:
    /// short mode off, the turn not marked Short, no plan yet, or nothing switched on to cut.</summary>
    ShortTimeline? TimelineFor(Performance performance);
}

/// <summary>Decodes a backing track to mono float samples at <see cref="BarAnalysis.SampleRate"/>.</summary>
public interface IBackingTrackDecoder
{
    Task<float[]> DecodeAsync(string input, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class ShortModePlans : IShortModePlans
{
    /// <summary>Bound to <c>Beta</c>, where App Settings writes the switch.</summary>
    public sealed class ServiceOptions
    {
        public const string SectionName = "Beta";

        public bool ShortMode { get; set; }
    }

    /// <summary>How long one song may take to be worked out (its render, read and decode) before it
    /// counts as failed, so a renderer or ffmpeg that hangs can't hold every later song.</summary>
    internal static readonly TimeSpan WorkDeadline = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ILogger<ShortModePlans> _logger;
    private readonly IOptionsMonitor<ServiceOptions> _options;
    private readonly ISongTiming _timing;
    private readonly IMediaRendererService _renderers;
    private readonly IStemStreamService _stems;
    private readonly IMediaStreamService _streams;
    private readonly IBackingTrackDecoder _decoder;
    private readonly IHttpClientFactory _http;
    private readonly IMessageBroker _broker;
    private readonly string _directory;
    private readonly TimeProvider _time;

    private readonly ConcurrentDictionary<Guid, ShortPlan> _plans = new();
    private readonly ConcurrentDictionary<Guid, ShortPlanStatus> _status = new();
    private readonly ConcurrentDictionary<Guid, bool> _offered = new();

    /// <summary>One song at a time: working one out decodes it whole, and the show comes first.</summary>
    private readonly SemaphoreSlim _work = new(1, 1);

    /// <summary>Switch flips and plan writes, so two flips never write over each other.</summary>
    private readonly SemaphoreSlim _write = new(1, 1);

    /// <param name="directory">Defaults to <c>short-mode</c> in the cache. A test passes its own.</param>
    public ShortModePlans(
        ILogger<ShortModePlans> logger,
        IOptionsMonitor<ServiceOptions> options,
        ISongTiming timing,
        IMediaRendererService renderers,
        IStemStreamService stems,
        IMediaStreamService streams,
        IBackingTrackDecoder decoder,
        IHttpClientFactory http,
        IMessageBroker broker,
        string? directory = null,
        TimeProvider? time = null)
    {
        _logger = logger;
        _options = options;
        _timing = timing;
        _renderers = renderers;
        _stems = stems;
        _streams = streams;
        _decoder = decoder;
        _http = http;
        _broker = broker;
        _directory = directory ?? Path.Combine(AppPaths.Cache, "short-mode");
        _time = time ?? TimeProvider.System;
    }

    public bool Enabled => _options.CurrentValue.ShortMode;

    public ShortPlanStatus StatusOf(Guid mediaId)
    {
        if (_status.TryGetValue(mediaId, out var status)) return status;
        if (_offered.TryGetValue(mediaId, out var offered) && !offered) return ShortPlanStatus.NotOffered;

        return Read(mediaId) is not null ? ShortPlanStatus.Ready : ShortPlanStatus.Unknown;
    }

    /// <remarks>A plan from other rules is not one: every caller then asks for a new one, which keeps
    /// the old plan's off switches.</remarks>
    public ShortPlan? Read(Guid mediaId)
    {
        if (_plans.TryGetValue(mediaId, out var held)) return held;

        if (ReadFile(mediaId) is not { RulesVersion: ShortModeRules.Version } plan) return null;

        _plans[mediaId] = plan;
        return plan;
    }

    public async Task<ShortPlan?> ReadForAsync(Media media, IReadOnlyList<StemSource> stems, CancellationToken cancellationToken = default)
    {
        if (Read(media.Id) is not { } plan) return null;
        if (stems.FirstOrDefault(stem => stem.Role == AudioTrackRole.Music) is not { } music) return plan;

        string hash;
        try
        {
            // Not fetched while the song loads: a track served over http is checked when worked out.
            var input = _stems.ResolveStemInput(music.Url);
            if (IsWebAddress(input)) return plan;

            hash = await HashAsync(input, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Can't tell: played as kept, as before there was a check.
            _logger.LogWarning(ex, "Could not check the backing track of '{Title}' against its short version", media.Title);
            return plan;
        }

        if (hash == plan.AudioHash) return plan;

        _logger.LogInformation("The backing track of '{Title}' changed since its short version was worked out", media.Title);
        return null;
    }

    public async Task<bool> IsOfferedAsync(Media media, CancellationToken cancellationToken = default)
    {
        if (!Enabled) return false;
        if (_offered.TryGetValue(media.Id, out var known)) return known;

        // A song never downloaded has no timing to read yet; asked again once it has.
        if (!File.Exists(media.FilePath)) return false;

        TimedLyrics? lyrics;
        try { lyrics = await _timing.GetTimingAsWrittenAsync(media.FilePath, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not read the timing of '{Title}' for its short version", media.Title);
            return false;
        }

        var offered = lyrics is { Bars.Count: >= 2 } && ShortModeRules.Sung(lyrics).Count > 0;
        _offered[media.Id] = offered;
        return offered;
    }

    public void Request(Media media)
    {
        if (!Enabled || StatusOf(media.Id) == ShortPlanStatus.Working) return;

        _status[media.Id] = ShortPlanStatus.Working;
        _broker.Announce(new ShortPlansChanged(media.Id));

        _ = Task.Run(() => WorkOutAsync(media), CancellationToken.None);
    }

    public Task<ShortPlan?> SetIntroAsync(Guid mediaId, bool on)
        => ChangeAsync(mediaId, plan => plan.Intro is { } intro ? plan with { Intro = intro with { On = on } } : null);

    public Task<ShortPlan?> SetCutAsync(Guid mediaId, int index, bool on)
        => ChangeAsync(mediaId, plan => index >= 0 && index < plan.Cuts.Count
            ? plan with { Cuts = [.. plan.Cuts.Select((cut, i) => i == index ? cut with { On = on } : cut)] }
            : null);

    public Task<ShortPlan?> ResetAsync(Guid mediaId) => ChangeAsync(mediaId, plan => plan.AllOn());

    public ShortTimeline? TimelineFor(Performance performance)
    {
        if (!Enabled || !performance.Short || Read(performance.MediaId) is not { } plan) return null;

        var timeline = plan.Timeline();
        return timeline.IsFull ? null : timeline;
    }

    private async Task<ShortPlan?> ChangeAsync(Guid mediaId, Func<ShortPlan, ShortPlan?> change)
    {
        await _write.WaitAsync();
        try
        {
            if (Read(mediaId) is not { } plan || change(plan) is not { } changed) return null;

            await WriteAsync(mediaId, changed);
        }
        finally
        {
            _write.Release();
        }

        _broker.Announce(new ShortPlansChanged(mediaId));
        return Read(mediaId);
    }

    private async Task WorkOutAsync(Media media)
    {
        await _work.WaitAsync();
        try
        {
            // Waited on as well as told: a renderer may ignore the token. Work it carries on with
            // stops at its next step, and closes its session as it goes.
            using var deadline = new CancellationTokenSource(WorkDeadline, _time);
            var plan = await PlanAsync(media, deadline.Token).WaitAsync(deadline.Token);
            _status[media.Id] = plan is null ? ShortPlanStatus.NotOffered : ShortPlanStatus.Ready;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Gave up working out the short version of '{Title}' after {Deadline}; it plays in full", media.Title, WorkDeadline);
            _status[media.Id] = ShortPlanStatus.Failed;
        }
        catch (Exception ex)
        {
            // Never the song: it plays in full.
            _logger.LogWarning(ex, "Could not work out the short version of '{Title}'; it plays in full", media.Title);
            _status[media.Id] = ShortPlanStatus.Failed;
        }
        finally
        {
            _work.Release();
        }

        _broker.Announce(new ShortPlansChanged(media.Id));
    }

    /// <summary>The song's plan, kept as it is when still current, else worked out and written.
    /// Null when the song has no bars to cut on.</summary>
    private async Task<ShortPlan?> PlanAsync(Media media, CancellationToken cancellationToken)
    {
        if (!await IsOfferedAsync(media, cancellationToken)) return null;

        // As written: the lyrics offset moves the words for a lagging display, while the cuts
        // belong to the audio, on its bars.
        var lyrics = await _timing.GetTimingAsWrittenAsync(media.FilePath, cancellationToken)
                     ?? throw new InvalidOperationException("The song's timing went away.");

        var rendition = await _renderers.RenderAsync(new MediaRenderRequest
        {
            FilePath = media.FilePath,
            Target = new RenderTarget { MixesStems = true },
        }, cancellationToken);

        try
        {
            var music = rendition.Stems.FirstOrDefault(stem => stem.Role == AudioTrackRole.Music)
                        ?? throw new InvalidOperationException("The song has no separate backing track.");
            var input = _stems.ResolveStemInput(music.Url);
            var hash = await HashAsync(input, cancellationToken);

            if (Read(media.Id) is { } kept && kept.RulesVersion == ShortModeRules.Version && kept.AudioHash == hash)
                return kept;

            var started = _time.GetTimestamp();
            var samples = await _decoder.DecodeAsync(input, cancellationToken);
            var (intro, cuts, left) = ShortModeRules.Plan(lyrics.Bars, ShortModeRules.Sung(lyrics), BarAnalysis.Of(samples, lyrics.Bars));

            var plan = new ShortPlan
            {
                RulesVersion = ShortModeRules.Version,
                AudioHash = hash,
                CreatedUtc = _time.GetUtcNow().UtcDateTime,
                DurationSeconds = lyrics.DurationSeconds,
                Intro = intro,
                Cuts = cuts,
                LeftInFull = left,
            };

            // From the file, so a plan from older rules hands its switches on too.
            plan = CarrySwitches(ReadFile(media.Id), plan, BarLength(lyrics.Bars));

            // Work given up on writes nothing.
            await _write.WaitAsync(cancellationToken);
            try { await WriteAsync(media.Id, plan); }
            finally { _write.Release(); }

            _logger.LogInformation(
                "Worked out the short version of '{Title}' in {Elapsed} ms: {Cuts} cut(s), intro {Intro}, {Left} stretch(es) left in full",
                media.Title, (int)_time.GetElapsedTime(started).TotalMilliseconds, cuts.Count,
                intro is null ? "as written" : $"from {intro.StartAt:0.##} s", left.Count);

            return plan;
        }
        finally
        {
            if (rendition.Session is { } session)
            {
                try { await _streams.CloseAsync(session.Id); }
                catch (Exception ex) { _logger.LogWarning(ex, "Failed to close media stream {SessionId}", session.Id); }
            }
        }
    }

    /// <summary>A host's "off" kept on any cut (and the intro) that comes out within a bar of where
    /// it was.</summary>
    internal static ShortPlan CarrySwitches(ShortPlan? before, ShortPlan after, double barSeconds)
    {
        if (before is null) return after;

        bool Same(double a, double b) => Math.Abs(a - b) <= barSeconds + 1e-6;

        return after with
        {
            Intro = after.Intro is { } intro && before.Intro is { } old && Same(intro.StartAt, old.StartAt)
                ? intro with { On = old.On }
                : after.Intro,
            Cuts = [.. after.Cuts.Select(cut =>
                before.Cuts.FirstOrDefault(old => Same(old.From, cut.From) && Same(old.To, cut.To)) is { } match
                    ? cut with { On = match.On }
                    : cut)],
        };
    }

    private static double BarLength(IReadOnlyList<double> bars)
    {
        if (bars.Count < 2) return 0;

        var lengths = bars.Zip(bars.Skip(1), (a, b) => b - a).Order().ToList();
        return lengths[lengths.Count / 2];
    }

    /// <remarks>A stem in a host session is a file; one a renderer serves itself is an http address,
    /// read from there (ffmpeg decodes either).</remarks>
    private async Task<string> HashAsync(string input, CancellationToken cancellationToken = default)
    {
        if (!IsWebAddress(input))
        {
            await using var file = File.OpenRead(input);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
        }

        using var client = _http.CreateClient();
        using var response = await client.GetAsync(input, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(body, cancellationToken));
    }

    private static bool IsWebAddress(string input)
        => Uri.TryCreate(input, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>The song's file as it is on disk, whatever rules made it; null when there is none or
    /// it can't be read.</summary>
    private ShortPlan? ReadFile(Guid mediaId)
    {
        var path = PathOf(mediaId);
        if (!File.Exists(path)) return null;

        try
        {
            return JsonSerializer.Deserialize<ShortPlan>(File.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A cache file: worked out again rather than trusted half-read.
            _logger.LogWarning(ex, "Could not read the short version of media {MediaId}; it will be worked out again", mediaId);
            return null;
        }
    }

    /// <summary>Atomic: written beside and moved over, so a reader never sees half a plan.</summary>
    private async Task WriteAsync(Guid mediaId, ShortPlan plan)
    {
        Directory.CreateDirectory(_directory);

        var path = PathOf(mediaId);
        var temporary = path + ".tmp";

        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(plan, Json));
        File.Move(temporary, path, overwrite: true);

        _plans[mediaId] = plan;
    }

    private string PathOf(Guid mediaId) => Path.Combine(_directory, $"{mediaId:N}.json");
}
