using System.Text.Json;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.SoundBoard;

/// <summary>The sound board is kept in <c>sound-board.json</c>: a pad's color is saved as
/// <c>color</c>. (Boards saved as <c>colour</c> before the rename only held starter colors; their
/// pads start from the default again.)</summary>
public class SoundBoardStoredShapeTests
{
    [Fact]
    public void Saving_WritesTheColorKey()
    {
        var json = JsonSerializer.Serialize(new SoundBoardPad { Slot = 0, Name = "Airhorn", Color = "#ff0000" }, JsonSerializerOptions.Web);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("#ff0000", doc.RootElement.GetProperty("color").GetString());
        Assert.False(doc.RootElement.TryGetProperty("colour", out _));
    }

    [Fact]
    public void APadSavedWithTheColorKey_KeepsItsColor()
    {
        var pad = JsonSerializer.Deserialize<SoundBoardPad>("""{ "slot": 2, "name": "Cheer", "color": "#22a06b" }""", JsonSerializerOptions.Web)!;

        Assert.Equal("#22a06b", pad.Color);
    }
}
