using System.Text;
using KHost.Domain.Services;
using KHost.UserInterface.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KHost.UnitTests.UserInterface.Endpoints;

/// <summary>The page a "What's new" YouTube video plays in: served from the host's own address, so
/// YouTube is told which site it's on.</summary>
public class WhatsNewEndpointsTests
{
    private static async Task<HttpContext> GetAsync(string videoId)
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        app.MapWhatsNew();
        var endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == WhatsNewEndpoints.YouTubeRoute);
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Request.RouteValues["videoId"] = videoId;
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);
        return context;
    }

    private static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    [Fact]
    public async Task AVideoId_ServesAPageFramingYouTubesPrivacyEnhancedPlayer()
    {
        var context = await GetAsync("aqz-KE-bpKQ");

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.StartsWith("text/html", context.Response.ContentType);
        Assert.Equal("strict-origin-when-cross-origin", context.Response.Headers["Referrer-Policy"]);
        var body = Body(context);
        Assert.Contains("https://www.youtube-nocookie.com/embed/aqz-KE-bpKQ?", body);
        // Muted to start, never playing by itself.
        Assert.Contains("mute=1", body);
        Assert.DoesNotContain("autoplay=1", body);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("aqz-KE-bpKQX")]
    [InlineData("aqz<script>1")]
    [InlineData("aqz\"KE-bpKQ")]
    public async Task AnythingButAYouTubeId_IsNotFound(string videoId)
    {
        var context = await GetAsync(videoId);

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        Assert.Equal("", Body(context));
    }

    [Fact]
    public void YouTubeSourceFor_IsOnTheHostsOwnAddress()
    {
        var services = new ServiceCollection();
        services.Configure<HlsMediaStreamService.ServiceOptions>(o => o.BaseAddress = "http://localhost:5251/");
        using var provider = services.BuildServiceProvider();

        Assert.Equal("http://localhost:5251/whats-new/youtube/aqz-KE-bpKQ", WhatsNewEndpoints.YouTubeSourceFor(provider, "aqz-KE-bpKQ"));
    }

    [Fact]
    public void YouTubeSourceFor_WithNoAddress_IsRelative()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();

        Assert.Equal("/whats-new/youtube/aqz-KE-bpKQ", WhatsNewEndpoints.YouTubeSourceFor(provider, "aqz-KE-bpKQ"));
    }
}
