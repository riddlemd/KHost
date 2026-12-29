using Bunit;
using KHost.UserInterface.Components;
using KHost.UserInterface.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>Release notes drawn block by block: nothing in them reaches the page as markup.</summary>
public class ReleaseNotesViewTests : BunitContext
{
    private readonly IExternalLinkService _links = Substitute.For<IExternalLinkService>();

    public ReleaseNotesViewTests() => Services.AddSingleton(_links);

    private IRenderedComponent<ReleaseNotesView> Show(string markdown)
        => Render<ReleaseNotesView>(p => p.Add(v => v.Blocks, ReleaseNotesReader.WhatsNew("## What's new\n\n" + markdown)));

    [Fact]
    public void DrawsHeadingsListsAndStyles()
    {
        var cut = Show("**Queue**\n- **Skip** follows *steps* with `SkipSteps`.\n  - Nested.\n");

        Assert.Equal("Queue", cut.Find("h4.kh-release-notes__heading").TextContent);
        Assert.Equal("Skip", cut.Find("li strong").TextContent);
        Assert.Equal("steps", cut.Find("li em").TextContent);
        Assert.Equal("SkipSteps", cut.Find("li code").TextContent);
        Assert.Equal("Nested.", cut.Find("li ul li").TextContent.Trim());
    }

    /// <summary>Muted with controls: a clip never plays into the room's speakers by itself.</summary>
    [Fact]
    public void AVideo_IsMutedWithControls()
    {
        var video = Show("https://github.com/user-attachments/assets/c0c0f888-78d4-4457-ae32-eb1a2dd5f575\n").Find("video");

        Assert.Equal("https://github.com/user-attachments/assets/c0c0f888-78d4-4457-ae32-eb1a2dd5f575", video.GetAttribute("src"));
        Assert.True(video.HasAttribute("controls"));
        Assert.True(video.HasAttribute("muted"));
        Assert.False(video.HasAttribute("autoplay"));
    }

    /// <summary>The console can't play every video (no H.264): each one says where else to watch it.</summary>
    [Fact]
    public void AVideo_OffersTheReleasePage()
    {
        var cut = Render<ReleaseNotesView>(p => p
            .Add(v => v.Blocks, ReleaseNotesReader.WhatsNew("## What's new\n\nhttps://github.com/user-attachments/assets/c0c0f888\n"))
            .Add(v => v.PageUrl, "https://github.com/riddlemd/KHost/releases/tag/v2.8.0"));

        cut.Find(".kh-release-notes__video-elsewhere a").Click();

        _links.Received(1).Open("https://github.com/riddlemd/KHost/releases/tag/v2.8.0");
    }

    /// <summary>Through the host's own page (YouTube refuses the console's app:// page), with
    /// YouTube itself offered when it won't play.</summary>
    [Fact]
    public void AYouTubeLink_PlaysThroughTheHostsPage()
    {
        var cut = Show("https://youtu.be/aqz-KE-bpKQ\n");

        var source = cut.Find("iframe.kh-release-notes__youtube").GetAttribute("src");
        Assert.StartsWith("http://", source);
        Assert.EndsWith("/whats-new/youtube/aqz-KE-bpKQ", source);
        cut.Find(".kh-release-notes__video-elsewhere a").Click();
        _links.Received(1).Open("https://www.youtube.com/watch?v=aqz-KE-bpKQ");
    }

    [Fact]
    public void APicture_KeepsItsDescription()
    {
        var image = Show("![The dialog](https://github.com/user-attachments/assets/1234)\n").Find("img");

        Assert.Equal("The dialog", image.GetAttribute("alt"));
    }

    [Fact]
    public void ALink_OpensInTheSystemBrowser()
    {
        var cut = Show("See [the wiki](https://github.com/riddlemd/KHost/wiki).\n");

        cut.Find("a.kh-release-notes__link").Click();

        _links.Received(1).Open("https://github.com/riddlemd/KHost/wiki");
    }

    [Fact]
    public void Html_IsShownAsText_NotRun()
    {
        var cut = Show("<script>alert(1)</script><img src=x onerror=alert(1)> hi\n");

        Assert.Empty(cut.FindAll("script"));
        Assert.Empty(cut.FindAll("img"));
        Assert.Contains("<script>alert(1)</script>", cut.Find("p").TextContent);
    }
}
