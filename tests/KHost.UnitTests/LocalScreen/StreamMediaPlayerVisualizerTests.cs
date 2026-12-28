using System.Text.Json;
using KHost.Abstractions.Models;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.LocalScreen;

public class StreamMediaPlayerVisualizerTests
{
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);
    private readonly List<string> _sentToPage = [];

    public StreamMediaPlayerVisualizerTests() => _player.SendToBrowser = _sentToPage.Add;

    [Theory]
    [InlineData(true, "Rovastar - Oozing Resistance", null)]
    [InlineData(true, null, "http://host/media/visualizer-presets/Mine?v=1")]
    [InlineData(false, null, null)]
    public void SetVisualizer_TellsThePageWhetherAndWhichPreset(bool enabled, string? name, string? url)
    {
        _player.SetVisualizer(new SetVisualizerCommand { Enabled = enabled, PresetName = name, PresetUrl = url });

        var message = JsonDocument.Parse(Assert.Single(_sentToPage)).RootElement;

        Assert.Equal("visualizer", message.GetProperty("type").GetString());
        Assert.Equal(enabled, message.GetProperty("enabled").GetBoolean());
        Assert.Equal(name, message.GetProperty("presetName").GetString());
        Assert.Equal(url, message.GetProperty("presetUrl").GetString());
    }

    [Fact]
    public void SetVisualizer_PassesOnHowToDrawIt()
    {
        _player.SetVisualizer(new SetVisualizerCommand { Enabled = true, PresetName = "x", Brightness = 80, Saturation = 150, Sensitivity = 250 });

        var message = JsonDocument.Parse(Assert.Single(_sentToPage)).RootElement;

        Assert.Equal(80, message.GetProperty("brightness").GetInt32());
        Assert.Equal(150, message.GetProperty("saturation").GetInt32());
        Assert.Equal(250, message.GetProperty("sensitivity").GetInt32());
    }

    [Fact]
    public void SetVisualizer_PassesOnABuiltInAndItsStyle()
    {
        _player.SetVisualizer(new SetVisualizerCommand
        {
            Enabled = true, BuiltIn = "spectrum-bars", BarCount = 16, ColorScheme = VisualiserColorScheme.Theme, Color = "#abcdef",
        });

        var message = JsonDocument.Parse(Assert.Single(_sentToPage)).RootElement;

        Assert.Equal("spectrum-bars", message.GetProperty("builtIn").GetString());
        Assert.Equal(16, message.GetProperty("barCount").GetInt32());
        Assert.Equal("theme", message.GetProperty("colorScheme").GetString());
        Assert.Equal("#abcdef", message.GetProperty("color").GetString());
    }

    [Theory]
    [InlineData("http://host/media/levels/abc")]
    [InlineData(null)]
    public void SetVisualizer_PassesOnWhereTheHostsLevelsAre(string? url)
    {
        _player.SetVisualizer(new SetVisualizerCommand { Enabled = true, PresetName = "x", LevelsUrl = url });

        var message = JsonDocument.Parse(Assert.Single(_sentToPage)).RootElement;

        Assert.Equal(url, message.GetProperty("levels").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetVisualizer_PassesOnWhetherItIsTheIdleScreens(bool idle)
    {
        _player.SetVisualizer(new SetVisualizerCommand { Enabled = true, BuiltIn = "ambient-bokeh", Idle = idle });

        var message = JsonDocument.Parse(Assert.Single(_sentToPage)).RootElement;

        Assert.Equal(idle, message.GetProperty("idle").GetBoolean());
    }

    [Theory]
    [InlineData("http://host/media/backdrops/abc")]
    [InlineData(null)]
    public void SetVisualizer_PassesOnTheVideoToPlay(string? url)
    {
        _player.SetVisualizer(new SetVisualizerCommand { Enabled = true, VideoUrl = url, Brightness = 70 });

        var message = JsonDocument.Parse(Assert.Single(_sentToPage)).RootElement;

        Assert.Equal(url, message.GetProperty("videoUrl").GetString());
        Assert.Equal(70, message.GetProperty("brightness").GetInt32());
    }
}
