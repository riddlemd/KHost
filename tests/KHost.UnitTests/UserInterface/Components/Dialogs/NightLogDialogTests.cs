using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Common.Monetary;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using KHost.UnitTests.Domain.Services.NightLog;
using KHost.UserInterface.Components.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Tonight's log: the totals, the rows, the filters, and no export until the paid tier.</summary>
public class NightLogDialogTests : BunitContext
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 5, 48, 0, TimeSpan.Zero);

    private readonly RecordingNightLog _log = new();
    private readonly IPlaybackService _playback = Substitute.For<IPlaybackService>();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Guid _ann = Guid.NewGuid();
    private readonly Guid _luis = Guid.NewGuid();

    public NightLogDialogTests()
    {
        var services = this.AddKHostTestDefaults();
        _ = services;
        _time.SetLocalTimeZone(TimeZoneInfo.Utc);
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddSingleton<INightLog>(_log);
        Services.AddSingleton(_playback);
        Services.AddSingleton<TimeProvider>(_time);

        var start = Now.UtcDateTime.AddHours(-3);
        _log.Record(new NightEvent { Kind = NightEventKind.AppStarted, OccurredAt = start });
        _log.Record(new NightEvent { Kind = NightEventKind.SingerJoined, OccurredAt = start.AddMinutes(5), SingerId = _ann, SingerName = "Ann Lee", FirstTime = true });
        _log.Record(new NightEvent { Kind = NightEventKind.BreakMusicTrack, OccurredAt = start.AddMinutes(6), SongTitle = "Warm Up" });
        _log.Record(new NightEvent { Kind = NightEventKind.SongSung, OccurredAt = start.AddMinutes(20), SingerId = _ann, SingerName = "Ann Lee",
            SongTitle = "Midnight Highway", SongArtist = "The Static Lines", PlayedSeconds = 228, WaitSeconds = 780 });
        _log.Record(new NightEvent { Kind = NightEventKind.SongSung, OccurredAt = start.AddMinutes(30), SingerId = _luis, SingerName = "Luis",
            SongTitle = "Cactus Lullaby", PlayedSeconds = 200, WaitSeconds = 360 });
        _log.Record(new NightEvent { Kind = NightEventKind.Tip, OccurredAt = start.AddMinutes(40), SingerId = _luis, SingerName = "Luis", AmountInCents = 500 });
    }

    private IRenderedComponent<NightLogDialog> RenderDialog(bool allowExport = false)
        => Render<NightLogDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.AllowExport, allowExport));

    private static List<string> RowTexts(IRenderedComponent<NightLogDialog> cut)
        => [.. cut.FindAll(".kh-night-log-dialog__row .kh-night-log-dialog__event").Select(td => td.TextContent.Trim())];

    [Fact]
    public void Header_CountsSongsAndSingers_InTheBadgesHover()
    {
        var cut = RenderDialog();

        Assert.Equal("2 sung tonight · 2 singers", cut.Find(".kh-night-log-dialog__totals").GetAttribute("title"));
    }

    [Fact]
    public void Stats_SayTheNightsFigures()
    {
        var cut = RenderDialog();
        var stats = cut.Find(".kh-night-log-dialog__stats").TextContent;

        Assert.Contains("3 h 00 min", stats);
        Assert.Contains("1 first time", stats);
        Assert.Contains("Average wait 10 min", stats);
        Assert.Contains($"{500.CentsToCurrencyString()} in tips", stats);
    }

    [Fact]
    public void Rows_AreTonightsEventsNewestFirst_WithBreakMusicHiddenAtFirst()
    {
        var cut = RenderDialog();
        var rows = RowTexts(cut);

        Assert.Equal(5, rows.Count);
        Assert.StartsWith("Luis · Tipped", rows[0]);
        Assert.StartsWith("Ann Lee · Sang “Midnight Highway” – The Static Lines", rows[2]);
        Assert.Contains("3:48 · waited 13 min", rows[2]);
        Assert.StartsWith("Ann Lee · Joined the queue", rows[3]);
        Assert.Contains("first time", rows[3]);
        Assert.Equal("KHost started", rows[4]);
        Assert.DoesNotContain(rows, r => r.Contains("Warm Up"));
    }

    [Fact]
    public void HourHeadings_RunNewestFirstToo()
    {
        _log.Record(new NightEvent { Kind = NightEventKind.SignupsLocked, OccurredAt = Now.UtcDateTime.AddMinutes(-1) });

        var hours = RenderDialog().FindAll(".kh-night-log-dialog__hour").Select(h => h.TextContent.Trim()).ToList();

        Assert.Equal(["5 AM", "3 AM", "2 AM"], hours);
    }

    [Fact]
    public void AChip_ShowsAndHidesItsKind()
    {
        var cut = RenderDialog();

        cut.Find($"[data-category='{NightLogCategory.BreakMusicAndAds}']").Click();
        Assert.Contains(RowTexts(cut), r => r.Contains("Warm Up"));

        cut.Find($"[data-category='{NightLogCategory.Songs}']").Click();
        Assert.DoesNotContain(RowTexts(cut), r => r.StartsWith("Ann Lee · Sang"));
    }

    [Fact]
    public void TheSingerFilter_KeepsOneSingersEvents()
    {
        var cut = RenderDialog();

        cut.Find(".kh-night-log-dialog__singer").Change(_luis.ToString());

        Assert.All(RowTexts(cut), r => Assert.StartsWith("Luis", r));
        Assert.Equal(2, RowTexts(cut).Count);
    }

    [Fact]
    public void Search_MatchesTheWords()
    {
        var cut = RenderDialog();

        cut.Find(".kh-night-log-dialog__search").Input("cactus");

        Assert.Single(RowTexts(cut));
    }

    [Fact]
    public void TheSongOnTheMic_ShowsAsSingingNow()
    {
        var media = new Media { Title = "Copper Moon", Artist = "Neon Harbor", FilePath = "/c.mp4" };
        _playback.CurrentPerformance.Returns(new Performance { SingerId = _ann });
        _playback.CurrentMedia.Returns(media);
        _playback.CurrentSingerName.Returns("Ann Lee");
        _playback.State.Returns(PlaybackState.Playing);
        _playback.Position.Returns(TimeSpan.FromSeconds(132));

        var cut = RenderDialog();

        var now = System.Text.RegularExpressions.Regex.Replace(cut.Find(".kh-night-log-dialog__row--now .kh-night-log-dialog__event").TextContent, @"\s+", " ").Trim();
        Assert.Equal("Ann Lee · Singing now “Copper Moon” – Neon Harbor on now", now);
        Assert.Contains("kh-night-log-dialog__row--now", cut.FindAll(".kh-night-log-dialog__row")[0].ClassList);
    }

    [Fact]
    public void Export_IsNotOffered_UnlessAllowed()
    {
        Assert.Empty(RenderDialog().FindAll(".kh-night-log-dialog__export"));
        Assert.Single(RenderDialog(allowExport: true).FindAll(".kh-night-log-dialog__export"));
    }

    [Fact]
    public void Export_WhenAllowed_SavesTonightAsCsv()
    {
        var module = JSInterop.SetupModule("/js/night-log.js");
        module.SetupVoid("downloadText", _ => true);

        RenderDialog(allowExport: true).Find(".kh-night-log-dialog__export").Click();

        var call = Assert.Single(module.Invocations, i => i.Identifier == "downloadText");
        Assert.Equal("night-log-2026-12-24.csv", call.Arguments[0]);
        Assert.StartsWith(string.Join(',', NightLogCsv.Header), (string)call.Arguments[1]!);
    }

    [Fact]
    public void ANewEvent_IsShownWithoutReopening()
    {
        var cut = RenderDialog();

        _log.Record(new NightEvent { Kind = NightEventKind.SignupsLocked, OccurredAt = Now.UtcDateTime.AddMinutes(-1) });
        Services.GetRequiredService<KHost.Abstractions.Messaging.IMessageBroker>().Announce(new NightLogChanged());

        cut.WaitForAssertion(() => Assert.Contains(RowTexts(cut), r => r == "Remote sign-ups locked"));
    }
}
