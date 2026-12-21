using System.Globalization;
using KHost.Abstractions.Services;
using Microsoft.Extensions.Logging.Abstractions;
using KHost.Abstractions.Models;
using KHost.Domain.Services;
using KHost.Domain.Services.BurnIn;
using KHost.Common.Media;

namespace KHost.UnitTests.Domain.Services;

public class HlsMediaStreamServiceTests : IDisposable
{
    /// <summary>The file <see cref="OpenEmptySessionAsync"/> opens, in the folder above every session's own.</summary>
    private const string Anchor = "anchor.txt";

    /// <summary>A row standing for <see cref="Anchor"/>'s full path, which is only known per test.</summary>
    private const string AnchorByItsFullPath = "<the anchor's full path>";

    private readonly string _workingDirectory =
        Path.Combine(Path.GetTempPath(), $"khost-stream-tests-{Guid.NewGuid():n}");

    private readonly HlsMediaStreamService _service;

    public HlsMediaStreamServiceTests()
        => _service = new HlsMediaStreamService(
            NullLogger<HlsMediaStreamService>.Instance,
            new TestOptionsMonitor<HlsMediaStreamService.ServiceOptions>(new HlsMediaStreamService.ServiceOptions
            {
                BaseAddress = "http://host:5251",
                WorkingDirectory = _workingDirectory,
            }),
            // The real router with nothing registered: every path resolves to itself, which is
            // what the host does for all but a provider's own container.
            new PlayableMediaSourceService(NullLogger<PlayableMediaSourceService>.Instance, []),
            TimeProvider.System,
            Substitute.For<IFFmpegService>(),
            new SoftwareEncoderSelector());

    [Fact]
    public void BuildArguments_TargetsCodecsEveryConsumerDecodes()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2));

        // The intersection of Chromecast, Safari and browser support. Widening any of these
        // silently drops one class of consumer.
        Assert.Contains("-c:v libx264", arguments);
        Assert.Contains("-profile:v main", arguments);
        Assert.Contains("-level 4.1", arguments);
        Assert.Contains("-c:a aac", arguments);
        Assert.Contains("-ar 44100", arguments);
    }

    [Fact]
    public void BuildArguments_SegmentsAsMpegTs_NotFragmentedMp4()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2));

        // CMAF/fMP4 needs a newer player device than TS does.
        Assert.Contains("-f hls", arguments);
        Assert.Contains("seg_%05d.ts", arguments);
    }

    [Fact]
    public void BuildArguments_PutsSeekBeforeTheInput()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.FromSeconds(42), 0, 0, 2));

        // Input-side -ss is the fast one; after -i ffmpeg decodes everything it skips.
        Assert.True(arguments.IndexOf("-ss 42.000", StringComparison.Ordinal)
                    < arguments.IndexOf("-i ", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildArguments_OmitsTheSeek_WhenStartingAtZero()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2));

        Assert.DoesNotContain("-ss ", arguments);
    }

    [Fact]
    public void BuildArguments_PairsGraphicsWithTheirCompanionAudio()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.Zero, 0, 0, 2) { CompanionAudioPath = "/songs/a.mp3" });

        Assert.Contains("-i \"/songs/a.cdg\"", arguments);
        Assert.Contains("-i \"/songs/a.mp3\"", arguments);

        // Without the mapping ffmpeg takes both streams from the first input, which has no audio.
        Assert.Contains("-map \"[v]\" -map 1:a:0", arguments);
    }

    /// <summary>A .cdg emits a frame only when the graphics change, so x264 is handed a wildly
    /// variable rate and encodes far more than the picture needs.</summary>
    /// <remarks>Measured on two songs: 110 and 154 CPU-seconds without this against 33 and 44 with
    /// it, for the same segments either way. The renderer has always done this; streaming did not,
    /// which made playing a CDG without a render cost three times what it had to.</remarks>
    [Fact]
    public void BuildArguments_GivesGraphicsAConstantFrameRate()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.Zero, 0, 0, 2) { CompanionAudioPath = "/songs/a.mp3" });

        Assert.Contains("-r 30", arguments, StringComparison.Ordinal);
    }

    /// <summary>A .cdg's picture stops at its last graphics change, seconds before the audio, and
    /// a player stalls on the missing video instead of ending the song.</summary>
    [Fact]
    public void BuildArguments_HoldsTheGraphicsUntilTheAudioEnds_ForAPairedSource()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.Zero, 0, 0, 2) { CompanionAudioPath = "/songs/a.mp3" });

        Assert.Contains("[0:v:0]tpad=stop=-1:stop_mode=clone,fps=30[graphics]", arguments);
        Assert.Contains(" -shortest ", arguments);
    }

    [Fact]
    public void BuildArguments_HoldsTheGraphicsAndRetimesThem_AtAChangedTempo()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.Zero, 0, 20, 2) { CompanionAudioPath = "/songs/a.mp3" });

        Assert.Contains("[0:v:0]tpad=stop=-1:stop_mode=clone,setpts=PTS/1.200000,fps=30[graphics]", arguments);
        Assert.Contains(" -shortest ", arguments);
    }

    /// <summary>With no audio there is nothing to end an endless picture, and the encode would
    /// never finish.</summary>
    [Fact]
    public void BuildArguments_NeverHoldsGraphics_WithNoAudioToEndThem()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.Zero, 0, 0, 2));

        Assert.DoesNotContain("tpad", arguments);
        Assert.DoesNotContain("-shortest", arguments);
    }

    /// <summary>A video's own tracks end where they end; cutting to the shorter would clip one.</summary>
    [Fact]
    public void BuildArguments_LeavesAnOrdinaryVideosEndAlone()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2));

        Assert.DoesNotContain("tpad", arguments);
        Assert.DoesNotContain("-shortest", arguments);
    }

    /// <summary>An ordinary video already has a frame rate; forcing one would resample it.</summary>
    [Fact]
    public void BuildArguments_LeavesAnOrdinaryVideosFrameRateAlone()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2));

        Assert.DoesNotContain("-r 30", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildArguments_SeeksOnTheOutput_ForAPairedSource()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.FromSeconds(42), 0, 0, 2) { CompanionAudioPath = "/songs/a.mp3" });

        // An input seek lands mid-packet and CDG decodes to garbage from there.
        var seek = arguments.IndexOf("-ss 42.000", StringComparison.Ordinal);
        var lastInput = arguments.LastIndexOf("-i \"", StringComparison.Ordinal);
        Assert.True(seek > lastInput, $"seek must follow both inputs: {arguments}");
    }

    [Fact]
    public void BuildArguments_SeeksOnTheOutput_ForGraphicsWithNoAudioBesideThem()
    {
        // The stateful decode is what forces the slow seek, not the pairing. CompactDiscPlusGraphicsRenderer
        // refuses this pairing before the encoder ever sees it, so this is defence in depth — but
        // the predicate has to be about the decode, or it is right only by coincidence.
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.FromSeconds(42), 0, 0, 2));

        var seek = arguments.IndexOf("-ss 42.000", StringComparison.Ordinal);
        var lastInput = arguments.LastIndexOf("-i \"", StringComparison.Ordinal);
        Assert.True(seek > lastInput, $"seek must follow the input: {arguments}");
    }

    [Fact]
    public void BuildArguments_KeepsTheFastInputSeek_ForAnOrdinaryFile()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.FromSeconds(42), 0, 0, 2));

        Assert.True(
            arguments.IndexOf("-ss 42.000", StringComparison.Ordinal)
                < arguments.IndexOf("-i \"", StringComparison.Ordinal),
            arguments);
    }

    [Fact]
    public void BuildArguments_AddsAPitchFilter_OnlyWhenShifted()
    {
        Assert.DoesNotContain("asetrate", HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2)));
        Assert.Contains("asetrate", HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 2, 0, 2)));
    }

    [Fact]
    public void BuildArguments_ForcesKeyframesOnTime_NotOnAFrameCount()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2));

        // -g is frames, so it equals the segment length at one source frame rate only, and the
        // muxer cuts only where a keyframe already is.
        Assert.Contains("-force_key_frames \"expr:gte(t,n_forced*2)\"", arguments);
        Assert.DoesNotContain("-g 60", arguments);
        Assert.DoesNotContain("-keyint_min", arguments);
    }

    [Fact]
    public void BuildArguments_TiesForcedKeyframesToTheSegmentLength()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 4));

        // A keyframe interval disagreeing with hls_time gives ragged segments.
        Assert.Contains("-force_key_frames \"expr:gte(t,n_forced*4)\"", arguments);
        Assert.Contains("-hls_time 4", arguments);
    }

    [Fact]
    public void BuildArguments_ResamplesBeforeReinterpretingTheSampleRate()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 2, 0, 2));

        // asetrate reinterprets whatever rate reaches it, and the atempo below compensates only
        // for the intended ratio, so a 48kHz source drifts off the video without this.
        Assert.Contains("aresample=44100,asetrate=", arguments);
        Assert.True(
            arguments.IndexOf("aresample=44100,asetrate=", StringComparison.Ordinal)
                < arguments.IndexOf("atempo=", StringComparison.Ordinal),
            arguments);
    }

    [Theory]
    [InlineData(-6)]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(6)]
    public void BuildArguments_KeepsTheCompensatingTempoWithinWhatAtempoAccepts(int semitones)
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, semitones, 0, 2));

        var start = arguments.IndexOf("atempo=", StringComparison.Ordinal) + "atempo=".Length;
        var end = arguments.IndexOf('"', start);
        var tempo = double.Parse(arguments[start..end], CultureInfo.InvariantCulture);

        // atempo rejects anything under 0.5, and chaining is the only way past it. Across the
        // supported range pitch alone never gets there; combining it with a tempo change would.
        Assert.InRange(tempo, 0.5, 100.0);
    }

    [Fact]
    public void BuildArguments_RetimesThePicture_WhenTempoChanges()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 25, 2));

        // -af only touches audio, so without this the picture runs at its own speed.
        Assert.Contains("-vf \"setpts=PTS/1.250000\"", arguments);
    }

    [Fact]
    public void BuildArguments_LeavesThePictureAlone_AtTheRecordedTempo()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 6, 0, 2));

        // A pitch shift is audio only; retiming the video for it would desync the lyrics.
        Assert.DoesNotContain("-vf", arguments);
        Assert.DoesNotContain("setpts", arguments);
    }

    [Fact]
    public void BuildArguments_ChainsAtempo_WhereOneStageWouldFallBelowItsFloor()
    {
        // Pitch up against tempo down is the corner: 0.5 / 2^(6/12) is 0.354, which ffmpeg
        // rejects outright rather than clamping.
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 6, -50, 2));

        Assert.Equal(2, CountOccurrences(arguments, "atempo="));
        Assert.All(AtempoFactors(arguments), f => Assert.InRange(f, 0.5, 100.0));
    }

    [Fact]
    public void BuildArguments_UsesASingleAtempoStage_WhereItFits()
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, -50, 2));

        Assert.Equal(1, CountOccurrences(arguments, "atempo="));
    }

    [Theory]
    [InlineData(0, 50)]
    [InlineData(0, -50)]
    [InlineData(6, -50)]
    [InlineData(-6, 50)]
    [InlineData(6, 50)]
    [InlineData(-6, -50)]
    [InlineData(3, -20)]
    [InlineData(-2, 15)]
    public void BuildArguments_ComposesPitchAndTempoIntoTheRequestedRate(int pitch, int tempo)
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, pitch, tempo, 2));

        // asetrate speeds audio up by the pitch ratio as a side effect, so the atempo stages carry
        // both the undo and the wanted tempo. Get their product wrong and it drifts, not fails.
        var speed = AsetrateRatio(arguments) * AtempoFactors(arguments).Aggregate(1.0, (a, f) => a * f);

        Assert.Equal(StreamRate.FromTempo(tempo), speed, 4);
    }

    [Theory]
    [InlineData(6, -50)]
    [InlineData(-6, 50)]
    [InlineData(4, 25)]
    public void BuildArguments_ShiftsPitchByTheSemitoneRatio_WhateverTheTempo(int pitch, int tempo)
    {
        var arguments = HlsArguments.BuildArguments(new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, pitch, tempo, 2));

        // The perceived key is asetrate's alone: atempo restores length without touching it.
        Assert.Equal(Math.Pow(2.0, pitch / 12.0), AsetrateRatio(arguments), 4);
    }

    [Fact]
    public void BuildArguments_BalancesTheVoicesOverTheMusic()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = ThreeTrackMix(lead: 40, backing: 80) });

        // The music is the reference the voices are set against, so it is never anything but full.
        Assert.Contains("[0:a:0]volume=1.000[m0]", arguments);
        Assert.Contains("[0:a:2]volume=0.400[l2]", arguments);
        Assert.Contains("[0:a:1]volume=0.800[b1]", arguments);
    }

    [Fact]
    public void BuildArguments_KeepsAmixFromNormalising()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = ThreeTrackMix(100, 100) });

        // Left to normalise, amix divides by the input count and drops the whole mix several dB.
        Assert.Contains("amix=inputs=3:normalize=0", arguments);
    }

    [Fact]
    public void BuildArguments_MapsTheMixedResult_NotARawTrack()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = ThreeTrackMix(0, 100) });

        // Without saying which streams to take, ffmpeg carries a raw track through beside the mix.
        Assert.Contains("-map 0:v:0? -map \"[a]\"", arguments);
        Assert.DoesNotContain("-af", arguments);
    }

    [Fact]
    public void BuildArguments_MapsThePictureOptionally_SoAnAudioOnlyMixStillOpens()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.stems", TimeSpan.Zero, 0, 0, 2) { Mix = ThreeTrackMix(50, 50) });

        // A stems-only container has no video stream, and a required mapping onto one is fatal:
        // ffmpeg exits before a segment is written, which reads as the song simply never starting.
        Assert.Contains("-map 0:v:0?", arguments);
        Assert.DoesNotContain("-map 0:v:0 ", arguments);
    }

    [Fact]
    public void BuildArguments_RidesPitchAndTempoOnTheMix_NotOnOneTrack()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 2, -10, 2) { Mix = ThreeTrackMix(50, 50) });

        // The transposition belongs to the song, so it has to come after the voices are combined.
        var mix = arguments.IndexOf("amix=", StringComparison.Ordinal);
        var pitch = arguments.IndexOf("asetrate=", StringComparison.Ordinal);

        Assert.True(mix < pitch, arguments);
        Assert.Contains("[x]aresample=", arguments);
    }

    [Fact]
    public void BuildArguments_LeavesASingleTrackFileOnTheSimplePath()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 2, 0, 2) { Mix = new AudioMix([new AudioTrack(0, AudioTrackRole.Music, "Instrumental")], 0, 100) });

        // One track is nothing to balance; building a graph for it would only add ways to fail.
        Assert.DoesNotContain("filter_complex", arguments);
        Assert.Contains("-af", arguments);
    }

    [Fact]
    public void BuildArguments_MixesWhatTheFileHas_WhenThereIsNoBackingTrack()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = new AudioMix(
            [
                new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
                new AudioTrack(1, AudioTrackRole.Lead, "Lead Vocal"),
            ], LeadVolume: 30, BackingVolume: 100) });

        Assert.Contains("amix=inputs=2:normalize=0", arguments);
        Assert.Contains("[0:a:1]volume=0.300[l1]", arguments);
    }

    [Theory]
    [InlineData(-40, "0.000")]
    [InlineData(180, "1.000")]
    public void BuildArguments_ClampsAVolumeToWhatAFaderCanAsk(int lead, string expected)
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = ThreeTrackMix(lead, 100) });

        Assert.Contains($"volume={expected}[l2]", arguments);
    }

    [Fact]
    public void BuildArguments_GivesEachSingersLeadItsOwnLevel()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = new AudioMix(
            [
                new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
                new AudioTrack(1, AudioTrackRole.Backing, "Backing Vocal"),
                new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
                new AudioTrack(3, AudioTrackRole.Lead, "Lead Vocal (♀)") { Voice = "♀" },
            ], LeadVolume: 10, BackingVolume: 100)
            {
                VoiceVolumes = new Dictionary<string, int> { ["♂"] = 60, ["♀"] = 20 },
            } });

        Assert.Contains("[0:a:2]volume=0.600[l2]", arguments);
        Assert.Contains("[0:a:3]volume=0.200[l3]", arguments);
        // A pad label per track: two leads sharing one is a graph ffmpeg refuses to build.
        Assert.Contains("[m0][b1][l2][l3]amix=inputs=4:normalize=0", arguments);
    }

    [Fact]
    public void BuildArguments_ALeadWhoseVoiceHasNoLevel_RidesAtTheLeadLevel()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.mp4", TimeSpan.Zero, 0, 0, 2) { Mix = new AudioMix(
            [
                new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
                new AudioTrack(1, AudioTrackRole.Lead, "Lead Vocal (♂)") { Voice = "♂" },
                new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal"),
            ], LeadVolume: 30, BackingVolume: 100)
            {
                VoiceVolumes = new Dictionary<string, int> { ["♀"] = 90 },
            } });

        Assert.Contains("[0:a:1]volume=0.300[l1]", arguments);
        Assert.Contains("[0:a:2]volume=0.300[l2]", arguments);
    }

    [Fact]
    public void BuildArguments_MixesACdgCompanionsTracks_FromTheAudioInput()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.Zero, 0, 0, 2)
            {
                CompanionAudioPath = "/songs/a.m4a", Mix = ThreeTrackMix(lead: 40, backing: 80),
            });

        // The .cdg is input 0 and carries no sound; the tracks are in the audio beside it.
        Assert.Contains("[1:a:0]volume=1.000[m0]", arguments);
        Assert.Contains("[1:a:2]volume=0.400[l2]", arguments);
        Assert.DoesNotContain("[0:a:", arguments);
    }

    [Fact]
    public void BuildArguments_MixesACdgCompanionsTracks_FromTheAudioInput_UnderBurnedInWords()
    {
        var arguments = HlsArguments.BuildArguments(
            new EncodeInputs("/songs/a.cdg", TimeSpan.Zero, 0, 0, 2)
            {
                CompanionAudioPath = "/songs/a.m4a",
                Mix = ThreeTrackMix(lead: 40, backing: 80),
                BurnIn = new BurnInOverlay(1280, 720, 30, BurnInBase.SourceVideo),
            });

        Assert.Contains("[1:a:1]volume=0.800[b1]", arguments);
        Assert.DoesNotContain("[0:a:", arguments);
    }

    /// <summary>Named and ordered as the real files are: music first, then backing, then lead.</summary>
    private static AudioMix ThreeTrackMix(int lead, int backing) => new(
    [
        new AudioTrack(0, AudioTrackRole.Music, "Instrumental"),
        new AudioTrack(1, AudioTrackRole.Backing, "Backing Vocal"),
        new AudioTrack(2, AudioTrackRole.Lead, "Lead Vocal"),
    ], lead, backing);

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            count++;

        return count;
    }

    private static double AsetrateRatio(string arguments)
    {
        const string marker = "asetrate=44100*";
        var at = arguments.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return 1.0;

        at += marker.Length;
        var end = arguments.IndexOfAny([',', '"'], at);
        return double.Parse(arguments[at..end], CultureInfo.InvariantCulture);
    }

    private static List<double> AtempoFactors(string arguments)
    {
        var factors = new List<double>();
        const string marker = "atempo=";

        for (var at = arguments.IndexOf(marker, StringComparison.Ordinal); at >= 0;
             at = arguments.IndexOf(marker, at + 1, StringComparison.Ordinal))
        {
            var start = at + marker.Length;
            var end = arguments.IndexOfAny([',', '"'], start);
            factors.Add(double.Parse(arguments[start..end], CultureInfo.InvariantCulture));
        }

        return factors;
    }

    [Fact]
    public async Task OpenAsync_ThrowsForAMissingFile()
        => await Assert.ThrowsAsync<FileNotFoundException>(
            () => _service.OpenAsync(Path.Combine(_workingDirectory, "nope.mp4")));

    /// <summary>The guard behind the <c>/media/{session}/{file}</c> route. Each row asks a live
    /// session for a name that points at a real file (one level above the session's folder, by
    /// <c>..</c> or by its full path, or inside a sub-folder), so only the name check stands
    /// between the request and that file.</summary>
    [Theory]
    [InlineData("../" + Anchor)]
    [InlineData(AnchorByItsFullPath)]
    [InlineData("sub/lead.ogg")]
    [InlineData("..\\" + Anchor)]
    [InlineData("sub\\lead.ogg")]
    [InlineData(" ")]
    [InlineData("")]
    public async Task ResolveArtifact_RejectsAnythingThatIsNotABareFileName(string row)
    {
        // Writes the anchor file into the folder above the session's own.
        var session = await OpenEmptySessionAsync();
        var anchor = Path.Combine(_workingDirectory, Anchor);
        var fileName = row == AnchorByItsFullPath ? anchor : row;

        // The file the name reaches is there, wherever this OS takes the name (a backslash is a
        // separator on Windows and part of the name elsewhere).
        var reached = Path.Combine(session.WorkingDirectory!, fileName);
        var placed = TryPlaceFileAt(reached);
        Assert.True(placed || string.IsNullOrWhiteSpace(fileName), $"Could not put a file at '{reached}'.");
        Assert.True(File.Exists(anchor));

        // Control: the session is live, so a refusal below is the name check's, not the lookup's.
        var bare = Path.Combine(session.WorkingDirectory!, "lead.ogg");
        await File.WriteAllTextAsync(bare, "x");
        Assert.Equal(bare, _service.ResolveArtifact(session.Id, "lead.ogg"));

        Assert.Null(_service.ResolveArtifact(session.Id, fileName));
    }

    [Fact]
    public void ResolveArtifact_ReturnsNullForAnUnknownSession()
        => Assert.Null(_service.ResolveArtifact("no-such-session", "stream.m3u8"));

    [Fact]
    public async Task ResolveArtifact_AFileInAnOpenSession_IsItsPathInThatSessionsFolder()
    {
        var session = await OpenEmptySessionAsync();
        var written = Path.Combine(session.WorkingDirectory!, "lead.ogg");
        await File.WriteAllTextAsync(written, "x");

        Assert.Equal(written, _service.ResolveArtifact(session.Id, "lead.ogg"));
    }

    [Fact]
    public async Task ResolveArtifact_AFileTheSessionDoesNotHave_IsNull()
    {
        var session = await OpenEmptySessionAsync();

        Assert.Null(_service.ResolveArtifact(session.Id, "lead.ogg"));
    }

    [Fact]
    public async Task ResolveArtifact_AfterTheSessionCloses_IsNull()
    {
        var session = await OpenEmptySessionAsync();
        await _service.CloseAsync(session.Id);

        // Put back after the close's own delete, so only the session lookup can answer null.
        Directory.CreateDirectory(session.WorkingDirectory!);
        await File.WriteAllTextAsync(Path.Combine(session.WorkingDirectory!, "lead.ogg"), "x");

        Assert.Null(_service.ResolveArtifact(session.Id, "lead.ogg"));
    }

    /// <summary>A host's Stop closes the song's stream on the console's own thread: the teardown
    /// (killing ffmpeg, waiting for the word painter, deleting the folder) runs elsewhere, so the
    /// console never stalls on it, while the close still waits for it to finish.</summary>
    [Fact]
    public async Task CloseAsync_TearsTheSessionDownOffTheCallersThread()
    {
        var session = await OpenEmptySessionAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.RunTeardown = async work =>
        {
            await release.Task;
            work();
        };

        var close = _service.CloseAsync(session.Id);

        // Back with the caller before any teardown, and no longer served.
        Assert.False(close.IsCompleted);
        Assert.True(Directory.Exists(session.WorkingDirectory));
        Assert.Null(_service.ResolveArtifact(session.Id, "stream.m3u8"));

        release.SetResult();
        await close.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(Directory.Exists(session.WorkingDirectory));
    }

    [Fact]
    public void BuildArtifactUrl_IsTheMediaRouteUnderTheBaseAddress()
        => Assert.Equal("http://host:5251/media/abc/seg_00001.ts", _service.BuildArtifactUrl("abc", "seg_00001.ts"));

    [Fact]
    public void BuildImageUrl_IsTheImageRouteUnderTheBaseAddress()
    {
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        Assert.Equal("http://host:5251/media/image/0f8fad5b-d9cb-469f-a165-70867728950e", _service.BuildImageUrl(id));
    }

    [Fact]
    public void BuildArtifactUrl_ABaseAddressEndingInASlash_GetsNoDoubleSlash()
    {
        using var service = new HlsMediaStreamService(
            NullLogger<HlsMediaStreamService>.Instance,
            new TestOptionsMonitor<HlsMediaStreamService.ServiceOptions>(new HlsMediaStreamService.ServiceOptions
            {
                BaseAddress = "http://host:5251/",
                WorkingDirectory = _workingDirectory,
            }),
            new PlayableMediaSourceService(NullLogger<PlayableMediaSourceService>.Instance, []),
            TimeProvider.System,
            Substitute.For<IFFmpegService>(),
            new SoftwareEncoderSelector());

        Assert.Equal("http://host:5251/media/abc/stream.m3u8", service.BuildArtifactUrl("abc", "stream.m3u8"));
    }

    private async Task<MediaStreamSession> OpenEmptySessionAsync()
    {
        Directory.CreateDirectory(_workingDirectory);
        var anchor = Path.Combine(_workingDirectory, Anchor);
        await File.WriteAllTextAsync(anchor, "x");

        return await _service.OpenWithoutEncodeAsync(anchor);
    }

    /// <summary>Writes a file at <paramref name="path"/>, making its folder; false where the OS
    /// cannot hold one there (the session's folder itself, a blank name on Windows).</summary>
    private static bool TryPlaceFileAt(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
            return File.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _service.Dispose();
        try { Directory.Delete(_workingDirectory, recursive: true); } catch { /* scratch */ }
        GC.SuppressFinalize(this);
    }
}
