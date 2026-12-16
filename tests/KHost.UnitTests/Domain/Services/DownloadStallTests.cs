using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

public class DownloadStallTests
{
    /// <summary>The host's own Cancel is a cancel, never reported as the link going silent.</summary>
    [Fact]
    public async Task ACallersCancelDuringASilentRead_StaysACancel()
    {
        using var cancel = new CancellationTokenSource();
        var body = await new GoesSilentHandler().ReadBodyAsync();
        var buffer = new byte[16];
        await DownloadStall.ReadAsync(body, buffer, "example.test", TimeSpan.FromSeconds(30), cancel.Token);

        var read = DownloadStall.ReadAsync(body, buffer, "example.test", TimeSpan.FromSeconds(30), cancel.Token).AsTask();
        await cancel.CancelAsync();

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsAssignableFrom<OperationCanceledException>(thrown);
    }

    [Fact]
    public async Task NothingArrivingWithinTheLimit_FailsWithAPlainLine()
    {
        var body = await new GoesSilentHandler().ReadBodyAsync();
        var buffer = new byte[16];
        await DownloadStall.ReadAsync(body, buffer, "example.test", TimeSpan.FromSeconds(30), CancellationToken.None);

        var thrown = await Assert.ThrowsAsync<TimeoutException>(() =>
            DownloadStall.ReadAsync(body, buffer, "example.test", TimeSpan.FromMilliseconds(100), CancellationToken.None)
                .AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.StartsWith("The download from example.test stopped sending data", thrown.Message, StringComparison.Ordinal);
    }
}
