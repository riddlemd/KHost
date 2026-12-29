using Bunit;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>"What's new": the notes of the versions an update brought, read as it opens.</summary>
public class WhatsNewDialogTests : BunitContext
{
    private readonly IWhatsNew _whatsNew = Substitute.For<IWhatsNew>();
    private readonly IExternalLinkService _links = Substitute.For<IExternalLinkService>();
    private bool _closed;

    public WhatsNewDialogTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(_whatsNew);
        Services.AddSingleton(_links);
        _whatsNew.ReleasePageUrl(Arg.Any<string>()).Returns(c => $"https://github.com/riddlemd/KHost/releases/tag/v{c.Arg<string>()}");
    }

    private static ReleaseNotes Notes(string version, params NotesBlock[] blocks)
        => new(version, $"https://github.com/riddlemd/KHost/releases/tag/v{version}", blocks);

    private static NotesParagraph Para(string text) => new([new NotesInline(text)]);

    private IRenderedComponent<WhatsNewDialog> Open(WhatsNewRange range, params ReleaseNotes[] notes)
    {
        _whatsNew.ReadAsync(range, Arg.Any<CancellationToken>()).Returns(notes);
        return Render<WhatsNewDialog>(p => p
            .Add(d => d.IsOpen, true)
            .Add(d => d.Range, range)
            .Add(d => d.OnClose, () => _closed = true));
    }

    private static string Header(IRenderedComponent<WhatsNewDialog> cut) => cut.Find(".kh-dialog__header span").TextContent.Trim();

    [Fact]
    public void OneUpdate_SaysTheVersionAndWhereItCameFrom()
    {
        var cut = Open(new WhatsNewRange("2.6.0", "2.7.0"), Notes("2.7.0", Para("Closing asks.")));

        Assert.Equal("What's new in KHost 2.7.0", Header(cut));
        Assert.Equal("Updated from 2.6.0", cut.Find(".kh-whats-new-dialog__from").TextContent);
        Assert.Contains("Closing asks.", cut.Find(".kh-release-notes").TextContent);
        // One version: no version headings.
        Assert.Empty(cut.FindAll(".kh-whats-new-dialog__version"));
    }

    [Fact]
    public void SeveralUpdates_ShowEachVersion_NewestFirst()
    {
        var cut = Open(new WhatsNewRange("2.5.0", "2.7.0"),
            Notes("2.7.0", Para("Seven.")), Notes("2.6.0", Para("Six.")));

        Assert.Equal("What's new since 2.5.0", Header(cut));
        Assert.Equal("2 updates", cut.Find(".kh-whats-new-dialog__from").TextContent);
        Assert.Equal(["2.7.0", "2.6.0"], cut.FindAll(".kh-whats-new-dialog__version").Select(h => h.TextContent));
    }

    [Fact]
    public void FromAbout_HasNoStripUnderTheTitle()
    {
        var cut = Open(new WhatsNewRange(null, "2.7.0"), Notes("2.7.0", Para("Seven.")));

        Assert.Equal("What's new in KHost 2.7.0", Header(cut));
        Assert.Empty(cut.FindAll(".kh-dialog__subheader"));
    }

    [Fact]
    public void NoInternet_SaysSo_AndStillOffersGitHub()
    {
        var range = new WhatsNewRange("2.6.0", "2.7.0");
        _whatsNew.ReadAsync(range, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<ReleaseNotes>>(_ => throw new HttpRequestException("offline"));

        var cut = Render<WhatsNewDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.Range, range));

        Assert.Contains("Couldn't load what's new.", cut.Find(".kh-whats-new-dialog__status--failed").TextContent);
        cut.Find(".kh-whats-new-dialog__github-btn").Click();
        _links.Received(1).Open("https://github.com/riddlemd/KHost/releases/tag/v2.7.0");
    }

    [Fact]
    public void NoNotesForTheVersion_SaysSo()
    {
        var cut = Open(new WhatsNewRange(null, "2.7.5"));

        Assert.Contains("no notes for this version", cut.Find(".kh-whats-new-dialog__status").TextContent);
    }

    [Fact]
    public void AReleaseWithoutAWhatsNewSection_PointsToGitHub()
    {
        var cut = Open(new WhatsNewRange("2.4.0", "2.6.0"), Notes("2.6.0", Para("Six.")), Notes("2.5.0"));

        var elsewhere = cut.Find(".kh-whats-new-dialog__elsewhere");
        elsewhere.QuerySelector("a")!.Click();

        _links.Received(1).Open("https://github.com/riddlemd/KHost/releases/tag/v2.5.0");
    }

    [Fact]
    public void ReadOnGitHub_OpensTheNewestReleaseShown()
    {
        var cut = Open(new WhatsNewRange("2.5.0", "2.7.0"), Notes("2.7.0", Para("Seven.")), Notes("2.6.0", Para("Six.")));

        cut.Find(".kh-whats-new-dialog__github-btn").Click();

        _links.Received(1).Open("https://github.com/riddlemd/KHost/releases/tag/v2.7.0");
    }

    [Fact]
    public void Close_IsFocused_AndCloses()
    {
        var cut = Open(new WhatsNewRange(null, "2.7.0"), Notes("2.7.0", Para("Seven.")));

        var focused = Assert.Single(cut.FindAll("[autofocus]"));
        Assert.Equal("Close", focused.TextContent.Trim());
        focused.Click();

        Assert.True(_closed);
    }

    [Fact]
    public void Escape_Closes()
    {
        var cut = Open(new WhatsNewRange(null, "2.7.0"), Notes("2.7.0", Para("Seven.")));

        cut.Find("[data-kh-escape]").Click();

        Assert.True(_closed);
    }
}
