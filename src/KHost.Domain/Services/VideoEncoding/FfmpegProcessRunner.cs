using System.ComponentModel;
using System.Diagnostics;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.Domain.Services.VideoEncoding;

/// <summary>What one finished ffmpeg run said.</summary>
/// <param name="TimedOut">Killed at its deadline: it says nothing about what ffmpeg can do.</param>
internal sealed record FfmpegRun(int ExitCode, string Output, string Error, bool TimedOut = false)
{
    /// <summary>The first line ffmpeg wrote to stderr, which is the one that says what went wrong;
    /// null when it wrote nothing.</summary>
    public string? FirstErrorLine
        => Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}

/// <summary>Runs ffmpeg to completion in a directory; the seam the encoder probe is tested through.</summary>
internal interface IFfmpegProcessRunner
{
    /// <summary>The ffmpeg a song would be encoded with now, or null when there is none.</summary>
    string? Locate();

    Task<FfmpegRun> RunAsync(
        string ffmpegPath, string arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken);
}

internal sealed class FfmpegProcessRunner : IFfmpegProcessRunner
{
    private readonly Func<string?> _locate;

    /// <summary>Through the host's own lookup, so the probe tests the copy a song then runs.</summary>
    public FfmpegProcessRunner(IFFmpegService ffmpeg)
        : this(() => ffmpeg.Locate(FFmpegTool.FFmpeg))
    {
    }

    internal FfmpegProcessRunner(Func<string?> locate) => _locate = locate;

    public string? Locate() => _locate();

    public Task<FfmpegRun> RunAsync(
        string ffmpegPath, string arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken)
        => RunToExitAsync(ffmpegPath, arguments, workingDirectory, timeout, cancellationToken);

    /// <summary>Runs one of the ffmpeg programs to its exit, or kills it at <paramref name="timeout"/>;
    /// the one place KHost runs ffmpeg or ffprobe and waits for the answer.</summary>
    /// <param name="workingDirectory">Where it runs; null for this process's own.</param>
    /// <exception cref="Win32Exception">It could not be started.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was
    /// cancelled; a timeout is a <see cref="FfmpegRun.TimedOut"/> run instead.</exception>
    internal static async Task<FfmpegRun> RunToExitAsync(
        string program, string arguments, string? workingDirectory, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (workingDirectory is not null) start.WorkingDirectory = workingDirectory;

        using var process = Process.Start(start) ?? throw new Win32Exception("the process did not start");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        // Both pipes drained together: ffmpeg blocks once either fills.
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            // A driver that hangs opening a session, or a binary that never answers, must not
            // outlive the wait.
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            if (cancellationToken.IsCancellationRequested) throw;
            return new FfmpegRun(-1, "", $"timed out after {timeout.TotalSeconds:0}s", TimedOut: true);
        }

        return new FfmpegRun(process.ExitCode, await output, await error);
    }
}
