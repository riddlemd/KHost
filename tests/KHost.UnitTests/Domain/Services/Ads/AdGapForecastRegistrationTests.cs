using KHost.Domain;
using KHost.Domain.Services.Ads;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.Domain.Services.Ads;

/// <summary>Playback asks the forecast and the ad service answers it, so the two must be handed the
/// same one: a forecast per consumer would leave playback asking one nobody answers.</summary>
public class AdGapForecastRegistrationTests
{
    [Fact]
    public void AddDomain_RegistersOneForecastForTheWholeHost()
    {
        var services = new ServiceCollection().AddDomain();

        var forecast = Assert.Single(services, d => d.ServiceType == typeof(AdGapForecast));
        Assert.Equal(ServiceLifetime.Singleton, forecast.Lifetime);
    }
}
