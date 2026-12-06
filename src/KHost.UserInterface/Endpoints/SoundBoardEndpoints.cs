using KHost.Abstractions.Models;
using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves a sound board pad's clip to the console, which plays it on this computer.</summary>
/// <remarks>Audio rows of the library only: the path comes from the library, never the request.</remarks>
public static class SoundBoardEndpoints
{
    public const string RoutePrefix = "/sound-board/";

    public static string PathFor(Guid mediaId) => $"{RoutePrefix}{mediaId}";

    /// <summary>The type a library clip is served as: the sound packs' table (one list of what a pad plays),
    /// plus .wma, which the library imports as audio but no pack may ship.</summary>
    /// <remarks>Not added to <see cref="PluginSoundFile.ContentTypes"/>: that is also what a plugin may ship.</remarks>
    public static string ContentTypeFor(string filePath)
    {
        var extension = Path.GetExtension(filePath);

        return PluginSoundFile.ContentTypes.GetValueOrDefault(extension)
            ?? (string.Equals(extension, ".wma", StringComparison.OrdinalIgnoreCase) ? "audio/x-ms-wma" : "application/octet-stream");
    }

    public static IEndpointConventionBuilder MapSoundBoard(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(RoutePrefix + "{mediaId:guid}", async (Guid mediaId, IMediaService media) =>
        {
            var row = await media.ReadAsync(mediaId);

            if (row is null || row.Type != MediaType.Audio || !File.Exists(row.FilePath))
                return Results.NotFound();

            return Results.File(row.FilePath, ContentTypeFor(row.FilePath), enableRangeProcessing: true);
        });
}
