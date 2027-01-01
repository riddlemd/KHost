using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

public class BriefFileHoldsTests
{
    private readonly List<TimeSpan> _waits = [];

    private void Wait(TimeSpan delay) => _waits.Add(delay);

    private Task WaitAsync(TimeSpan delay)
    {
        _waits.Add(delay);
        return Task.CompletedTask;
    }

    private static Action FailingTimes(int failures, Func<Exception> refusal, Action? then = null)
    {
        var left = failures;
        return () =>
        {
            if (left-- > 0) throw refusal();
            then?.Invoke();
        };
    }

    [Fact]
    public void AnOperationThatWorks_RunsOnce_AndNeverWaits()
    {
        var runs = 0;

        BriefFileHolds.Retry(() => runs++, Wait);

        Assert.Equal(1, runs);
        Assert.Empty(_waits);
    }

    [Fact]
    public void ASharingViolation_IsTriedAgain_UntilItClears()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var done = false;

        BriefFileHolds.Retry(FailingTimes(3, () => new IOException("in use"), () => done = true), Wait);

        Assert.True(done);
        Assert.Equal([BriefFileHolds.FirstWait, BriefFileHolds.FirstWait * 2, BriefFileHolds.FirstWait * 3], _waits);
    }

    /// <summary>What Windows reports when a held file is the target of a replace.</summary>
    [Fact]
    public void AccessDenied_IsTriedAgain_UntilItClears()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var done = false;

        BriefFileHolds.Retry(FailingTimes(2, () => new UnauthorizedAccessException("denied"), () => done = true), Wait);

        Assert.True(done);
        Assert.Equal(2, _waits.Count);
    }

    [Fact]
    public void AHoldThatNeverClears_IsThrownAfterTheLastTry()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var runs = 0;

        var thrown = Assert.Throws<IOException>(() => BriefFileHolds.Retry(() =>
        {
            runs++;
            throw new IOException("still in use");
        }, Wait));

        Assert.Equal("still in use", thrown.Message);
        Assert.Equal(BriefFileHolds.Attempts, runs);
        Assert.Equal(BriefFileHolds.Attempts - 1, _waits.Count);
    }

    [Fact]
    public void AMissingFile_IsThrownAtOnce()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var runs = 0;

        Assert.Throws<FileNotFoundException>(() => BriefFileHolds.Retry(() =>
        {
            runs++;
            throw new FileNotFoundException("gone");
        }, Wait));

        Assert.Equal(1, runs);
        Assert.Empty(_waits);
    }

    [Fact]
    public void AMissingFolder_IsThrownAtOnce()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        Assert.Throws<DirectoryNotFoundException>(() =>
            BriefFileHolds.Retry(() => throw new DirectoryNotFoundException("gone"), Wait));

        Assert.Empty(_waits);
    }

    /// <summary>No wait makes room on a disk.</summary>
    [Theory]
    [InlineData(unchecked((int)0x80070070))] // ERROR_DISK_FULL
    [InlineData(unchecked((int)0x80070027))] // ERROR_HANDLE_DISK_FULL
    public void AFullDisk_IsThrownAtOnce(int hresult)
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var runs = 0;

        Assert.Throws<IOException>(() => BriefFileHolds.Retry(() =>
        {
            runs++;
            throw new IOException("There is not enough space on the disk.", hresult);
        }, Wait));

        Assert.Equal(1, runs);
        Assert.Empty(_waits);
    }

    [Fact]
    public void AnythingElse_IsThrownAtOnce()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        Assert.Throws<InvalidOperationException>(() =>
            BriefFileHolds.Retry(() => throw new InvalidOperationException(), Wait));

        Assert.Empty(_waits);
    }

    [Fact]
    public async Task RetryAsync_TriesAgainOverAHold_ThenThrowsAMissingFileAtOnce()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var done = false;
        await BriefFileHolds.RetryAsync(FailingTimes(2, () => new IOException("in use"), () => done = true), WaitAsync);

        Assert.True(done);
        Assert.Equal(2, _waits.Count);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            BriefFileHolds.RetryAsync(() => throw new FileNotFoundException(), WaitAsync));
        Assert.Equal(2, _waits.Count);
    }

    [Fact]
    public async Task RetryAsync_AnAsyncOperation_IsTriedAgainOverAHold_AndHandsBackItsAnswer()
    {
        BriefFileHolds.AsOnWindows.Value = true;

        var left = 2;
        var answer = await BriefFileHolds.RetryAsync(async () =>
        {
            await Task.Yield();
            if (left-- > 0) throw new IOException("in use");
            return "read";
        }, WaitAsync);

        Assert.Equal("read", answer);
        Assert.Equal([BriefFileHolds.FirstWait, BriefFileHolds.FirstWait * 2], _waits);
    }

    /// <summary>The rule off Windows, checked wherever the tests run.</summary>
    [Fact]
    public async Task JudgedAsOffWindows_ARefusal_IsThrownAtOnce()
    {
        BriefFileHolds.AsOnWindows.Value = false;

        Assert.Throws<IOException>(() => BriefFileHolds.Retry(() => throw new IOException("in use"), Wait));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            BriefFileHolds.RetryAsync(() => throw new UnauthorizedAccessException("denied"), WaitAsync));

        Assert.Empty(_waits);
    }

    /// <summary>macOS and Linux let a held file be renamed or unlinked, so a refusal there is no
    /// hold, and waiting would only stall the caller (a click on the console, for one).</summary>
    [Fact]
    public void OffWindows_ARefusal_IsThrownAtOnce()
    {
        if (OperatingSystem.IsWindows()) return; // There a refusal may be a hold.

        var runs = 0;

        Assert.Throws<IOException>(() => BriefFileHolds.Retry(() =>
        {
            runs++;
            throw new IOException("Permission denied");
        }, Wait));
        Assert.Throws<UnauthorizedAccessException>(() => BriefFileHolds.Retry(() =>
        {
            runs++;
            throw new UnauthorizedAccessException("Access denied");
        }, Wait));

        Assert.Equal(2, runs);
        Assert.Empty(_waits);
    }

    /// <summary>A real held file on Windows: a replace over it is refused while it is open, and the
    /// retry lands once the holder lets go.</summary>
    [Fact]
    public async Task OnWindows_AReplaceOverAHeldFile_LandsOnceItIsReleased()
    {
        if (!OperatingSystem.IsWindows()) return; // Elsewhere a held file can be replaced at once.

        var folder = Directory.CreateTempSubdirectory("khost-brief-holds-").FullName;
        try
        {
            var target = Path.Combine(folder, "settings.json");
            var temporary = target + ".tmp";
            await File.WriteAllTextAsync(target, "old");
            await File.WriteAllTextAsync(temporary, "new");

            var holder = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            var tries = 0;

            BriefFileHolds.Retry(() =>
            {
                tries++;
                File.Move(temporary, target, overwrite: true);
            }, _ =>
            {
                // The holder lets go while the retry waits, as a virus scan does.
                holder.Dispose();
            });

            Assert.True(tries > 1);
            Assert.Equal("new", await File.ReadAllTextAsync(target));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
