using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.UnitTests.UserInterface;

/// <summary>Stubs for the batched media read the queue panels make.</summary>
internal static class MediaServiceStubs
{
    /// <summary>Answers <see cref="IMediaService.ReadManyAsync"/> with <paramref name="row"/> for each
    /// id asked for, leaving out a null as the host does. Read per call, so a fixture may swap rows.</summary>
    public static void ReadsMany(this IMediaService media, Func<Guid, Media?> row)
        => media.ReadManyAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(call => (IReadOnlyList<Media>)[.. call.Arg<IEnumerable<Guid>>().Select(row).OfType<Media>()]);
}
