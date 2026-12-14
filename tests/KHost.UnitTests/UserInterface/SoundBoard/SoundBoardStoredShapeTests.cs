using System.Text.Json;
using KHost.UserInterface.Models;

namespace KHost.UnitTests.UserInterface.SoundBoard;

/// <summary>The sound board is kept in <c>sound-board.json</c>: a pad saved before the code said
/// "color" keeps its color, and saving writes the same key back.</summary>
public class SoundBoardStoredShapeTests
{
    [Fact]
    public void APadSavedWithTheColourKey_KeepsItsColor()
    {
        var pad = JsonSerializer.Deserialize<SoundBoardPad>("""{ "slot": 2, "name": "Cheer", "colour": "#22a06b" }""", JsonSerializerOptions.Web)!;

        Assert.Equal("#22a06b", pad.Color);
    }

    [Fact]
    public void Saving_WritesTheColourKey_AsStoredBoardsHaveIt()
    {
        var json = JsonSerializer.Serialize(new SoundBoardPad { Slot = 0, Name = "Airhorn", Color = "#ff0000" }, JsonSerializerOptions.Web);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("#ff0000", doc.RootElement.GetProperty("colour").GetString());
        Assert.False(doc.RootElement.TryGetProperty("color", out _));
    }
}
