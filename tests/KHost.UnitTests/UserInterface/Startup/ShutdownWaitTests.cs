using KHost.UserInterface.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.UserInterface.Startup;

public class ShutdownWaitTests
{
    // An open browser connection held the web server's stop for the host's whole default 30 seconds,
    // and the instance lock with it, so a quick restart was refused as already running.
    [Fact]
    public void LimitShutdownWait_BoundsAGracefulExitWellUnderTheDefault()
    {
        var services = new ServiceCollection();

        services.LimitShutdownWait();

        var timeout = services.BuildServiceProvider().GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout;
        Assert.Equal(HostConfigurationExtensions.ShutdownTimeout, timeout);
        Assert.True(timeout < new HostOptions().ShutdownTimeout);
    }
}
