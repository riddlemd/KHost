using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.IPC.SignalR.Contracts;

namespace KHost.UnitTests.Domain.Services.Displays.LocalScreen;

public class LocalScreenProviderTests
{
    [Fact]
    public void ResolveExePath_UsesExtensionlessAppHost_OnNonWindows()
    {
        var path = LocalScreenProvider.ResolveExePath(null, "/app", isWindows: false);

        Assert.Equal(Path.Combine("/app", "KHost.LocalScreen"), path);
    }

    [Fact]
    public void ResolveExePath_RunsFromInsideTheNestedBundle_OnMacOS_WhenThereIsOne()
    {
        var nested = Path.Combine("/app", "KHost.LocalScreen.app", "Contents", "MacOS", "KHost.LocalScreen");

        Assert.Equal(nested,
            LocalScreenProvider.ResolveExePath(null, "/app", isWindows: false, isMacOS: true, fileExists: p => p == nested));
    }

    // A release bundle shares KHost.app's Chromium and .NET: the screen's apphost sits beside KHost's.
    [Fact]
    public void ResolveExePath_RunsBesideKHost_OnMacOS_WhenThereIsNoNestedBundle()
        => Assert.Equal(Path.Combine("/app", "KHost.LocalScreen"),
            LocalScreenProvider.ResolveExePath(null, "/app", isWindows: false, isMacOS: true, fileExists: _ => false));

    [Fact]
    public void ResolveExePath_ConfiguredPath_WinsOnMacOSToo()
        => Assert.Equal("/custom/screen-app", LocalScreenProvider.ResolveExePath("/custom/screen-app", "/app", isWindows: false, isMacOS: true));

    [Fact]
    public void ResolveExePath_UsesExeAppHost_OnWindows()
    {
        var path = LocalScreenProvider.ResolveExePath(null, "/app", isWindows: true, fileExists: _ => false);

        Assert.Equal(Path.Combine("/app", "KHost.LocalScreen.exe"), path);
    }

    [Fact]
    public void Given_APublishedWindowsLayout_When_TheScreenExeIsResolved_Then_ItIsRiftwaysSandboxedExe()
    {
        // Given
        var published = Path.Combine("/app", LocalScreenProvider.PublishedWindowsExe);

        // When
        var path = LocalScreenProvider.ResolveExePath(null, "/app", isWindows: true, fileExists: p => p == published);

        // Then
        Assert.Equal(published, path);
    }

    [Fact]
    public void Given_APublishedWindowsLayoutAndAConfiguredPath_When_TheScreenExeIsResolved_Then_TheConfiguredPathWins()
    {
        // Given
        Func<string, bool> everythingExists = _ => true;

        // When
        var path = LocalScreenProvider.ResolveExePath("/custom/screen.exe", "/app", isWindows: true, fileExists: everythingExists);

        // Then
        Assert.Equal("/custom/screen.exe", path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveExePath_FallsBackToBaseDirectory_WhenConfiguredPathIsBlank(string? configured)
    {
        var path = LocalScreenProvider.ResolveExePath(configured, "/app", isWindows: false);

        Assert.Equal(Path.Combine("/app", "KHost.LocalScreen"), path);
    }

    [Fact]
    public void ResolveExePath_PrefersConfiguredPath_WhenProvided()
    {
        var path = LocalScreenProvider.ResolveExePath("/custom/screen-app", "/app", isWindows: false);

        Assert.Equal("/custom/screen-app", path);
    }

    [Fact]
    public void ResolveExePath_AnchorsRelativeConfiguredPath_ToBaseDirectory()
    {
        // Anchoring to the process CWD instead would resolve somewhere else entirely.
        var path = LocalScreenProvider.ResolveExePath("screens/KHost.LocalScreen", "/app", isWindows: false);

        Assert.Equal(Path.Combine("/app", "screens/KHost.LocalScreen"), path);
    }

    [Fact]
    public void BuildArguments_KeepsScreenIdWithSpacesAsOneArgument()
    {
        var args = LocalScreenProvider.BuildArguments("http://localhost:5251/ipc/screen", "Screen 1", "/keys/s.key");

        Assert.Equal(
            ["--server-uri", "http://localhost:5251/ipc/screen", "--screen-id", "Screen 1", "--key-file", "/keys/s.key"],
            args);
    }

    [Fact]
    public void BuildArguments_WithALogLevel_PassesItToTheScreen()
    {
        var args = LocalScreenProvider.BuildArguments("http://host/ipc", "Screen 1", "/keys/s.key", "Debug");

        Assert.Equal(["--log-level", "Debug"], args[^2..]);
    }

    [Fact]
    public void BuildArguments_WithNoLogLevel_LeavesTheScreenAtItsDefault()
        => Assert.DoesNotContain("--log-level", LocalScreenProvider.BuildArguments("http://host/ipc", "Screen 1", "/keys/s.key", null));

    [Fact]
    public void BuildArguments_DistinguishesScreenIdsThatDifferOnlyAfterASpace()
    {
        var first = LocalScreenProvider.BuildArguments("http://host/ipc", "Screen 1", "/keys/a.key");
        var second = LocalScreenProvider.BuildArguments("http://host/ipc", "Screen 2", "/keys/b.key");

        // Concatenating these would yield the same parsed --screen-id ("Screen") for both,
        // so two screens would collide on one id.
        Assert.NotEqual(first[3], second[3]);
    }

    [Fact]
    public void BuildArguments_PairsEachFlagWithItsValue()
    {
        var args = LocalScreenProvider.BuildArguments("http://host/ipc", "Screen 1", "/keys/s.key");

        Assert.Equal(6, args.Length);
        Assert.Equal("http://host/ipc", args[Array.IndexOf(args, "--server-uri") + 1]);
        Assert.Equal("Screen 1", args[Array.IndexOf(args, "--screen-id") + 1]);
        Assert.Equal("/keys/s.key", args[Array.IndexOf(args, "--key-file") + 1]);
    }

    [Fact]
    public void CloseSpawnedScreens_KillsAScreenItStarted()
    {
        var provider = Provider();
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        provider.CloseSpawnedScreens();

        AssertGone(pid);
    }

    // --- asked to close its window first (#23): macOS removes the copy of the app it made at launch
    //     only when the app exits normally, so a killed screen left about 300 MB behind every time.
    //     None of it may hold the console up: every step has a bound, and the kill still follows.

    [Fact]
    public void CloseSpawnedScreens_AsksTheScreenToCloseItsWindow()
    {
        var screens = Substitute.For<IScreenServer>();
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(true);
        var provider = AskingProvider(screens, [], AnsweredAsk);
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        provider.CloseSpawnedScreens();

        screens.Received(1).SendCommandAsync("Screen 1", Arg.Any<CloseWindowCommand>());
        AssertGone(pid);
    }

    [Fact]
    public void CloseSpawnedScreens_AScreenThatClosesWhenAsked_IsNotKilled()
    {
        var screens = Substitute.For<IScreenServer>();
        var killed = new List<int>();
        var provider = AskingProvider(screens, killed, AnsweredAsk);
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        // The screen closing its own window, as the real one does on the command.
        screens.SendCommandAsync("Screen 1", Arg.Any<IScreenCommand>())
            .Returns(_ => { using var self = Process.GetProcessById(pid); self.Kill(); return true; });
        provider.Track("Screen 1", screen);

        provider.CloseSpawnedScreens();

        AssertGone(pid);
        Assert.Empty(killed);
    }

    [Fact]
    public void CloseSpawnedScreens_AScreenThatStaysOpen_IsKilledOnceTheGraceIsUp()
    {
        var screens = Substitute.For<IScreenServer>();
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(true);
        var killed = new List<int>();
        var provider = AskingProvider(screens, killed, AnsweredAsk);
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        var clock = Stopwatch.StartNew();
        provider.CloseSpawnedScreens();
        clock.Stop();

        AssertGone(pid);
        Assert.Equal([pid], killed);
        Assert.InRange(clock.Elapsed, Grace * 0.9, Grace + TimeSpan.FromSeconds(2.5));
    }

    [Fact]
    public void CloseSpawnedScreens_ASendThatNeverFinishes_CannotHoldItUp()
    {
        var screens = Substitute.For<IScreenServer>();
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(new TaskCompletionSource<bool>().Task);
        var killed = new List<int>();
        var provider = AskingProvider(screens, killed);
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        var clock = Stopwatch.StartNew();
        provider.CloseSpawnedScreens();
        clock.Stop();

        AssertGone(pid);
        Assert.Equal([pid], killed);
        Assert.True(clock.Elapsed < Ask + TimeSpan.FromSeconds(2.5), $"took {clock.Elapsed}");
    }

    [Fact]
    public void CloseSpawnedScreens_ASendThatThrows_StillKillsTheScreen()
    {
        var screens = Substitute.For<IScreenServer>();
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>())
            .Returns(Task.FromException<bool>(new InvalidOperationException("hub gone")));
        var killed = new List<int>();
        var provider = AskingProvider(screens, killed);
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        provider.CloseSpawnedScreens();

        AssertGone(pid);
        Assert.Equal([pid], killed);
    }

    [Fact]
    public void CloseSpawnedScreens_AScreenNotYetConnected_IsKilledWithoutWaiting()
    {
        var screens = Substitute.For<IScreenServer>();
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(false);
        var killed = new List<int>();
        var provider = AskingProvider(screens, killed);
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        var clock = Stopwatch.StartNew();
        provider.CloseSpawnedScreens();
        clock.Stop();

        AssertGone(pid);
        Assert.Equal([pid], killed);
        Assert.True(clock.Elapsed < Grace, $"waited {clock.Elapsed} for a screen that was never asked");
    }

    [Fact]
    public void CloseSpawnedScreens_SeveralScreensStayingOpen_ShareOneGrace()
    {
        var screens = Substitute.For<IScreenServer>();
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(true);
        // Time only the waiting, never the kills: killing a process tree can take most of a second on
        // a loaded machine, which made a whole-call stopwatch fail with nothing wrong.
        var clock = Stopwatch.StartNew();
        var killsStartedAt = new List<TimeSpan>();
        var provider = new LocalScreenProvider(
            Options.Create(new LocalScreenProvider.ServiceOptions()),
            new NoOpKeyStore(),
            NullLogger<LocalScreenProvider>.Instance,
            screens)
        {
            AskTimeout = AnsweredAsk,
            QuitGrace = Grace,
            Kill = process =>
            {
                killsStartedAt.Add(clock.Elapsed);
                process.Kill(entireProcessTree: true);
            },
        };
        var pids = new List<int>();
        for (var i = 1; i <= 3; i++)
        {
            var screen = StartLongLivedProcess();
            pids.Add(screen.Id);
            provider.Track($"Screen {i}", screen);
        }

        clock.Restart();
        provider.CloseSpawnedScreens();

        foreach (var pid in pids) AssertGone(pid);
        Assert.Equal(3, killsStartedAt.Count);
        // Every wait happens before the first kill: one shared grace puts it at about one grace,
        // screens waiting one after another at three.
        Assert.InRange(killsStartedAt[0], Grace * 0.9, Grace * 2);
    }

    // --- a screen an earlier KHost started: that host went without closing it (a crash, a force quit),
    //     so it kept its key, reconnected here and played, and must close with this host too.

    [Fact]
    public void Given_AScreenAnEarlierKHostStarted_When_ScreensAreClosed_Then_ItIsAskedToCloseItsWindow()
    {
        // Given
        var screens = Substitute.For<IScreenServer>();
        screens.GetConnectedScreensAsync().Returns(_ => Connected("Screen 1"));
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(true);
        var provider = AskingProvider(screens, []);

        // When
        provider.CloseSpawnedScreens();

        // Then
        screens.Received(1).SendCommandAsync("Screen 1", Arg.Any<CloseWindowCommand>());
    }

    [Fact]
    public async Task Given_AScreenAnEarlierKHostStarted_When_ScreensAreClosed_Then_ItsKeyIsRevoked()
    {
        // Given
        var keys = new RecordingKeyStore();
        await keys.ProvisionAsync("Screen 1");
        var screens = Substitute.For<IScreenServer>();
        screens.GetConnectedScreensAsync().Returns(_ => Connected("Screen 1"));
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(false);
        var provider = new LocalScreenProvider(
            Options.Create(new LocalScreenProvider.ServiceOptions()), keys, NullLogger<LocalScreenProvider>.Instance, screens)
        { AskTimeout = Ask, QuitGrace = Grace };

        // When
        provider.CloseSpawnedScreens();

        // Then
        Assert.False(keys.Holds("Screen 1"));
    }

    [Fact]
    public void Given_AScreenThisProviderStarted_When_ScreensAreClosed_Then_ItIsAskedOnce()
    {
        // Given
        var screens = Substitute.For<IScreenServer>();
        screens.GetConnectedScreensAsync().Returns(_ => Connected("Screen 1"));
        screens.SendCommandAsync(Arg.Any<string>(), Arg.Any<IScreenCommand>()).Returns(true);
        var provider = AskingProvider(screens, [], AnsweredAsk);
        provider.Track("Screen 1", StartLongLivedProcess());

        // When
        provider.CloseSpawnedScreens();

        // Then
        screens.Received(1).SendCommandAsync("Screen 1", Arg.Any<CloseWindowCommand>());
    }

    [Fact]
    public void Given_AConnectionListThatNeverFinishes_When_ScreensAreClosed_Then_TheHostIsNotHeld()
    {
        // Given
        var screens = Substitute.For<IScreenServer>();
        screens.GetConnectedScreensAsync().Returns(_ => Never());
        var provider = AskingProvider(screens, []);

        // When
        var clock = Stopwatch.StartNew();
        provider.CloseSpawnedScreens();
        clock.Stop();

        // Then
        Assert.True(clock.Elapsed < Ask + TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task Given_AnAdoptedScreenConnected_When_TheSameScreenIsRelaunched_Then_ItIsNotAskedToClose()
    {
        // Given
        using var exe = new FakeScreenExe();
        var screens = Substitute.For<IScreenServer>();
        screens.GetConnectedScreensAsync().Returns(_ => Connected("Screen 2"));
        using var provider = new LocalScreenProvider(
            Options.Create(new LocalScreenProvider.ServiceOptions { ExePath = exe.Path }), new NoOpKeyStore(),
            NullLogger<LocalScreenProvider>.Instance, screens)
        { AskTimeout = Ask, QuitGrace = Grace };
        await provider.LaunchAsync("Screen 1");

        // When
        await provider.LaunchAsync("Screen 1");

        // Then
        await screens.DidNotReceive().SendCommandAsync("Screen 2", Arg.Any<IScreenCommand>());
    }

#pragma warning disable CS1998 // async iterators with nothing to await
    private static async IAsyncEnumerable<IScreenConnection> Connected(params string[] ids)
    {
        foreach (var id in ids)
        {
            var connection = Substitute.For<IScreenConnection>();
            connection.ScreenId.Returns(id);
            yield return connection;
        }
    }
#pragma warning restore CS1998

    private static async IAsyncEnumerable<IScreenConnection> Never()
    {
        await Task.Delay(Timeout.Infinite);
        yield break;
    }

    [Fact]
    public void CloseSpawnedScreens_ForgetsTheScreensItClosed()
    {
        var provider = Provider();
        var screen = StartLongLivedProcess();
        provider.Track("Screen 1", screen);

        provider.CloseSpawnedScreens();

        Assert.False(provider.IsTracking("Screen 1"));
    }

    [Fact]
    public void CloseSpawnedScreens_IsSafeToRunTwice()
    {
        var provider = Provider();
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        provider.CloseSpawnedScreens();
        provider.CloseSpawnedScreens();

        AssertGone(pid);
    }

    [Fact]
    public void CloseSpawnedScreens_KillsEveryScreen_EvenWhenOneHasAlreadyGone()
    {
        var provider = Provider();
        var alreadyGone = StartLongLivedProcess();
        var stillRunning = StartLongLivedProcess();
        var pid = stillRunning.Id;
        provider.Track("Screen 1", alreadyGone);
        provider.Track("Screen 2", stillRunning);

        alreadyGone.Kill();
        alreadyGone.WaitForExit(5000);

        provider.CloseSpawnedScreens();

        AssertGone(pid);
    }

    [Fact]
    public void Dispose_ClosesSpawnedScreens()
    {
        var provider = Provider();
        var screen = StartLongLivedProcess();
        var pid = screen.Id;
        provider.Track("Screen 1", screen);

        provider.Dispose();

        AssertGone(pid);
    }

    [Fact]
    public void CloseSpawnedScreens_DoesNothing_WhenNoScreenWasStarted()
    {
        var provider = Provider();

        provider.CloseSpawnedScreens();

        Assert.False(provider.IsTracking("Screen 1"));
    }

    [Fact]
    public async Task LaunchAsync_WhileTheSameScreenIsStillRunning_ClosesTheEarlierOne()
    {
        using var screens = new FakeScreenExe();
        using var provider = Provider(screens.Path);

        await provider.LaunchAsync("Screen 1");
        var first = provider.TrackedProcessId("Screen 1")!.Value;

        await provider.LaunchAsync("Screen 1");

        AssertGone(first);
        Assert.NotEqual(first, provider.TrackedProcessId("Screen 1"));
    }

    [Fact]
    public async Task CloseSpawnedScreens_AfterARelaunch_LeavesNoScreenRunning()
    {
        using var screens = new FakeScreenExe();
        using var provider = Provider(screens.Path);

        await provider.LaunchAsync("Screen 1");
        var first = provider.TrackedProcessId("Screen 1")!.Value;
        await provider.LaunchAsync("Screen 1");
        var second = provider.TrackedProcessId("Screen 1")!.Value;

        provider.CloseSpawnedScreens();

        AssertGone(first);
        AssertGone(second);
    }

    [Fact]
    public async Task AReplacedScreenExiting_LeavesItsSuccessorTracked()
    {
        using var screens = new FakeScreenExe();
        using var provider = Provider(screens.Path);

        await provider.LaunchAsync("Screen 1");
        var first = provider.TrackedProcessId("Screen 1")!.Value;
        await provider.LaunchAsync("Screen 1");
        var second = provider.TrackedProcessId("Screen 1")!.Value;

        // Kill the first from outside too, then give its Exited handler time to run.
        TryKill(first);
        AssertGone(first);
        await Task.Delay(500);

        Assert.Equal(second, provider.TrackedProcessId("Screen 1"));
    }

    [Fact]
    public async Task AScreenThatExitsOnItsOwn_HasItsKeyRevoked()
    {
        using var screens = new FakeScreenExe();
        var keys = new RecordingKeyStore();
        using var provider = Provider(screens.Path, keys);

        await provider.LaunchAsync("Screen 1");
        TryKill(provider.TrackedProcessId("Screen 1")!.Value);

        for (var i = 0; i < 200 && provider.IsTracking("Screen 1"); i++) await Task.Delay(25);

        Assert.False(provider.IsTracking("Screen 1"));
        Assert.False(keys.Holds("Screen 1"));
    }

    [Fact]
    public async Task AScreenClosedForARelaunch_LeavesItsSuccessorsKeyInPlace()
    {
        using var screens = new FakeScreenExe();
        var keys = new RecordingKeyStore();
        using var provider = Provider(screens.Path, keys);

        await provider.LaunchAsync("Screen 1");
        var first = provider.TrackedProcessId("Screen 1")!.Value;
        await provider.LaunchAsync("Screen 1");

        AssertGone(first);
        await Task.Delay(500);

        Assert.True(keys.Holds("Screen 1"));
    }

    private static void TryKill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Already gone.
        }
    }

    // The provider disposes the Process handle once it has killed it, so the original object can no
    // longer answer HasExited. Ask the OS about the pid instead.
    private static void AssertGone(int pid)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var found = Process.GetProcessById(pid);
                if (found.HasExited)
                    return;
            }
            catch (ArgumentException)
            {
                return;
            }

            Thread.Sleep(50);
        }

        Assert.Fail($"Process {pid} was still running.");
    }

    private static LocalScreenProvider Provider(string? exePath = null, KHost.IPC.SignalR.Contracts.IScreenKeyStore? keys = null)
        => new(
            Options.Create(new LocalScreenProvider.ServiceOptions { ExePath = exePath }),
            keys ?? new NoOpKeyStore(),
            NullLogger<LocalScreenProvider>.Instance);

    // Short bounds keep these quick; the shipped ones are 1 s and 3 s.
    private static readonly TimeSpan Ask = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(800);
    // A send that answers still runs on the thread pool, which a full test run can starve past Ask;
    // the tests about what follows an answer give it this long, so a late thread can't turn it into a miss.
    private static readonly TimeSpan AnsweredAsk = TimeSpan.FromSeconds(10);

    private static LocalScreenProvider AskingProvider(IScreenServer screens, List<int> killed, TimeSpan? ask = null)
        => new(
            Options.Create(new LocalScreenProvider.ServiceOptions()),
            new NoOpKeyStore(),
            NullLogger<LocalScreenProvider>.Instance,
            screens)
        {
            AskTimeout = ask ?? Ask,
            QuitGrace = Grace,
            Kill = process => { killed.Add(process.Id); process.Kill(entireProcessTree: true); },
        };

    /// <summary>Remembers which screens hold a key: provisioned and not yet revoked.</summary>
    private sealed class RecordingKeyStore : KHost.IPC.SignalR.Contracts.IScreenKeyStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _held = new();

        public bool Holds(string screenId) => _held.ContainsKey(screenId);
        public Task<string> ProvisionAsync(string screenId, CancellationToken cancellationToken = default)
        {
            _held[screenId] = 0;
            return Task.FromResult($"/keys/{screenId}.key");
        }
        public byte[]? GetKey(string screenId) => null;
        public void Revoke(string screenId) => _held.TryRemove(screenId, out _);
    }

    /// <summary>A stand-in screen executable that stays up until killed, in a temp folder of its
    /// own. Disposing kills anything a test left running.</summary>
    private sealed class FakeScreenExe : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"khost-fake-screen-{Guid.NewGuid():n}");

        public FakeScreenExe()
        {
            Directory.CreateDirectory(_directory);
            if (OperatingSystem.IsWindows())
            {
                Path = System.IO.Path.Combine(_directory, "screen.cmd");
                File.WriteAllText(Path, "@ping -n 61 127.0.0.1 >nul\r\n");
            }
            else
            {
                Path = System.IO.Path.Combine(_directory, "screen.sh");
                File.WriteAllText(Path, $"#!/bin/sh\necho $$ >> '{PidsFile}'\nexec /bin/sleep 60\n");
                File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        public string Path { get; }

        private string PidsFile => System.IO.Path.Combine(_directory, "pids");

        public void Dispose()
        {
            // Whatever a failing test left behind must not outlive the run.
            if (File.Exists(PidsFile))
            {
                foreach (var line in File.ReadAllLines(PidsFile))
                {
                    if (int.TryParse(line, out var pid))
                        TryKill(pid);
                }
            }

            try { Directory.Delete(_directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // These tests exercise process lifecycle, not keys; a store that does nothing keeps them focused.
    private sealed class NoOpKeyStore : KHost.IPC.SignalR.Contracts.IScreenKeyStore
    {
        public Task<string> ProvisionAsync(string screenId, CancellationToken cancellationToken = default)
            => Task.FromResult($"/keys/{screenId}.key");
        public byte[]? GetKey(string screenId) => null;
        public void Revoke(string screenId) { }
    }

    // A stand-in for a screen: any child process that stays up until it is killed. The command
    // differs per OS so this runs everywhere rather than being skipped off Unix.
    private static Process StartLongLivedProcess()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c ping -n 61 127.0.0.1 >nul")
            : new ProcessStartInfo("/bin/sleep", "60");

        info.UseShellExecute = false;
        info.CreateNoWindow = true;

        return Process.Start(info) ?? throw new InvalidOperationException("Could not start the stand-in process.");
    }
}
