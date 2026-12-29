using KHost.Domain.Services;
using KHost.UserInterface.Services.WhatsNew;
using Microsoft.Extensions.Options;

namespace KHost.UserInterface.Endpoints;

/// <summary>Serves the page a YouTube video in "What's new" plays inside.</summary>
/// <remarks>YouTube refuses an embed whose page doesn't say which site it's on ("Error 153"), and the
/// console window's app:// page sends no Referer. A page from the host's own web address does, so the
/// console frames this page and this page frames YouTube's privacy-enhanced player.</remarks>
public static class WhatsNewEndpoints
{
    public const string YouTubeRoute = "/whats-new/youtube/{videoId}";

    public static string YouTubePath(string videoId) => $"/whats-new/youtube/{videoId}";

    /// <summary>The page's address for the console's iframe: the host's own web address, as Edit
    /// Venue's preview uses (<see cref="KHost.UserInterface.Components.Dialogs.ScreenPreviewFrame"/>).
    /// Relative only when the address isn't known (tests).</summary>
    public static string YouTubeSourceFor(IServiceProvider services, string videoId)
        => services.GetService<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>()?.CurrentValue.BaseAddress is { Length: > 0 } address
            ? $"{address.TrimEnd('/')}{YouTubePath(videoId)}"
            : YouTubePath(videoId);

    public static IEndpointConventionBuilder MapWhatsNew(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(YouTubeRoute, (string videoId, HttpResponse response) =>
        {
            // The id goes into the page: anything but YouTube's own shape is refused.
            if (!ReleaseNotesReader.IsYouTubeId(videoId)) return Results.NotFound();

            // YouTube reads the site from the Referer; the browser's default policy already sends the
            // origin, said here so it holds whatever the defaults become.
            response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            return Results.Content(YouTubePage(videoId), "text/html; charset=utf-8");
        });

    /// <summary>A page that is YouTube's player and nothing else. Muted to start, like a dragged-in
    /// video: a clip never plays into the room's speakers by surprise.</summary>
    internal static string YouTubePage(string videoId) => $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="referrer" content="strict-origin-when-cross-origin">
        <title>KHost: What's new video</title>
        <style>html,body{margin:0;height:100%;background:#000;overflow:hidden}iframe{display:block;border:0;width:100%;height:100%}</style>
        </head>
        <body>
        <iframe src="https://www.youtube-nocookie.com/embed/{{videoId}}?rel=0&amp;mute=1&amp;playsinline=1"
                title="YouTube video" allow="autoplay; encrypted-media; picture-in-picture; fullscreen"
                allowfullscreen referrerpolicy="strict-origin-when-cross-origin"></iframe>
        </body>
        </html>
        """;
}
