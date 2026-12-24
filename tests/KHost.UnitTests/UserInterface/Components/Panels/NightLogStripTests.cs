using Bunit;
using KHost.Abstractions.Messaging;
using KHost.DataAccess.Models;
using KHost.Domain.Services.NightLog;
using KHost.UnitTests.Domain.Services.NightLog;
using KHost.UserInterface.Components.Panels;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Panels;

/// <summary>The strip under the Singer Queue: tonight's figures, kept current, and a way into the Night Log.</summary>
public class NightLogStripTests : BunitContext
{
    private readonly RecordingNightLog _log = new();
    private readonly KHostTestServices _services;

    public NightLogStripTests()
    {
        _services = this.AddKHostTestDefaults();
        Services.AddSingleton<INightLog>(_log);

        var ann = Guid.NewGuid();
        _log.Record(new NightEvent { Kind = NightEventKind.SingerJoined, SingerId = ann, OccurredAt = DateTime.UtcNow });
        _log.Record(new NightEvent { Kind = NightEventKind.SongSung, SingerId = ann, OccurredAt = DateTime.UtcNow });
        _log.Record(new NightEvent { Kind = NightEventKind.SongSung, SingerId = Guid.NewGuid(), OccurredAt = DateTime.UtcNow });
    }

    private static string Text(IRenderedComponent<NightLogStrip> strip)
        => System.Text.RegularExpressions.Regex.Replace(strip.Find(".kh-night-log-strip").TextContent, @"\s+", " ").Trim();

    [Fact]
    public void ShowsTonightsSongsAndSingers()
    {
        var strip = Render<NightLogStrip>();

        Assert.Equal("2 sung 2 singers Night Log", Text(strip));
        Assert.Equal("Night Log: 2 sung tonight, 2 singers", strip.Find(".kh-night-log-strip").GetAttribute("aria-label"));
    }

    [Fact]
    public void OneSinger_IsSingular()
    {
        var log = new RecordingNightLog();
        log.Record(new NightEvent { Kind = NightEventKind.SingerJoined, SingerId = Guid.NewGuid() });
        Services.AddSingleton<INightLog>(log);

        Assert.Equal("0 sung 1 singer Night Log", Text(Render<NightLogStrip>()));
    }

    [Fact]
    public void ANewEvent_UpdatesTheFigures()
    {
        var strip = Render<NightLogStrip>();

        _log.Record(new NightEvent { Kind = NightEventKind.SongSung, SingerId = Guid.NewGuid() });
        Services.GetRequiredService<IMessageBroker>().Announce(new NightLogChanged());

        strip.WaitForAssertion(() => Assert.Equal("3 sung 3 singers Night Log", Text(strip)));
    }

    [Fact]
    public void Clicking_OpensTheNightLog()
    {
        Render<NightLogStrip>().Find(".kh-night-log-strip").Click();

        _services.Dialogs.Received(1).ShowNightLogAsync();
    }
}
