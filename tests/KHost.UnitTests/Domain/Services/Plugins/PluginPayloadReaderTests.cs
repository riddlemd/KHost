using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;
using KHost.Domain.Services.Plugins;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace KHost.UnitTests.Domain.Services.Plugins;

public class PluginPayloadReaderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-payload-test-");
    private readonly PluginPayloadReader _reader = new();

    public void Dispose()
    {
        try { _root.Delete(recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Requirements this host runs: its own version, its own major's first release, and the
    /// legacy 0.61 surface every released plugin was built against.</summary>
    public static TheoryData<string> ContractsThisHostRuns()
    {
        var host = ContractsVersion.ThisHost;

        return new TheoryData<string>(new[] { host.ToString(), $"{host.Major}.0.0", "0.61.0", "0.61.3" }.Distinct());
    }

    [Theory]
    [MemberData(nameof(ContractsThisHostRuns))]
    public void Unpack_NeedsContractsThisHostHas_ReturnsTheManifest(string contracts)
        => Assert.Equal("Test Plugin", _reader.Unpack(BuildZip(contracts), Destination()).Manifest.Name);

    [Fact]
    public void Unpack_NeedsANewerMinor_RefusesSayingKHostNeedsTheUpdate()
    {
        var host = ContractsVersion.ThisHost;

        var error = Assert.Throws<InvalidOperationException>(() => _reader.Unpack(BuildZip($"{host.Major}.{host.Minor + 1}.0"), Destination()));

        Assert.Contains("Needs a newer KHost", error.Message);
    }

    [Fact]
    public void Unpack_NeedsAnOlderMajor_RefusesSayingThePluginNeedsTheUpdate()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _reader.Unpack(BuildZip("0.60.0"), Destination()));

        Assert.Contains("it needs an update", error.Message);
    }

    // MIGRATION: test of the legacy 0.61 / apiVersion 8 plugin gate; remove at contracts 2.0
    [Fact]
    public void Unpack_NoDepsJsonButLegacyApiVersion8_ReturnsTheManifest()
        => Assert.Equal(8, _reader.Unpack(BuildZip(contracts: null, apiVersion: 8), Destination()).Manifest.ApiVersion);

    // MIGRATION: test of the legacy 0.61 / apiVersion 8 plugin gate; remove at contracts 2.0
    [Fact]
    public void Unpack_NoDepsJsonAndAnOlderLegacyApiVersion_RefusesSayingThePluginNeedsTheUpdate()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _reader.Unpack(BuildZip(contracts: null, apiVersion: 7), Destination()));

        Assert.Contains("it needs an update", error.Message);
    }

    // MIGRATION: test of the legacy 0.61 / apiVersion 8 plugin gate; remove at contracts 2.0
    [Fact]
    public void Unpack_DepsJsonNamesNewerContracts_RefusesEvenWithLegacyApiVersion8()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _reader.Unpack(BuildZip($"{ContractsVersion.ThisHost.Major + 1}.0.0", apiVersion: 8), Destination()));

        Assert.Contains("Needs a newer KHost", error.Message);
    }

    [Fact]
    public void UnpackForCatalog_NeedsANewerMajor_ReturnsTheManifest()
        => Assert.Equal("Test Plugin", _reader.UnpackForCatalog(BuildZip($"{ContractsVersion.ThisHost.Major + 1}.0.0"), Destination()).Manifest.Name);

    [Fact]
    public void UnpackForCatalog_NamesNoContractsAtAll_Refuses()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _reader.UnpackForCatalog(BuildZip(contracts: null), Destination()));

        Assert.Contains("Names no contracts version", error.Message);
    }

    [Fact]
    public void UnpackForCatalog_EntryAssemblyMissing_StillRefuses()
        => Assert.Throws<InvalidOperationException>(() => _reader.UnpackForCatalog(BuildZip($"{ContractsVersion.ThisHost.Major + 1}.0.0", includeEntryAssembly: false), Destination()));

    /// <summary>A plugin of themes alone has no code to read a requirement from; it needs the contracts
    /// that introduced themes, which this host has.</summary>
    [Fact]
    public void Unpack_AThemeOnlyPlugin_ReturnsTheManifest()
    {
        var path = Path.Combine(_root.FullName, $"{Guid.NewGuid():N}.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(archive, PluginLoader.ManifestFileName, """
                { "id": "7e000000-0000-4000-8000-0000000007e2", "name": "Theme Pack", "version": "1.0.0",
                  "themes": [{ "name": "Neon", "file": "neon.css" }] }
                """);
            Write(archive, "neon.css", ":root { --kh-primary: #ff00aa; }");
        }

        var unpacked = _reader.Unpack(path, Destination());

        Assert.Null(unpacked.Manifest.EntryAssembly);
        Assert.Equal("neon.css", Assert.Single(unpacked.Manifest.Themes).File);
    }

    /// <summary>A sound pack has no code either; it needs the contracts that introduced sounds.</summary>
    [Fact]
    public void Unpack_ASoundOnlyPlugin_ReturnsTheManifest()
    {
        var path = Path.Combine(_root.FullName, $"{Guid.NewGuid():N}.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(archive, PluginLoader.ManifestFileName, """
                { "id": "50000000-0000-4000-8000-0000000005a2", "name": "Pub Pack", "version": "1.0.0",
                  "sounds": [{ "name": "Bell", "file": "bell.mp3" }] }
                """);
            Write(archive, "bell.mp3", "ID3");
        }

        var unpacked = _reader.Unpack(path, Destination());

        Assert.Null(unpacked.Manifest.EntryAssembly);
        Assert.Equal("bell.mp3", Assert.Single(unpacked.Manifest.Sounds).File);
    }

/// <summary>The install check reads the same manifest as startup: a null list is empty there too,
    /// so a download is refused for what it lacks, with a reason, not with a crash.</summary>
    [Fact]
    public void Unpack_NullContentListsAndNoCode_RefusesSayingThereIsNothingToInstall()
    {
        var path = Path.Combine(_root.FullName, $"{Guid.NewGuid():N}.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            Write(archive, PluginLoader.ManifestFileName, """
                { "id": "6c000000-0000-4000-8000-0000000006c3", "name": "Empty", "version": "1.0.0",
                  "themes": null, "sounds": null }
                """);

        var error = Assert.Throws<InvalidOperationException>(() => _reader.Unpack(path, Destination()));

        Assert.Contains("nothing else to install", error.Message);
    }

    [Fact]
    public void Unpack_ASoundPackWithANullTheme_ReturnsItsSounds()
    {
        var path = Path.Combine(_root.FullName, $"{Guid.NewGuid():N}.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write(archive, PluginLoader.ManifestFileName, """
                { "id": "6c000000-0000-4000-8000-0000000006c4", "name": "Pub Pack", "version": "1.0.0",
                  "themes": null, "sounds": [null, { "name": "Bell", "file": "bell.mp3" }] }
                """);
            Write(archive, "bell.mp3", "ID3");
        }

        var unpacked = _reader.Unpack(path, Destination());

        Assert.Empty(unpacked.Manifest.Themes);
        Assert.Equal("bell.mp3", Assert.Single(unpacked.Manifest.Sounds).File);
    }

    private string Destination() => Path.Combine(_root.FullName, Guid.NewGuid().ToString("N"));

    private string BuildZip(string? contracts, int? apiVersion = null, bool includeEntryAssembly = true)
    {
        var path = Path.Combine(_root.FullName, $"{Guid.NewGuid():N}.zip");

        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var manifest = new PluginManifest
            {
                Id = Guid.NewGuid(),
                Name = "Test Plugin",
                Version = "1.0.0",
                EntryAssembly = "Test.dll",
                ApiVersion = apiVersion,
            };

            Write(archive, PluginLoader.ManifestFileName, JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web));

            if (contracts is not null)
                Write(archive, "Test.deps.json", PluginDepsJson.For(contracts));

            if (includeEntryAssembly)
                Write(archive, "Test.dll", "not really an assembly");
        }

        return path;
    }

    private static void Write(ZipArchive archive, string name, string content)
    {
        using var stream = archive.CreateEntry(name).Open();

        stream.Write(Encoding.UTF8.GetBytes(content));
    }
}
