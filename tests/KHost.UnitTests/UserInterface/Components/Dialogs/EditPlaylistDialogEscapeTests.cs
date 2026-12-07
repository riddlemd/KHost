using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Components.Dialogs;

/// <summary>Esc in Edit Playlist asks before dropping changes, like the other edit dialogs, though
/// it is opened by its page rather than through DialogHost.</summary>
public class EditPlaylistDialogEscapeTests : BunitContext
{
    private readonly IDialogService _dialogs;
    private readonly IMediaService _media = Substitute.For<IMediaService>();
    private readonly IMediaPoolService _pools = Substitute.For<IMediaPoolService>();
    private readonly MediaPool _pool = new()
    {
        Id = Guid.NewGuid(),
        Name = "Friday",
        Purpose = PoolPurpose.BreakMusic,
        Entries =
        [
            new MediaPoolEntry { Id = Guid.NewGuid(), Position = 0, MediaId = Guid.NewGuid() },
            new MediaPoolEntry { Id = Guid.NewGuid(), Position = 1, MediaId = Guid.NewGuid() },
        ],
    };
    private int _closed;

    public EditPlaylistDialogEscapeTests()
    {
        _dialogs = this.AddKHostTestDefaults(media: _media).Dialogs;
        _media.ReadManyAsync(Arg.Any<IEnumerable<Guid>>()).Returns(new List<Media>());
        _pools.ReadAllWithEntriesAsync(Arg.Any<PoolPurpose>(), Arg.Any<Guid?>())
            .Returns(Task.FromResult<IReadOnlyList<MediaPool>>([]));
        Services.AddSingleton(_pools);
    }

    [Fact]
    public void Escape_WithNothingChanged_Closes()
    {
        var cut = Render();

        cut.Find("[data-kh-escape]").Click();

        _dialogs.DidNotReceiveWithAnyArgs().ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void Escape_AfterARename_Asks()
    {
        var cut = Render();
        cut.Find("#playlist-name").Change("Saturday");

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    [Fact]
    public void Escape_AfterMovingAnEntry_Asks()
    {
        var cut = Render();
        cut.Find("button[title='Move down']").Click();

        cut.Find("[data-kh-escape]").Click();

        AssertAsked();
    }

    [Fact]
    public async Task Escape_WithAChange_DiscardCloses()
    {
        Func<Task>? discard = null;
        _dialogs.ShowUnsavedChangesAsync(Arg.Any<Func<Task>>(), Arg.Do<Func<Task>>(d => discard = d), Arg.Any<string?>(), Arg.Any<Action?>())
            .Returns(Task.CompletedTask);
        var cut = Render();
        cut.Find("#playlist-name").Change("Saturday");
        cut.Find("[data-kh-escape]").Click();

        await cut.InvokeAsync(discard!);

        Assert.Equal(1, _closed);
    }

    private void AssertAsked()
    {
        _dialogs.ReceivedWithAnyArgs(1).ShowUnsavedChangesAsync(default!, default!);
        Assert.Equal(0, _closed);
    }

    private IRenderedComponent<EditPlaylistDialog> Render()
        => Render<EditPlaylistDialog>(ps => ps
            .Add(p => p.IsOpen, true)
            .Add(p => p.Pool, _pool)
            .Add(p => p.Purpose, PoolPurpose.BreakMusic)
            .Add(p => p.OnClose, () => _closed++));
}
