using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.Domain.Services.Messaging;
using KHost.Domain.Services.Visualizations;
using KHost.UserInterface.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Services;

public class PresetUploadTests : IDisposable
{
    private const string Preset = """{"baseVals":{"decay":0.98},"shapes":[],"waves":[],"frame_eqs_str":"a.zoom=1;"}""";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"khost-upload-{Guid.NewGuid():N}");
    private readonly VisualizerPresetService _service;

    public PresetUploadTests()
        => _service = new VisualizerPresetService(NullLogger<VisualizerPresetService>.Instance, new MessageBroker(NullLogger<MessageBroker>.Instance), _directory);

    public void Dispose()
    {
        try { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task ImportAsync_TheBrowserRefusesAnOversizeFile_SaysItIsOverTheLimit()
    {
        var result = await PresetUpload.ImportAsync(_service, "Huge.json", () => throw new IOException("Supplied file with size 9 bytes exceeds the maximum of 8 bytes."));

        Assert.Null(result.Preset);
        Assert.Contains("over 256 KB", result.Error);
    }

    [Fact]
    public async Task ImportAsync_ASaveThatFails_IsNotReportedAsOversize()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Swirl.json"));

        var result = await PresetUpload.ImportAsync(_service, "Swirl.json", () => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Preset)));

        Assert.Null(result.Preset);
        Assert.Contains("Could not save the preset", result.Error);
        Assert.DoesNotContain("256 KB", result.Error);
    }

    [Fact]
    public async Task ImportAsync_AValidUpload_IsSaved()
    {
        var result = await PresetUpload.ImportAsync(_service, "Swirl.json", () => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Preset)));

        Assert.Null(result.Error);
        Assert.Equal("Swirl", result.Preset!.Name);
    }

    [Fact]
    public async Task ImportAsync_AnIoFailureWhileImporting_IsNotTakenForAnOversizeFile()
    {
        var failing = new ThrowingPresets();

        await Assert.ThrowsAsync<IOException>(() => PresetUpload.ImportAsync(failing, "Swirl.json", () => new MemoryStream()));
    }

    private sealed class ThrowingPresets : IVisualiserPresetService
    {
        public IReadOnlyList<VisualiserPreset> ReadAll() => [];

        public Task<VisualiserPresetImport> ImportAsync(string fileName, Stream content, CancellationToken cancellationToken = default)
            => throw new IOException("disk failure");

        public Task<string?> ReadImportedAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public bool DeleteImported(string name) => false;
    }
}
