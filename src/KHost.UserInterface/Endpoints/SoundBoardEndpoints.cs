using KHost.Abstractions.Models;
using KHost.Abstractions.Services;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves a sound board pad's clip to the console, which plays it on this computer.</summary>
/// <remarks>Audio rows of the library only: the path comes from the library, never the request.</remarks>
public static class SoundBoardEndpoints
{
    public const string RoutePrefix = "/sound-board/";

    public static string PathFor(Guid mediaId) => $"{RoutePrefix}{mediaId}";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = "audio/mpeg",
        [".m4a"] = "audio/mp4",
        [".aac"] = "audio/aac",
        [".flac"] = "audio/flac",
        [".wav"] = "audio/wav",
        [".ogg"] = "audio/ogg",
        [".opus"] = "audio/ogg",
        [".wma"] = "audio/x-ms-wma",
    };

    public static string ContentTypeFor(string filePath)
        => ContentTypes.GetValueOrDefault(Path.GetExtension(filePath)) ?? "application/octet-stream";

    public static IEndpointConventionBuilder MapSoundBoard(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(RoutePrefix + "{mediaId:guid}", async (Guid mediaId, IMediaService media) =>
        {
            var row = await media.ReadAsync(mediaId);

            if (row is null || row.Type != MediaType.Audio || !File.Exists(row.FilePath))
                return Results.NotFound();

            return Results.File(row.FilePath, ContentTypeFor(row.FilePath), enableRangeProcessing: true);
        });
}
