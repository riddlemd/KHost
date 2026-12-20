using System.Runtime.CompilerServices;
using KHost.Abstractions.Services;
using KHost.Domain;
using KHost.Domain.Services;
using KHost.Domain.Services.Playback;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.Domain.Services.Playback;

/// <summary>The console names the ad on air and sets a song's volume through host-only views of
/// playback. Each must be the playback singleton itself: a second instance would answer "Ad
/// playing" with no name and move a volume nothing is playing at.</summary>
public class PlaybackRegistrationTests
{
    [Theory]
    [InlineData(typeof(ICurrentAd))]
    [InlineData(typeof(ISongVolumeControl))]
    public void AddDomain_AHostOnlyViewOfPlayback_IsThePlaybackSingleton(Type view)
    {
        var services = new ServiceCollection().AddDomain();

        var playbackDescriptor = Assert.Single(services, d => d.ServiceType == typeof(IPlaybackService));
        Assert.Equal(ServiceLifetime.Singleton, playbackDescriptor.Lifetime);
        Assert.Equal(typeof(PlaybackService), playbackDescriptor.ImplementationType);

        var descriptor = Assert.Single(services, d => d.ServiceType == view);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        Assert.NotNull(descriptor.ImplementationFactory);

        // The factory only hands back what the container holds for IPlaybackService; an instance
        // that never ran its constructor is enough to tell whether it is that one.
        var playback = (PlaybackService)RuntimeHelpers.GetUninitializedObject(typeof(PlaybackService));
        var provider = Substitute.For<IServiceProvider>();
        provider.GetService(typeof(IPlaybackService)).Returns(playback);

        Assert.Same(playback, descriptor.ImplementationFactory(provider));
    }
}
