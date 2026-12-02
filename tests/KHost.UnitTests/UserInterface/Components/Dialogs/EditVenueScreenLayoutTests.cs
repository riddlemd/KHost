using System.Text.Json.Nodes;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Common.Display;
using KHost.Domain.Services;
using KHost.Domain.Services.Displays;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>The venue dialog's Screen layout section: a table generated from the component
/// descriptions (two rows with their gaps, then what is off), the screen's own page as the preview,
/// the starting layouts, the edge margin, and the draft on the real screen.</summary>
public class EditVenueScreenLayoutTests : BunitContext
{
    private const string Module = "/js/screen-preview.js";

    private readonly IScreenLayoutDraftService _drafts = Substitute.For<IScreenLayoutDraftService>();

    public EditVenueScreenLayoutTests()
    {
        this.AddKHostTestDefaults();
        Services.AddSingleton(_drafts);
    }

    public static TheoryData<ScreenItem> AllComponents() => [.. ScreenComponents.All.Select(c => c.Item)];

    // ── The table ──

    /// <summary>Classic: singer and song on the top's left, code and card on its right; lyric bar and
    /// marquee below; up next and the logo off. No gap line: a component's place says its side.</summary>
    [Fact]
    public void TheTable_ListsEachRowLeftToRight_ThenWhatIsOff()
    {
        var cut = Render(Model(Template("classic")));

        Assert.Equal(
        [
            "row:Top", "SingerName", "SongTitle", "GuestQrCode", "BreakMusicCard",
            "row:Bottom", "LyricProgress", "Marquee",
            "row:Off", "UpNext", "VenueLogo",
        ], Lines(cut));
        Assert.Empty(cut.FindAll("tr[data-gap]"));
        Assert.Equal(
            ["Left", "Left", "Right", "Right"],
            cut.FindAll("tr[data-item]").Take(4).Select(tr => tr.GetAttribute("data-side")));
    }

    [Fact]
    public void TheTable_HasOneRowPerComponent()
    {
        var cut = Render(Model());

        Assert.Equal(
            ScreenComponents.All.Select(c => c.Item.ToString()).Order(),
            cut.FindAll("tbody tr[data-item]").Select(row => row.GetAttribute("data-item")!).Order());
    }

    [Theory, MemberData(nameof(AllComponents))]
    public void EveryComponent_IsNamedAndDescribedAsItsDescriptionSays(ScreenItem item)
    {
        var info = ScreenComponents.Info(item);
        var cut = Render(Model());

        var name = cut.Find($"tr[data-item={item}] .kh-screen-layout__name");

        Assert.Equal(info.Name, name.QuerySelector(".kh-hint__title")!.TextContent);
        Assert.Contains(info.Description, name.QuerySelector(".kh-hint__text")!.TextContent);
    }

    /// <summary>A badge goes in a row's left or right side; a band (marquee, lyric bar) only in a
    /// row, since it stretches between the sides.</summary>
    [Theory, MemberData(nameof(AllComponents))]
    public void ThePlaceChoice_IsASideOfARow_OrARowForABand(ScreenItem item)
    {
        var cut = Render(Model());

        var options = cut.FindAll($"tr[data-item={item}] select option");

        if (ScreenComponents.Info(item).IsBand)
        {
            Assert.Equal(["Top", "Bottom", "Off"], options.Select(o => o.GetAttribute("value")));
            Assert.Equal(["Top", "Bottom", "Off"], options.Select(o => o.TextContent));
        }
        else
        {
            Assert.Equal(["Top-Left", "Top-Right", "Bottom-Left", "Bottom-Right", "Off"], options.Select(o => o.GetAttribute("value")));
            Assert.Equal(["Top left", "Top right", "Bottom left", "Bottom right", "Off"], options.Select(o => o.TextContent));
        }
    }

    /// <summary>Put in a side, a component joins it next to the middle of the row, and the place it
    /// left closes up.</summary>
    [Fact]
    public void ChoosingASide_PutsTheComponentNextToTheMiddle()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        // The singer, from the top's left to the bottom's left: left of the bands.
        cut.Find("tr[data-item=SingerName] select").Change("Bottom-Left");
        Assert.Equal([ScreenItem.SingerName, ScreenItem.LyricProgress, ScreenItem.Marquee], Row(model, ScreenSlot.Bottom));
        Assert.Equal(ScreenRowSide.Left, model.Layout.SideOf(ScreenItem.SingerName));
        Assert.Equal([ScreenItem.SongTitle, ScreenItem.GuestQrCode, ScreenItem.BreakMusicCard], Row(model, ScreenSlot.Top));
        Assert.Equal(1, model.Layout.TopGap);

        // The card, from the top's right to its left: after the song, next to the middle.
        cut.Find("tr[data-item=BreakMusicCard] select").Change("Top-Left");
        Assert.Equal([ScreenItem.SongTitle, ScreenItem.BreakMusicCard, ScreenItem.GuestQrCode], Row(model, ScreenSlot.Top));
        Assert.Equal(2, model.Layout.TopGap);

        // And back to the right: before the code, next to the middle.
        cut.Find("tr[data-item=BreakMusicCard] select").Change("Top-Right");
        Assert.Equal([ScreenItem.SongTitle, ScreenItem.BreakMusicCard, ScreenItem.GuestQrCode], Row(model, ScreenSlot.Top));
        Assert.Equal(1, model.Layout.TopGap);
        Assert.Equal(ScreenRowSide.Right, model.Layout.SideOf(ScreenItem.BreakMusicCard));
    }

    /// <summary>In a row with a band, a right-side badge sits right of the band, and the split agrees.</summary>
    [Fact]
    public void ABadgeOnTheRightOfABandRow_SitsAfterTheBands()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        cut.Find("tr[data-item=GuestQrCode] select").Change("Bottom-Right");

        Assert.Equal([ScreenItem.LyricProgress, ScreenItem.Marquee, ScreenItem.GuestQrCode], Row(model, ScreenSlot.Bottom));
        Assert.Equal(0, model.Layout.BottomGap);
        Assert.Equal("Bottom-Right", cut.Find("tr[data-item=GuestQrCode] select").GetAttribute("value"));
    }

    [Fact]
    public void TurningAComponentOff_ClosesUpItsRow()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        cut.Find("tr[data-item=GuestQrCode] select").Change(nameof(ScreenSlot.Off));

        Assert.Equal(ScreenSlot.Off, model.Layout.Find(ScreenItem.GuestQrCode).Slot);
        Assert.Equal([ScreenItem.SingerName, ScreenItem.SongTitle, ScreenItem.BreakMusicCard], Row(model, ScreenSlot.Top));
        Assert.Equal(2, model.Layout.TopGap);
        Assert.Contains("GuestQrCode", Lines(cut).SkipWhile(l => l != "row:Off"));
    }

    [Fact]
    public void PlacingAComponentThatWasOff_PutsItInTheSideChosen()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        cut.Find("tr[data-item=UpNext] select").Change("Top-Left");

        Assert.Equal([ScreenItem.SingerName, ScreenItem.SongTitle, ScreenItem.UpNext, ScreenItem.GuestQrCode, ScreenItem.BreakMusicCard], Row(model, ScreenSlot.Top));
        Assert.Equal(ScreenRowSide.Left, model.Layout.SideOf(ScreenItem.UpNext));
    }

    /// <summary>The arrows move a component along its own side only; crossing to the other side is
    /// the place choice's job.</summary>
    [Fact]
    public void TheArrows_MoveAComponentAlongItsSide_NeverAcross()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        cut.Find("tr[data-item=SingerName] button[data-move=right]").Click();
        Assert.Equal([ScreenItem.SongTitle, ScreenItem.SingerName, ScreenItem.GuestQrCode, ScreenItem.BreakMusicCard], Row(model, ScreenSlot.Top));
        Assert.Equal(2, model.Layout.TopGap);

        // At the middle end of its side: no further.
        Assert.True(cut.Find("tr[data-item=SingerName] button[data-move=right]").HasAttribute("disabled"));

        cut.Find("tr[data-item=BreakMusicCard] button[data-move=left]").Click();
        Assert.Equal([ScreenItem.SongTitle, ScreenItem.SingerName, ScreenItem.BreakMusicCard, ScreenItem.GuestQrCode], Row(model, ScreenSlot.Top));
        Assert.Equal(2, model.Layout.TopGap);
    }

    /// <summary>A row's bands move among themselves: which is on top of the stack.</summary>
    [Fact]
    public void TheArrows_OnABand_SwapTheStack()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        cut.Find("tr[data-item=LyricProgress] button[data-move=right]").Click();

        Assert.Equal([ScreenItem.Marquee, ScreenItem.LyricProgress], Row(model, ScreenSlot.Bottom));
    }

    [Fact]
    public void TheArrows_StopAtTheEndsOfTheSide()
    {
        var cut = Render(Model(Template("classic")));

        Assert.True(cut.Find("tr[data-item=SingerName] button[data-move=left]").HasAttribute("disabled"));
        Assert.False(cut.Find("tr[data-item=SingerName] button[data-move=right]").HasAttribute("disabled"));
        Assert.True(cut.Find("tr[data-item=SongTitle] button[data-move=right]").HasAttribute("disabled"));
        Assert.True(cut.Find("tr[data-item=GuestQrCode] button[data-move=left]").HasAttribute("disabled"));
        Assert.True(cut.Find("tr[data-item=BreakMusicCard] button[data-move=right]").HasAttribute("disabled"));
        Assert.True(cut.Find("tr[data-item=Marquee] button[data-move=right]").HasAttribute("disabled"));

        // Off is in no row, so there is nowhere along it to go.
        Assert.Empty(cut.FindAll("tr[data-item=UpNext] button[data-move]"));
    }

    /// <summary>A layout saved with a badge between two bands, or a split that disagrees with the
    /// bands, opens tidied: left side, bands, right side, each component keeping its side.</summary>
    [Fact]
    public void AnUntidySavedLayout_OpensInTheEditorsOrder()
    {
        var layout = ScreenLayouts.Normalise(new ScreenLayout
        {
            Items =
            [
                new() { Item = ScreenItem.LyricProgress, Slot = ScreenSlot.Bottom, Order = 0 },
                new() { Item = ScreenItem.GuestQrCode, Slot = ScreenSlot.Bottom, Order = 1 },
                new() { Item = ScreenItem.Marquee, Slot = ScreenSlot.Bottom, Order = 2 },
                new() { Item = ScreenItem.SingerName, Slot = ScreenSlot.Bottom, Order = 3 },
            ],
            BottomGap = 3,
        });
        var model = Model(layout);
        Render(model);

        Assert.Equal([ScreenItem.LyricProgress, ScreenItem.Marquee, ScreenItem.GuestQrCode, ScreenItem.SingerName], Row(model, ScreenSlot.Bottom));
        Assert.Equal(0, model.Layout.BottomGap);
    }

    /// <summary>The marquee takes its text size from its own section, so it offers no size here.</summary>
    [Theory, MemberData(nameof(AllComponents))]
    public void Size_IsOfferedOnlyWhereTheComponentTakesOne(ScreenItem item)
    {
        var info = ScreenComponents.Info(item);
        var cut = Render(Model());

        var sizes = cut.FindAll($"tr[data-item={item}] button[data-size]").Select(b => b.TextContent.Trim()).ToList();

        if (info.HasSize)
        {
            Assert.Equal(["S", "M", "L", "XL"], sizes);
        }
        else
        {
            Assert.Empty(sizes);
            Assert.Contains(EditVenueScreenLayout.NoSizeText, cut.Find($"tr[data-item={item}] .kh-screen-layout__none .kh-hint__text").TextContent);
        }
    }

    [Fact]
    public void Size_PickingOne_SetsIt()
    {
        var model = Model();
        var cut = Render(model);

        cut.Find($"tr[data-item=SingerName] button[data-size={nameof(ScreenItemSize.ExtraLarge)}]").Click();

        Assert.Equal(ScreenItemSize.ExtraLarge, model.Layout.Find(ScreenItem.SingerName).Size);
        Assert.Equal("true", cut.Find($"tr[data-item=SingerName] button[data-size={nameof(ScreenItemSize.ExtraLarge)}]").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Ticking_AMoment_ShowsOrHidesTheComponentThen()
    {
        var model = Model();
        var cut = Render(model);
        var tick = $"tr[data-item=GuestQrCode] td[data-moment={nameof(ScreenMoments.Singing)}] input";

        cut.Find(tick).Change(false);
        Assert.False(model.Layout.ShowsAt(ScreenItem.GuestQrCode, ScreenMoments.Singing));

        cut.Find(tick).Change(true);
        Assert.True(model.Layout.ShowsAt(ScreenItem.GuestQrCode, ScreenMoments.Singing));
    }

    /// <summary>Ticking a moment on turns the preview to it, so the host sees what the tick did.</summary>
    [Fact]
    public void Ticking_AMomentOn_PreviewsThatMoment()
    {
        var model = Model();
        model.Layout.Find(ScreenItem.GuestQrCode).Moments = ScreenMoments.Singing;
        var cut = Render(model);

        cut.Find($"tr[data-item=GuestQrCode] td[data-moment={nameof(ScreenMoments.BetweenSingers)}] input").Change(true);

        Assert.Equal(nameof(ScreenMoments.BetweenSingers), cut.Find(".kh-screen-layout__screen").GetAttribute("data-moment"));
    }

    [Fact]
    public void EveryMomentLetter_SaysWhatTheMomentCovers()
    {
        var cut = Render(Model());

        foreach (var moment in ScreenComponents.Moments)
        {
            var head = cut.Find($"thead th[data-moment={moment.Moment}]");
            Assert.Contains(EditVenueScreenLayout.MomentLetter(moment.Moment), head.TextContent);
            Assert.Equal(moment.Name, head.QuerySelector(".kh-hint__title")!.TextContent);
            Assert.Contains(moment.Description, head.QuerySelector(".kh-hint__text")!.TextContent);
        }

        Assert.Contains(EditVenueScreenLayout.WhenToShowText, cut.Find(".kh-screen-layout__group .kh-hint__text").TextContent);
    }

    /// <summary>Hover text must reach a keyboard too: the letters and dashes are tab stops of their own.</summary>
    [Fact]
    public void TheLettersAndDashes_CanTakeFocus()
    {
        var cut = Render(Model());

        Assert.Equal("0", cut.Find($"thead th[data-moment={nameof(ScreenMoments.Singing)}] .kh-hint").GetAttribute("tabindex"));
        Assert.Equal("0", cut.Find($"tr[data-item=SongTitle] td[data-moment={nameof(ScreenMoments.BetweenSingers)}] .kh-hint").GetAttribute("tabindex"));
    }

    [Fact]
    public void ATick_NamesTheComponentAndMoment_AndSaysWhatAClickDoes()
    {
        var cut = Render(Model());

        var hint = cut.Find($"tr[data-item=GuestQrCode] td[data-moment={nameof(ScreenMoments.Singing)}] .kh-hint__text");

        Assert.Equal("Guest QR code \u00b7 Singing", hint.QuerySelector(".kh-hint__title")!.TextContent);
        Assert.Contains("Shown while a song plays, from its intro to its last note. Click to hide it then.", hint.TextContent);
    }

    public static TheoryData<ScreenItem, ScreenMoments> MomentsWithNothingToShow()
    {
        var data = new TheoryData<ScreenItem, ScreenMoments>();
        foreach (var info in ScreenComponents.All)
            foreach (var moment in ScreenComponents.Moments.Where(m => (info.Moments & m.Moment) == 0))
                data.Add(info.Item, moment.Moment);
        return data;
    }

    /// <summary>No tick where the component has nothing to show, and the dash says why, in the
    /// component's own words.</summary>
    [Theory, MemberData(nameof(MomentsWithNothingToShow))]
    public void AMomentWithNothingToShow_IsADashThatSaysWhy(ScreenItem item, ScreenMoments moment)
    {
        var info = ScreenComponents.Info(item);
        var cut = Render(Model());

        var cell = cut.Find($"tr[data-item={item}] td[data-moment={moment}]");

        Assert.Null(cell.QuerySelector("input"));
        Assert.NotNull(info.NothingThen);
        Assert.Contains(info.NothingThen, cell.QuerySelector(".kh-hint__text")!.TextContent);
    }

    /// <summary>The screen draws no code without a source, and the row says so.</summary>
    [Fact]
    public void APlacedCodeWithoutASource_SaysWhyItShowsNothing()
    {
        var model = Model();
        model.QrCodeSource = null;
        var cut = Render(model);

        Assert.Contains("No code chosen", cut.Find("tr[data-item=GuestQrCode] .kh-screen-layout__reason").TextContent);
    }

    // ── Templates and the edge margin ──

    [Fact]
    public void ApplyingATemplate_CopiesItIntoTheLayout()
    {
        var model = Model();
        var template = Template("bar-tv");
        var cut = Render(model);

        cut.Find("button[data-template=bar-tv]").Click();

        Assert.True(model.Layout.SameAs(template));
        Assert.Equal("true", cut.Find("button[data-template=bar-tv]").GetAttribute("aria-pressed"));

        // A copy: tweaking the venue's layout never reaches the template.
        model.Layout.Find(ScreenItem.Marquee).Slot = ScreenSlot.Off;
        Assert.Equal(ScreenSlot.Bottom, template.Find(ScreenItem.Marquee).Slot);
    }

    [Fact]
    public void EveryTemplate_IsOfferedWithItsDescription()
    {
        var cut = Render(Model());

        foreach (var template in ScreenLayouts.Templates)
        {
            var button = cut.Find($"button[data-template={template.Id}]");
            Assert.Equal(template.Name, button.TextContent.Trim());
            Assert.Contains(template.Description, button.Closest(".kh-hint")!.QuerySelector(".kh-hint__text")!.TextContent);
        }
    }

    /// <summary>Each edge has its own slider, which edits only that edge of the layout.</summary>
    [Fact]
    public void EachEdgesMargin_EditsOnlyThatEdge()
    {
        var model = Model();
        (model.Layout.MarginTop, model.Layout.MarginBottom, model.Layout.MarginLeft, model.Layout.MarginRight) = (0, 1.5, 1.5, 1.5);
        var cut = Render(model);

        var bottom = cut.Find("#venue-screen-margin-bottom");
        Assert.Equal("1.5", bottom.GetAttribute("value"));

        bottom.Input("5.1");

        Assert.Equal((0.0, 5.1, 1.5, 1.5), (model.Layout.MarginTop!.Value, model.Layout.MarginBottom!.Value, model.Layout.MarginLeft!.Value, model.Layout.MarginRight!.Value));
        Assert.Equal(["Screen\u2019s own", "5.1%", "1.5%", "1.5%"], cut.FindAll(".kh-screen-layout__edge .kh-screen-layout__value").Select(v => v.TextContent));
        Assert.Contains("each has its own", cut.Find(".kh-screen-layout__edges .kh-hint__text").TextContent);
    }

    /// <summary>A template rearranges the components; the margins answer the venue's TV and stay.</summary>
    [Fact]
    public void ATemplate_KeepsTheVenuesMargins()
    {
        var model = Model();
        model.Layout.MarginBottom = 5.1;
        var cut = Render(model);

        cut.FindAll(".kh-screen-layout__template")[1].Click();

        Assert.Equal(5.1, model.Layout.MarginBottom);
    }

    // ── The preview ──

    /// <summary>Sandboxed with no origin of its own: it holds nothing of the console's.</summary>
    [Fact]
    public void ThePreview_IsTheScreensOwnPage()
    {
        var frame = Render(Model()).Find(".kh-screen-layout__screen iframe");

        Assert.EndsWith(ScreenPreviewEndpoints.Path, frame.GetAttribute("src"));
        Assert.Equal("allow-scripts", frame.GetAttribute("sandbox"));
    }

    /// <summary>The console window is served on Riftway's app:// scheme, which answers an unknown path
    /// with the console's own page, so the frame asks the host's web address for the screen page.</summary>
    [Fact]
    public void ThePreview_IsFetchedFromTheHostsWebAddress()
    {
        Services.AddSingleton<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>(
            new TestOptionsMonitor<HlsMediaStreamService.ServiceOptions>(new HlsMediaStreamService.ServiceOptions { BaseAddress = "http://localhost:5251/" }));

        var frame = Render(Model()).Find(".kh-screen-layout__screen iframe");

        Assert.Equal($"http://localhost:5251{ScreenPreviewEndpoints.Path}", frame.GetAttribute("src"));
    }

    /// <summary>Closing the venue dialog while the preview's script is still loading must not hook
    /// the closed dialog up to the frame once it lands.</summary>
    [Fact]
    public async Task ClosedBeforeThePreviewScriptLoads_NeverHooksUpTheFrame()
    {
        var import = new TaskCompletionSource<IJSObjectReference>();
        var module = new RecordingModule();
        Services.AddSingleton<IJSRuntime>(new PendingImportRuntime(import.Task));
        Render(Model());

        await DisposeComponentsAsync();
        import.SetResult(module);
        SpinWait.SpinUntil(() => module.Disposed || module.Calls.Count > 0, TimeSpan.FromSeconds(5));

        Assert.DoesNotContain("attach", module.Calls);
        Assert.True(module.Disposed);
    }

    [Fact]
    public void ThePreview_IsSentEverythingToDraw_ThenEditableAtTheChosenMoment()
    {
        var module = SetupModule();
        var model = Model();
        Render(model);

        Assert.Equal(nameof(EditVenueScreenLayout.OnPreviewPostAsync), module.VerifyInvoke("attach").Arguments[2]);

        var posts = Posts(module);
        Assert.Contains(posts, p => (string?)p["khostPreview"] == "editable" && (bool?)p["on"] == true);
        Assert.Equal("singing", (string?)posts.Last(p => (string?)p["khostPreview"] == "moment")["moment"]);
        Assert.Equal(
            ScreenPreviewMessages.Build(model).Select(ScreenPreviewMessages.KeyOf),
            Messages(posts).Select(ScreenPreviewMessages.KeyOf));
    }

    [Fact]
    public void AMomentButton_ShowsThatMomentOnThePreview()
    {
        var module = SetupModule();
        var cut = Render(Model());

        cut.Find($"button.kh-screen-layout__moment[data-moment={nameof(ScreenMoments.BetweenSingers)}]").Click();

        Assert.Equal("between", (string?)Posts(module).Last(p => (string?)p["khostPreview"] == "moment")["moment"]);
        Assert.Equal("true", cut.Find($"button.kh-screen-layout__moment[data-moment={nameof(ScreenMoments.BetweenSingers)}]").GetAttribute("aria-pressed"));
    }

    /// <summary>The page keeps what it was sent, so an edit sends only what it changed.</summary>
    [Fact]
    public void AnEdit_SendsThePreviewOnlyTheNewLayout()
    {
        var module = SetupModule();
        var cut = Render(Model());
        var before = Posts(module).Count;

        cut.Find($"tr[data-item=SingerName] button[data-size={nameof(ScreenItemSize.Large)}]").Click();

        var batch = Posts(module).Skip(before).Single(p => (string?)p["khostPreview"] == "messages");
        var layout = Assert.Single(batch["messages"]!.AsArray())!.AsObject();
        Assert.Equal("screen-layout", (string?)layout["type"]);
        var singer = layout["items"]!.AsArray().Single(i => (string?)i!["key"] == "singer-name")!;
        Assert.Equal("large", (string?)singer["size"]);
    }

    [Fact]
    public async Task ADropOnThePreview_MovesTheComponent()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(new() { KhostPreview = "moved", Key = "up-next", Row = "bottom", Index = 0 }));

        Assert.Equal([ScreenItem.UpNext, ScreenItem.LyricProgress, ScreenItem.Marquee], Row(model, ScreenSlot.Bottom));
        Assert.Equal("UpNext", Lines(cut).SkipWhile(l => l != "row:Bottom").ElementAt(1));
        Assert.Contains("kh-screen-layout__row--picked", cut.Find("tr[data-item=UpNext]").ClassList);
    }

    [Fact]
    public async Task ADropAlongTheSameRow_ReordersIt()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(new() { KhostPreview = "moved", Key = "break-music-card", Row = "top", Index = 0 }));

        Assert.Equal([ScreenItem.BreakMusicCard, ScreenItem.SingerName, ScreenItem.SongTitle, ScreenItem.GuestQrCode], Row(model, ScreenSlot.Top));
        Assert.Equal(3, model.Layout.TopGap);
    }

    /// <summary>Where the page says the gap ended up, it goes.</summary>
    [Fact]
    public async Task ADropThatSaysWhereTheGapIs_PutsItThere()
    {
        var model = Model(Template("classic"));
        var cut = Render(model);

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(
            new() { KhostPreview = "moved", Key = "venue-logo", Row = "top", Index = 2, GapIndex = 3 }));

        Assert.Equal(
            [ScreenItem.SingerName, ScreenItem.SongTitle, ScreenItem.VenueLogo, ScreenItem.GuestQrCode, ScreenItem.BreakMusicCard],
            Row(model, ScreenSlot.Top));
        Assert.Equal(3, model.Layout.TopGap);
    }


    [Fact]
    public async Task ADropTheEditorCannotRead_ChangesNothing()
    {
        var model = Model(Template("classic"));
        var before = model.Layout.Copy();
        var cut = Render(model);

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(new() { KhostPreview = "moved", Key = "no-such-thing", Row = "top", Index = 0 }));
        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(new() { KhostPreview = "moved", Key = "up-next", Row = "middle", Index = 0 }));

        Assert.True(model.Layout.SameAs(before));
    }

    [Fact]
    public async Task ClickingAComponentOnThePreview_PicksItsRow()
    {
        var cut = Render(Model());

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(new() { KhostPreview = "picked", Key = "guest-qr-code" }));

        Assert.Contains("kh-screen-layout__row--picked", cut.Find("tr[data-item=GuestQrCode]").ClassList);
    }

    [Fact]
    public async Task TheWordsArea_ShowsAsMeasured_AndWarnsUnderHalf()
    {
        var cut = Render(Model());

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(new() { KhostPreview = "metrics", WordsHeight = 0.42 }));

        Assert.Equal("42%", cut.Find(".kh-screen-layout__words-share").TextContent);
        Assert.Equal(["Words have under half the screen height"], cut.FindAll(".kh-screen-layout__warning").Select(w => w.TextContent));
    }

    [Fact]
    public async Task ARowTooFullToFit_Warns()
    {
        var cut = Render(Model());

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(
            new() { KhostPreview = "metrics", WordsHeight = 0.7, TopOverflow = true, BottomOverflow = false }));

        Assert.Equal(["Top row is too full to fit"], cut.FindAll(".kh-screen-layout__warning").Select(w => w.TextContent));

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(
            new() { KhostPreview = "metrics", WordsHeight = 0.7, TopOverflow = false, BottomOverflow = false }));

        Assert.Empty(cut.FindAll(".kh-screen-layout__warning"));
    }

    // ── The draft on the real screen ──

    [Fact]
    public void TheDraft_TurnedOn_IsShownForThisVenue()
    {
        var venueId = Guid.NewGuid();
        var model = Model();
        var cut = Render(model, venueId);

        cut.Find("#venue-screen-layout-draft").Change(true);

        _drafts.Received(1).ShowAsync(venueId, Arg.Is<ScreenLayout>(l => l.SameAs(model.Layout)));
        Assert.Contains("kh-screen-layout__draft--live", cut.Find(".kh-screen-layout__draft").ClassList);
    }

    [Fact]
    public void TheDraft_WhileShown_FollowsEveryEdit()
    {
        var venueId = Guid.NewGuid();
        var cut = Render(Model(), venueId);
        cut.Find("#venue-screen-layout-draft").Change(true);

        cut.Find("tr[data-item=VenueLogo] select").Change(nameof(ScreenSlot.Top));

        _drafts.Received(1).ShowAsync(venueId, Arg.Is<ScreenLayout>(l => l.Find(ScreenItem.VenueLogo).Slot == ScreenSlot.Top));
    }

    [Fact]
    public async Task TheDraft_WhileShown_FollowsADropOnThePreview()
    {
        var venueId = Guid.NewGuid();
        var cut = Render(Model(), venueId);
        cut.Find("#venue-screen-layout-draft").Change(true);

        await cut.InvokeAsync(() => cut.Instance.OnPreviewPostAsync(new() { KhostPreview = "moved", Key = "venue-logo", Row = "top", Index = 0 }));

        await _drafts.Received(1).ShowAsync(venueId, Arg.Is<ScreenLayout>(l => l.Find(ScreenItem.VenueLogo).Slot == ScreenSlot.Top));
    }

    [Fact]
    public void TheDraft_TurnedOff_PutsTheSavedLayoutBack()
    {
        var cut = Render(Model(), Guid.NewGuid());
        cut.Find("#venue-screen-layout-draft").Change(true);

        cut.Find("#venue-screen-layout-draft").Change(false);

        _drafts.Received(1).ClearAsync();
    }

    [Fact]
    public void TheDraft_NeverTurnedOn_EditsStayOffTheScreen()
    {
        var cut = Render(Model(), Guid.NewGuid());

        cut.Find("tr[data-item=VenueLogo] select").Change(nameof(ScreenSlot.Top));

        _drafts.DidNotReceiveWithAnyArgs().ShowAsync(default, default!);
    }

    /// <summary>The screen shows a draft only for the selected venue, so one being added has none.</summary>
    [Fact]
    public void ANewVenue_CannotShowADraft_AndSaysWhy()
    {
        var cut = Render(Model(), venueId: null);

        var toggle = cut.Find("#venue-screen-layout-draft");
        Assert.True(toggle.HasAttribute("disabled"));
        Assert.Contains("Save the venue first", toggle.Closest(".kh-hint")!.QuerySelector(".kh-hint__text")!.TextContent);
    }

    private static ScreenLayout Template(string id) => ScreenLayouts.Templates.Single(t => t.Id == id).Layout;

    private static EditVenueModel Model(ScreenLayout? layout = null)
    {
        var model = EditVenueModel.From(new Venue { Name = "The Lounge" }, new NewVenueDefaults(Guid.NewGuid(), null));
        if (layout is not null) model.Layout = layout.Copy();
        return model;
    }

    private static ScreenItem[] Row(EditVenueModel model, ScreenSlot row) => [.. model.Layout.Row(row).Select(e => e.Item)];

    /// <summary>The table's body, line by line: "row:Top" for a heading, "gap:Top" for a gap, else
    /// the component.</summary>
    private static List<string> Lines(IRenderedComponent<EditVenueScreenLayout> cut)
        => [.. cut.FindAll("tbody tr").Select(tr =>
            tr.GetAttribute("data-item")
            ?? (tr.GetAttribute("data-gap") is { } gap ? $"gap:{gap}" : $"row:{tr.GetAttribute("data-row")}"))];

    private BunitJSModuleInterop SetupModule()
    {
        var module = JSInterop.SetupModule(Module);
        module.Mode = JSRuntimeMode.Loose;
        return module;
    }

    private static List<JsonObject> Posts(BunitJSModuleInterop module)
        => [.. module.Invocations["post"].Select(i => (JsonObject)i.Arguments[1]!)];

    private static IEnumerable<JsonObject> Messages(IEnumerable<JsonObject> posts)
        => posts.Where(p => (string?)p["khostPreview"] == "messages").SelectMany(p => p["messages"]!.AsArray().Select(m => m!.AsObject()));

    private IRenderedComponent<EditVenueScreenLayout> Render(EditVenueModel model, Guid? venueId = null)
        => Render<EditVenueScreenLayout>(ps => ps
            .Add(p => p.Model, model)
            .Add(p => p.VenueId, venueId));

    /// <summary>Answers the import with a task the test completes; bunit's own interop answers
    /// a module import at once.</summary>
    private sealed class PendingImportRuntime(Task<IJSObjectReference> import) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => identifier == "import" ? new ValueTask<TValue>((Task<TValue>)(object)import) : default;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => InvokeAsync<TValue>(identifier, args);
    }

    /// <summary>The preview's script, handed over by a test: records what it is asked.</summary>
    private sealed class RecordingModule : IJSObjectReference
    {
        private readonly List<string> _calls = [];

        public IReadOnlyList<string> Calls
        {
            get { lock (_calls) return [.. _calls]; }
        }

        public bool Disposed { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            lock (_calls) _calls.Add(identifier);
            return default;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return default;
        }
    }
}
