using System.Reflection;
using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;

// The render tree is the only place the binding shows: bunit redraws its markup from it whole.
#pragma warning disable BL0006

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>A number box that refuses or clamps what was typed must then show what the playlist
/// holds. Bound as <c>value=… @onchange=…</c>, a box whose value didn't change (500 typed twice
/// against a 30 s clip, both held to 29) kept the typed text: Blazor saw no difference to draw.
/// A binding tells the renderer the box now holds the typed text, so the held value is written
/// back.</summary>
public class EditPlaylistDialogNumberBoxTests : BunitContext
{
    private readonly IMediaService _media = Substitute.For<IMediaService>();

    private readonly Media _voice = new()
    {
        Id = Guid.NewGuid(), FilePath = "/media/voice.mp3", Title = "Voice", Format = "MP3",
        Type = MediaType.Audio, Status = MediaStatus.Ready, Duration = TimeSpan.FromSeconds(30),
    };

    public EditPlaylistDialogNumberBoxTests()
    {
        this.AddKHostTestDefaults(media: _media);
        _media.ReadsMany(id => id == _voice.Id ? _voice : null);

        var pools = Substitute.For<IMediaPoolService>();
        pools.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>())
            .Returns(Task.FromResult<IReadOnlyList<MediaPool>>([]));
        Services.AddSingleton(pools);

        var appSettings = Substitute.For<IAppSettingsService>();
        appSettings.Current.Returns(new AppSettings { AdDefaultDurationSeconds = 10 });
        Services.AddSingleton(appSettings);
    }

    private IRenderedComponent<EditPlaylistDialog> RenderDialog(MediaPool pool)
        => Render<EditPlaylistDialog>(parameters => parameters
            .Add(p => p.IsOpen, true)
            .Add(p => p.Pool, pool)
            .Add(p => p.Purpose, PoolPurpose.Ads)
            .Add(p => p.OnSave, EventCallback.Factory.Create<MediaPool>(this, _ => { })));

    private MediaPool Playlist() => new()
    {
        Name = "Spots",
        Purpose = PoolPurpose.Ads,
        SelectionMode = PoolSelectionMode.Weighted,
        AdTrigger = AdTriggerMode.EveryNMinutes,
        Entries = [new MediaPoolEntry { Id = Guid.NewGuid(), AudioMediaId = _voice.Id }],
    };

    [Theory]
    [InlineData("kh-playlist-dialog__duration")]
    [InlineData("kh-playlist-dialog__start-input")]
    [InlineData("kh-playlist-dialog__weight")]
    public void AnEntrysNumberBox_WritesBackWhatThePlaylistHolds(string box)
    {
        var dialog = RenderDialog(Playlist());

        var onchange = OnChangeOf(box);

        Assert.Equal("value", onchange.AttributeEventUpdatesAttributeName);
    }

    /// <summary>Held only at Save, the box read 0 until then while Save stored 1.</summary>
    [Fact]
    public void TheIntervalBox_HoldsWhatIsTypedAtOnce()
    {
        var dialog = RenderDialog(Playlist());

        dialog.Find("#playlist-interval").Change("0");
        Assert.Equal("1", dialog.Find("#playlist-interval").GetAttribute("value"));

        dialog.Find("#playlist-interval").Change("500");
        Assert.Equal("240", dialog.Find("#playlist-interval").GetAttribute("value"));
    }

    [Fact]
    public void TheNoRepeatBox_HoldsWhatIsTypedAtOnce()
    {
        var dialog = RenderDialog(Playlist());

        dialog.Find("#playlist-norepeat").Change("80");

        Assert.Equal("50", dialog.Find("#playlist-norepeat").GetAttribute("value"));
    }

    /// <summary>The body is drawn by whichever component it is handed to, so every component's
    /// frames are searched.</summary>
    private RenderTreeFrame OnChangeOf(string cssClass)
    {
        var read = typeof(Renderer).GetMethod("GetCurrentRenderTreeFrames", BindingFlags.NonPublic | BindingFlags.Instance)!;

        for (var id = 0; id < 500; id++)
        {
            ArrayRange<RenderTreeFrame> frames;
            try { frames = (ArrayRange<RenderTreeFrame>)read.Invoke(Renderer, [id])!; }
            catch (TargetInvocationException) { continue; }

            for (var i = 0; i < frames.Count; i++)
            {
                var element = frames.Array[i];
                if (element.FrameType != RenderTreeFrameType.Element || element.ElementName != "input")
                    continue;

                var attributes = Enumerable.Range(i + 1, element.ElementSubtreeLength - 1)
                    .Select(j => frames.Array[j])
                    .TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute)
                    .ToList();

                if (attributes.Any(a => a.AttributeName == "class" && $"{a.AttributeValue}".Split(' ').Contains(cssClass)))
                    return attributes.Single(a => a.AttributeName == "onchange");
            }
        }

        throw new InvalidOperationException($"No input with class {cssClass}.");
    }
}
