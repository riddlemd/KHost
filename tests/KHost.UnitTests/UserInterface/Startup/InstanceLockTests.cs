using KHost.UserInterface.Startup;

namespace KHost.UnitTests.UserInterface.Startup;

public sealed class InstanceLockTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "khost-instancelock-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void TryAcquire_InAnUnlockedFolder_HoldsTheLock()
    {
        using var held = InstanceLock.TryAcquire(_root, out var refusal);

        Assert.NotNull(held);
        Assert.Null(refusal);
    }

    [Fact]
    public void TryAcquire_WhileAnotherLaunchHoldsIt_RefusesAsAlreadyRunning()
    {
        using var first = InstanceLock.TryAcquire(_root, out _);

        using var second = InstanceLock.TryAcquire(_root, out var refusal);

        Assert.Null(second);
        Assert.Equal(InstanceLock.AlreadyRunningMessage, refusal);
    }

    /// <summary>A lock file this account cannot open (here a folder in its place) stops the launch
    /// with a reason naming it, not an unhandled exception.</summary>
    [Fact]
    public void TryAcquire_ALockFileItCannotOpen_RefusesNamingTheFile()
    {
        var lockPath = Directory.CreateDirectory(Path.Combine(_root, ".instance.lock")).FullName;

        using var held = InstanceLock.TryAcquire(_root, out var refusal);

        Assert.Null(held);
        Assert.NotNull(refusal);
        Assert.Contains(lockPath, refusal);
    }
}
