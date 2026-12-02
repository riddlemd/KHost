using Bunit;
using KHost.UserInterface.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace KHost.UnitTests.UserInterface.Components;

/// <summary>The venue dialog and the setup wizard bind the two "ask before removing" ticks through
/// this one component.</summary>
public class VenueRemovalPromptsTests : BunitContext
{
    [Fact]
    public void EachTick_ShowsAndHandsBackItsOwnAnswer()
    {
        bool? singer = null, song = null;
        var cut = Render<VenueRemovalPrompts>(ps => ps
            .AddCascadingValue(new EditContext(new object()))
            .Add(p => p.Singer, true)
            .Add(p => p.SingerChanged, value => singer = value)
            .Add(p => p.Song, false)
            .Add(p => p.SongChanged, value => song = value));

        var ticks = cut.FindAll("input[type=checkbox]");
        Assert.True(ticks[0].HasAttribute("checked"));
        Assert.False(ticks[1].HasAttribute("checked"));

        ticks[1].Change(true);
        Assert.True(song);
        Assert.Null(singer);

        cut.FindAll("input[type=checkbox]")[0].Change(false);
        Assert.False(singer);
    }
}
