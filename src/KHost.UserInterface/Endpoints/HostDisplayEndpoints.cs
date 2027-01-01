using System.Text;
using KHost.Domain.Services;
using KHost.LocalScreen;
using KHost.UserInterface.Services.HostDisplay;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace KHost.UserInterface.Endpoints;

/// <summary>The host display in Now Playing: the screen's own page built with
/// <see cref="ScreenPageOptions.HostDisplay"/>, and the feed it follows the room's screen by.</summary>
/// <remarks>Both are loaded by the host's full address (the console frames the page as it frames Edit
/// Venue's preview), and the feed only by the page itself: same origin, no CORS header, so no other
/// site can read what is playing.</remarks>
public static class HostDisplayEndpoints
{
    /// <summary>Where the page is served.</summary>
    public const string Path = "/host-display";

    /// <summary>Where the page reads the room's messages from (host-display.js <c>HOST_DISPLAY_FEED_PATH</c>).</summary>
    public const string FeedPath = "/host-display/feed";

    /// <summary>A comment line so often, or a proxy or the browser may take a quiet song for a dead feed.</summary>
    internal static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    // Built once per run: the page is the screen app's embedded files, which never change while it runs.
    private static readonly Lazy<string> Page = new(() => ScreenPage.Build(ScreenPageOptions.HostDisplay));

    /// <summary>The page's address for the console's iframe: the host's own web address, as Edit Venue's
    /// preview uses. Relative only when the address is not known (tests).</summary>
    public static string SourceFor(IServiceProvider services)
        => services.GetService<IOptionsMonitor<HlsMediaStreamService.ServiceOptions>>()?.CurrentValue.BaseAddress is { Length: > 0 } address
            ? $"{address.TrimEnd('/')}{Path}"
            : Path;

    public static IEndpointConventionBuilder MapHostDisplay(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(Path, (HttpResponse response) =>
        {
            response.Headers.CacheControl = "no-store";
            return Results.Content(Page.Value, "text/html; charset=utf-8");
        });

    public static IEndpointConventionBuilder MapHostDisplayFeed(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet(FeedPath, StreamAsync);

    /// <summary>Whether a request's <c>Sec-Fetch-Site</c> lets it read the feed: the page's own
    /// EventSource (<c>same-origin</c>), or a tool that sends none.</summary>
    internal static bool MayRead(string? secFetchSite)
        => string.IsNullOrEmpty(secFetchSite) || secFetchSite == "same-origin";

    /// <summary>Streams the feed as server-sent events until the page goes or KHost closes.</summary>
    internal static async Task StreamAsync(HttpContext context, HostDisplayFeed feed, IHostApplicationLifetime lifetime)
    {
        if (!MayRead(context.Request.Headers["Sec-Fetch-Site"]))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-store";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using var ending = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var cancel = ending.Token;

        using var subscription = feed.Subscribe();
        var messages = subscription.Messages;

        try
        {
            await context.Response.WriteAsync(": host display\n\n", cancel);
            await context.Response.Body.FlushAsync(cancel);

            while (!cancel.IsCancellationRequested)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                quiet.CancelAfter(KeepAlive);

                bool more;
                try
                {
                    more = await messages.WaitToReadAsync(quiet.Token);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    await context.Response.WriteAsync(": still here\n\n", cancel);
                    await context.Response.Body.FlushAsync(cancel);
                    continue;
                }

                if (!more) break;

                var batch = new StringBuilder();
                while (messages.TryRead(out var message))
                    batch.Append("data: ").Append(message).Append("\n\n");

                await context.Response.WriteAsync(batch.ToString(), cancel);
                await context.Response.Body.FlushAsync(cancel);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The page went, or KHost is closing: nothing to say to either.
        }
    }
}
