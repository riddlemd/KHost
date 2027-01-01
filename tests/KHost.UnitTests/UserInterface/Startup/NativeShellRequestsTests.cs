using System.Net;
using System.Net.Http.Headers;
using KHost.Domain.Services.Displays.LocalScreen;
using KHost.Domain.Services.Visualizations;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace KHost.UnitTests.UserInterface.Startup;

public sealed class NativeShellRequestsTests
{
    private static readonly Dictionary<string, string> NoHeaders = [];

    [Theory]
    [InlineData("/media/image/9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d")]
    [InlineData("/media/session/song.m3u8")]
    [InlineData(VisualizerPresetService.RoutePrefix + "classic")]
    [InlineData(FfmpegSongLevelsService.RoutePrefix + "token")]
    [InlineData(VideoBackdropService.RoutePrefix + "token")]
    [InlineData("/plugins/88f42c92-f15a-443c-afa0-0983f05fdbb4/icon.png")]
    [InlineData("/css/themes/custom/mine.css")]
    [InlineData(SoundBoardEndpoints.RoutePrefix + "9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d")]
    [InlineData("/plugins/88f42c92-f15a-443c-afa0-0983f05fdbb4/sounds/cheer")]
    [InlineData("/plugins/88f42c92-f15a-443c-afa0-0983f05fdbb4/pages/offline/index.html")]
    [InlineData("/plugins/88f42c92-f15a-443c-afa0-0983f05fdbb4/pages/offline/api/songs")]
    [InlineData(PluginPageKitEndpoints.StylesheetRoute)]
    [InlineData(PluginPageKitEndpoints.ScriptRoute)]
    public void IsHostEndpoint_TheHostsOwnRoutes_IsTrue(string path)
        => Assert.True(NativeShellRequests.IsHostEndpoint(path));

    // The window answers a path it does not pass on with its own start page, so an endpoint left off
    // the list fails silently: a library clip on a Sound Board pad played nothing. Every endpoint in
    // Endpoints/ is therefore either passed on or named here with why the page never asks the window for it.
    [Fact]
    public void IsHostEndpoint_EveryEndpointTheConsolePageLoads_IsPassedOn()
    {
        // The preview frame is loaded by the host's full address in the window (see EditVenueScreenLayout),
        // and so is the host display in Now Playing, with the feed its page reads on its own origin.
        // So is "What's new"'s YouTube page, and it must be: through the window it would come from an
        // app:// page with no Referer, which YouTube refuses (WhatsNewEndpoints).
        string[] loadedByFullAddress = [ScreenPreviewEndpoints.Path, WhatsNewEndpoints.YouTubeRoute, HostDisplayEndpoints.Path, HostDisplayEndpoints.FeedPath];

        var app = new RoutesOnly();
        var maps = typeof(SoundBoardEndpoints).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(SoundBoardEndpoints).Namespace)
            .SelectMany(type => type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            .Where(method => method.GetParameters() is [{ ParameterType: var only }] && only == typeof(IEndpointRouteBuilder))
            .ToList();

        foreach (var map in maps) map.Invoke(null, [app]);

        var routes = app.DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText!)
            .ToList();

        Assert.True(maps.Count >= 10, $"Found only {maps.Count} endpoint maps; the search no longer matches Endpoints/.");
        Assert.Equal(maps.Count, routes.Count);
        Assert.DoesNotContain(routes, route => !loadedByFullAddress.Contains(route) && !NativeShellRequests.IsHostEndpoint(route));
    }

    // Only the routes are wanted, so whatever a handler takes beyond its route values counts as a service.
    private sealed class RoutesOnly : IEndpointRouteBuilder, IServiceProvider, IServiceProviderIsService
    {
        public IServiceProvider ServiceProvider => this;
        public ICollection<EndpointDataSource> DataSources { get; } = [];
        public IApplicationBuilder CreateApplicationBuilder() => throw new NotSupportedException();
        public object? GetService(Type serviceType) => serviceType == typeof(IServiceProviderIsService) ? this : null;
        public bool IsService(Type serviceType) => true;
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/settings")]
    [InlineData("/css/app.css")]
    [InlineData("/css/themes/outrun.css")]
    [InlineData("/js/shortcuts.js")]
    [InlineData("/_framework/blazor.webview.js")]
    [InlineData("/mediaplayer")]
    public void IsHostEndpoint_TheConsolesOwnFilesAndRoutes_IsFalse(string path)
        => Assert.False(NativeShellRequests.IsHostEndpoint(path));

    [Fact]
    public void ShellScript_Debug_FlagsTheNativeSurfaceAndKeepsTheTools()
    {
        var script = NativeShellRequests.ShellScript(lockDown: false);

        Assert.Contains("khSurface = 'native'", script);
        Assert.Contains("khDevtools = 'allow'", script);
        Assert.DoesNotContain("shell-lockdown.js", script);
    }

    [Fact]
    public void ShellScript_Release_BlocksTheToolsAndLocksTheWindowDown()
    {
        var script = NativeShellRequests.ShellScript(lockDown: true);

        Assert.Contains("khDevtools = 'block'", script);
        Assert.Contains("js/shell-lockdown.js", script);
    }

    [Fact]
    public async Task HandleAsync_TheShellScript_IsAnsweredWithoutTheHost()
    {
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("not for the host"));
        using var host = Host(handler);

        var response = await Handle("app://localhost" + NativeShellRequests.ShellScriptPath, host, lockDown: true);

        Assert.NotNull(response);
        Assert.StartsWith("text/javascript", response.ContentType);
        Assert.Equal(NativeShellRequests.ShellScript(lockDown: true), await new StreamReader(response.Body!).ReadToEndAsync());
    }

    [Fact]
    public async Task HandleAsync_AConsoleFile_IsLeftToTheStaticFiles()
    {
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("not for the host"));
        using var host = Host(handler);

        Assert.Null(await Handle("app://localhost/css/app.css?v=1", host));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task HandleAsync_AHostEndpoint_GoesToTheHostWithItsQueryAndHeaders()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } },
        });
        using var host = Host(handler);

        var response = await Handle(
            "app://localhost/media/image/9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d?size=64", host,
            headers: new Dictionary<string, string> { ["Accept"] = "image/*", ["Host"] = "localhost" });

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("http://127.0.0.1:5251/media/image/9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d?size=64", sent.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Get, sent.Method);
        Assert.Equal("image/*", sent.Headers.Accept.ToString());
        Assert.Null(sent.Headers.Host);
        Assert.NotNull(response);
        Assert.Equal(200, response.StatusCode);
        Assert.Equal("image/png", response.ContentType);
        Assert.Equal(3, response.Length);
        Assert.Equal(new byte[] { 1, 2, 3 }, ReadAll(response.Body!));
    }

    /// <summary>A song seeks by range: the host's slice and its headers must reach Chromium as they are.</summary>
    [Fact]
    public async Task HandleAsync_ARangeRequest_PassesTheRangeAndThePartialResponseThrough()
    {
        var handler = new RecordingHandler(_ =>
        {
            var reply = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent([7, 8]) };
            reply.Content.Headers.ContentRange = new ContentRangeHeaderValue(10, 11, 100);
            reply.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            reply.Headers.AcceptRanges.Add("bytes");
            return reply;
        });
        using var host = Host(handler);

        var response = await Handle(
            "app://localhost/media/session/song.mp4", host,
            headers: new Dictionary<string, string> { ["Range"] = "bytes=10-11" });

        Assert.Equal("bytes=10-11", Assert.Single(handler.Requests).Headers.Range!.ToString());
        Assert.NotNull(response);
        Assert.Equal(206, response.StatusCode);
        Assert.Equal("bytes 10-11/100", response.Headers["Content-Range"]);
        Assert.Equal("bytes", response.Headers["Accept-Ranges"]);
        Assert.False(response.Headers.ContainsKey("Content-Type"));
    }

    [Fact]
    public async Task HandleAsync_APostWithABody_SendsTheBody()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var host = Host(handler);

        var response = await Handle(
            "app://localhost/css/themes/custom/mine.css", host, method: "POST", body: [42],
            headers: new Dictionary<string, string> { ["Content-Type"] = "text/css" });

        Assert.Equal(HttpMethod.Post, Assert.Single(handler.Requests).Method);
        Assert.Equal(new byte[] { 42 }, handler.Bodies.Single());
        Assert.Equal("text/css", handler.Requests[0].Content!.Headers.ContentType!.ToString());
        Assert.Equal(204, response!.StatusCode);
    }

    // The window speaks to the host from this machine, which the host trusts (LanAccessPolicy), so a path
    // that climbs out of a passed-on prefix must never be sent on, and nothing may be sent to another host.
    [Theory]
    [InlineData("app://localhost/sound-board/../ipc/screen")]
    [InlineData("app://localhost/sound-board/%2e%2e/ipc/screen")]
    [InlineData("app://localhost/sound-board/%2E%2E/_blazor")]
    [InlineData("app://localhost/sound-board/.%2e/settings")]
    [InlineData("app://localhost/sound-board/..\\settings")]
    [InlineData("app://localhost/media/%2e%2e/settings")]
    [InlineData("app://localhost/plugins/%2e%2e/%2e%2e/settings")]
    [InlineData("app://localhost/css/themes/custom/../../../settings")]
    [InlineData("app://localhost//evil.example/sound-board/clip")]
    [InlineData("app://localhost/sound-boardx/clip")]
    public async Task HandleAsync_APathThatLeavesThePassedOnPrefixes_IsNotSentToTheHost(string url)
    {
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("not for the host"));
        using var host = Host(handler);

        Assert.Null(await Handle(url, host));
        Assert.Empty(handler.Requests);
    }

    // Escaped separators are not path steps to Uri, so these go on, but still under the prefix and to the host
    // alone: the host's own routing answers them (a clip id must be a GUID).
    [Theory]
    [InlineData("app://localhost/sound-board/..%2fsettings")]
    [InlineData("app://localhost/sound-board/%2e%2e%2fsettings")]
    [InlineData("app://localhost/sound-board/%5c..%5csettings")]
    [InlineData("app://localhost/sound-board/%252e%252e/settings")]
    [InlineData("app://evil.example/sound-board/clip")]
    [InlineData("app://localhost/sound-board/clip?next=//evil.example/")]
    public async Task HandleAsync_AnEscapedClimb_StaysUnderItsPrefixOnTheHost(string url)
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var host = Host(handler);

        await Handle(url, host);

        var sent = Assert.Single(handler.Requests).RequestUri!;
        Assert.Equal("127.0.0.1", sent.Host);
        Assert.Equal(5251, sent.Port);
        Assert.StartsWith(SoundBoardEndpoints.RoutePrefix, sent.AbsolutePath);
    }

    /// <summary>A page's API call from the window: the method, body and the page's token header go to the host
    /// as sent, and the host's answer comes back as it is.</summary>
    [Fact]
    public async Task HandleAsync_APluginPagesApiCall_GoesToTheHostWithItsTokenAndBody()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"count\":1}", System.Text.Encoding.UTF8, "application/json"),
        });
        using var host = Host(handler);

        var response = await Handle(
            "app://localhost/plugins/88f42c92-f15a-443c-afa0-0983f05fdbb4/pages/offline/api/count", host, method: "POST",
            body: "{\"by\":1}"u8.ToArray(),
            headers: new Dictionary<string, string> { ["X-KHost-Page-Token"] = "abc", ["Content-Type"] = "application/json", ["Sec-Fetch-Site"] = "same-origin" });

        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("abc", sent.Headers.GetValues("X-KHost-Page-Token").Single());
        Assert.Equal("same-origin", sent.Headers.GetValues("Sec-Fetch-Site").Single());
        Assert.Equal("{\"by\":1}"u8.ToArray(), handler.Bodies.Single());
        Assert.Equal(200, response!.StatusCode);
        Assert.StartsWith("application/json", response.ContentType);
    }

    [Fact]
    public async Task HandleAsync_TheHostsError_IsPassedOnRatherThanTheHostPage()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = "Not Found" });
        using var host = Host(handler);

        var response = await Handle("app://localhost/plugins/missing/icon.png", host);

        Assert.Equal(404, response!.StatusCode);
        Assert.Equal("Not Found", response.StatusText);
    }

    private static Task<Riftway.ProtocolResponse?> Handle(
        string url, HttpClient host, bool lockDown = false, string method = "GET", byte[]? body = null,
        Dictionary<string, string>? headers = null)
        => NativeShellRequests.HandleAsync(url, method, headers ?? NoHeaders, body, host, lockDown, CancellationToken.None);

    private static HttpClient Host(HttpMessageHandler handler)
        => new(handler) { BaseAddress = new Uri("http://127.0.0.1:5251/") };

    private static byte[] ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<byte[]> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (request.Content is not null) Bodies.Add(await request.Content.ReadAsByteArrayAsync(cancellationToken));
            return reply(request);
        }
    }
}
