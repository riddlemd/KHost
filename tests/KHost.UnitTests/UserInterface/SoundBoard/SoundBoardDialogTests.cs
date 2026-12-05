using Bunit;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services;
using KHost.UserInterface.Components.Dialogs;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Models;
using KHost.UserInterface.Services;
using Microsoft.Extensions.DependencyInjection;
using Board = KHost.UserInterface.Models.SoundBoard;

namespace KHost.UnitTests.UserInterface.SoundBoards;

/// <summary>The sound board dialog: 24 pads, 8 to a row, each edited in place.</summary>
public class SoundBoardDialogTests : BunitContext
{
    private readonly ISoundBoardService _boards = Substitute.For<ISoundBoardService>();
    private readonly IMediaService _media;
    private readonly Media _clip = new() { Id = Guid.NewGuid(), FilePath = "/sounds/airhorn.mp3", Title = "Airhorn", Type = MediaType.Audio };
    private Board _board = new();

    public SoundBoardDialogTests()
    {
        _media = this.AddKHostTestDefaults().Media;
        _media.ReadAllByTypesAsync(Arg.Any<MediaType[]>()).Returns(new List<Media> { _clip });
        _media.ReadAsync(_clip.Id).Returns(_clip);
        _boards.LoadAsync().Returns(_ => _board);

        var uploader = Substitute.For<IMediaUploader>();
        uploader.ExtensionsFor(Arg.Any<IEnumerable<MediaType>>()).Returns([".mp3"]);

        Services.AddSingleton(_boards);
        Services.AddSingleton(uploader);
    }

    private IRenderedComponent<SoundBoardDialog> Open() => Render<SoundBoardDialog>(p => p.Add(d => d.IsOpen, true));

    [Fact]
    public void TheBoard_HasThreeRowsOfEight_EachWithItsKey()
    {
        var dialog = Open();

        var pads = dialog.FindAll(".kh-sound-board__pad");
        Assert.Equal(24, pads.Count);
        Assert.Equal("1", pads[0].QuerySelector(".kh-sound-board__key")!.TextContent);
        Assert.Equal("Q", pads[8].QuerySelector(".kh-sound-board__key")!.TextContent);
        Assert.Equal("K", pads[23].QuerySelector(".kh-sound-board__key")!.TextContent);
    }

    [Fact]
    public void ASavedPad_PlaysItsClipFromTheSoundBoardRoute_OnItsKey()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 9, Name = "Airhorn", MediaId = _clip.Id, Colour = "#22a06b" }] };

        var pad = Open().Find("[data-slot='9']");

        Assert.Equal(SoundBoardEndpoints.PathFor(_clip.Id), pad.GetAttribute("data-url"));
        Assert.Equal("KeyW", pad.GetAttribute("data-key"));
        Assert.Contains("Airhorn", pad.TextContent);
        Assert.Contains("--kh-pad: #22a06b", pad.GetAttribute("style"));
    }

    [Fact]
    public void AnEmptyPad_HasNothingToPlay_AndOpensTheEditor()
    {
        var dialog = Open();

        var empty = dialog.Find("[data-slot='4']");
        Assert.Null(empty.GetAttribute("data-url"));

        empty.Click();

        Assert.NotNull(dialog.Find(".kh-sound-board__editor"));
        Assert.Equal("true", dialog.Find(".kh-sound-board__board").GetAttribute("data-editing"));
        // Nothing to save until a sound is picked.
        Assert.True(dialog.FindAll(".kh-sound-board__editor-actions button").Last().HasAttribute("disabled"));
    }

    [Fact]
    public void RightClickingAPad_EditsIt()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 2, Name = "Airhorn", MediaId = _clip.Id }] };
        var dialog = Open();

        dialog.Find("[data-slot='2']").ContextMenu();

        Assert.Equal("Airhorn", dialog.Find(".kh-sound-board__editor input.kh-form-control").GetAttribute("value"));
    }

    /// <summary>Esc shuts an open pad editor like a menu; the board goes only on the next Esc.</summary>
    [Fact]
    public void Escape_ClosesThePadEditorFirst_ThenTheBoard()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 2, Name = "Airhorn", MediaId = _clip.Id }] };
        var closed = false;
        var dialog = Render<SoundBoardDialog>(p => p.Add(d => d.IsOpen, true).Add(d => d.OnClose, () => closed = true));
        dialog.Find("[data-slot='2']").ContextMenu();

        dialog.Find("[data-kh-escape]").Click();
        Assert.Empty(dialog.FindAll(".kh-sound-board__editor"));
        Assert.False(closed);

        dialog.Find("[data-kh-escape]").Click();
        Assert.True(closed);
    }

    [Fact]
    public async Task Done_SavesThePad_InItsSlot()
    {
        var dialog = Open();
        dialog.Find("[data-slot='5']").Click();

        dialog.Find(".kh-sound-board__editor input.kh-form-control").Input("Rimshot");
        await dialog.InvokeAsync(() => dialog.FindComponent<KHost.UserInterface.Components.MediaPicker>().Instance.MediaIdChanged.InvokeAsync(_clip.Id));
        dialog.FindAll(".kh-sound-board__editor-actions button").Last().Click();

        await _boards.Received(1).SaveButtonAsync(Arg.Is<SoundBoardPad>(p => p.Slot == 5 && p.Name == "Rimshot" && p.MediaId == _clip.Id));
        Assert.Empty(dialog.FindAll(".kh-sound-board__editor"));
    }

    [Fact]
    public async Task PickingASound_NamesAnUnnamedPadAfterIt()
    {
        var dialog = Open();
        dialog.Find("[data-slot='0']").Click();

        await dialog.InvokeAsync(() => dialog.FindComponent<KHost.UserInterface.Components.MediaPicker>().Instance.MediaIdChanged.InvokeAsync(_clip.Id));

        Assert.Equal("Airhorn", dialog.Find(".kh-sound-board__editor input.kh-form-control").GetAttribute("value"));
    }

    [Fact]
    public async Task Clear_EmptiesTheSlot()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 2, Name = "Airhorn", MediaId = _clip.Id }] };
        var dialog = Open();
        dialog.Find("[data-slot='2']").ContextMenu();

        dialog.Find(".kh-sound-board__clear").Click();

        await _boards.Received(1).ClearAsync(2);
    }

    [Fact]
    public void ABuiltInPad_PlaysItsBundledFile_AtItsOwnVolume()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 2, Name = "FAHH", Clip = "fahh.mp3", Volume = 0.35 }] };

        var pad = Open().Find("[data-slot='2']");

        Assert.Equal("/sounds/board/fahh.mp3", pad.GetAttribute("data-url"));
        Assert.Equal("0.35", pad.GetAttribute("data-volume"));
    }

    [Fact]
    public void TheBoard_HasNoVolumeOfItsOwn()
        => Assert.Empty(Open().FindAll("[aria-label='Sound board volume']"));

    [Fact]
    public async Task ThePadsVolumeBar_IsSavedWithThePad()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 2, Name = "Airhorn", MediaId = _clip.Id }] };
        var dialog = Open();
        dialog.Find("[data-slot='2']").ContextMenu();

        var bar = dialog.Find(".kh-sound-board__editor input[type='range']");
        Assert.Equal("80", bar.GetAttribute("value"));
        bar.Input("45");
        Assert.Contains("45%", dialog.Find(".kh-sound-board__percent").TextContent);
        dialog.FindAll(".kh-sound-board__editor-actions button").Last().Click();

        await _boards.Received(1).SaveButtonAsync(Arg.Is<SoundBoardPad>(p => p.Slot == 2 && p.Volume == 0.45));
    }

    [Fact]
    public async Task PickingABuiltInSound_NamesThePad_AndHidesTheLibraryPicker()
    {
        var dialog = Open();
        dialog.Find("[data-slot='20']").Click();

        dialog.Find(".kh-sound-board__source").Change("gong.mp3");

        Assert.Equal("Gong", dialog.Find(".kh-sound-board__editor input.kh-form-control").GetAttribute("value"));
        Assert.Empty(dialog.FindComponents<KHost.UserInterface.Components.MediaPicker>());
        dialog.FindAll(".kh-sound-board__editor-actions button").Last().Click();

        await _boards.Received(1).SaveButtonAsync(Arg.Is<SoundBoardPad>(p => p.Slot == 20 && p.Clip == "gong.mp3" && p.MediaId == null));
    }

    // --- dragging pads ---

    [Fact]
    public void APad_CanBeDragged_AnEmptySlotCannot()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 0, Name = "Airhorn", MediaId = _clip.Id }] };

        var dialog = Open();

        Assert.Equal("true", dialog.Find("[data-slot='0']").GetAttribute("draggable"));
        Assert.NotEqual("true", dialog.Find("[data-slot='1']").GetAttribute("draggable"));
    }

    [Fact]
    public async Task DroppingAPadOnAnotherSlot_MovesIt()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 0, Name = "Airhorn", MediaId = _clip.Id }] };
        var dialog = Open();

        await dialog.Find("[data-slot='0']").DragStartAsync(new());
        await dialog.Find("[data-slot='9']").DropAsync(new());

        await _boards.Received(1).MoveAsync(0, 9);
        await _boards.Received(2).LoadAsync();
    }

    [Fact]
    public async Task DroppingAPadWhereItStarted_MovesNothing()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 0, Name = "Airhorn", MediaId = _clip.Id }] };
        var dialog = Open();

        await dialog.Find("[data-slot='0']").DragStartAsync(new());
        await dialog.Find("[data-slot='0']").DropAsync(new());

        await _boards.DidNotReceive().MoveAsync(Arg.Any<int>(), Arg.Any<int>());
    }

    /// <summary>A drop with no drag from this board (a file from the desktop) is not a move.</summary>
    [Fact]
    public async Task ADropWithNoPadDragged_MovesNothing()
    {
        var dialog = Open();

        await dialog.Find("[data-slot='9']").DropAsync(new());

        await _boards.DidNotReceive().MoveAsync(Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void WhileAPadIsBeingEdited_NothingCanBeDragged()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 0, Name = "Airhorn", MediaId = _clip.Id }] };
        var dialog = Open();

        dialog.Find("[data-slot='4']").Click();

        Assert.NotEqual("true", dialog.Find("[data-slot='0']").GetAttribute("draggable"));
    }

    [Fact]
    public async Task TheSlotUnderADraggedPad_IsMarked()
    {
        _board = new Board { Pads = [new SoundBoardPad { Slot = 0, Name = "Airhorn", MediaId = _clip.Id }] };
        var dialog = Open();

        await dialog.Find("[data-slot='0']").DragStartAsync(new());
        await dialog.Find("[data-slot='9']").DragEnterAsync(new());

        Assert.Contains("kh-sound-board__pad--drop", dialog.Find("[data-slot='9']").ClassName);
        Assert.Contains("kh-sound-board__pad--dragging", dialog.Find("[data-slot='0']").ClassName);

        await dialog.Find("[data-slot='0']").DragEndAsync(new());
        Assert.DoesNotContain("kh-sound-board__pad--drop", dialog.Find("[data-slot='9']").ClassName);
    }
}
