using System.Net;
using System.Text;
using System.Text.Json;
using KHost.IPC.SignalR.Contracts;
using KHost.LocalScreen;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Services.HostDisplay;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.UnitTests.UserInterface.Endpoints;

/// <summary>The host display's page and the feed it reads: the screen page built for the host, and
/// the room's messages as server-sent events, to the page's own origin only.</summary>
public class HostDisplayEndpointsTests
{
    [Fact]
    public async Task ThePagePath_ServesTheScreenPageBuiltForTheHost()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        app.MapHostDisplay();
        var endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == HostDisplayEndpoints.Path);
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);

        Assert.StartsWith("text/html", context.Response.ContentType);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(ScreenPage.Build(ScreenPageOptions.HostDisplay), Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("same-origin", true)]
    [InlineData("same-site", false)]
    [InlineData("cross-site", false)]
    [InlineData("none", false)]
    public void MayRead_OnlyThePagesOwnOrigin(string? secFetchSite, bool allowed)
        => Assert.Equal(allowed, HostDisplayEndpoints.MayRead(secFetchSite));

    [Fact]
    public async Task TheFeed_StreamsTheRoomAsItIs_ThenEveryMessage()
    {
        var server = Substitute.For<IScreenServer>();
        server.GetConnectedScreensAsync().Returns(_ => AsyncEnumerable.Empty<IScreenConnection>());
        await using var host = await StartAsync(server);
        server.CommandSent += Raise.EventWith(server, new ScreenCommandSentEventArgs
        {
            ScreenId = "Screen 1",
            Command = new LoadMediaCommand { StreamUrl = "http://localhost:5251/media/s1/stream.m3u8" },
        });

        using var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Get, HostDisplayEndpoints.FeedPath);
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());

        Assert.Equal("host-display", await NextEventTypeAsync(reader));
        Assert.Equal("load", await NextEventTypeAsync(reader));

        server.CommandSent += Raise.EventWith(server, new ScreenCommandSentEventArgs { ScreenId = "Screen 1", Command = new PlayCommand() });

        Assert.Equal("play", await NextEventTypeAsync(reader));
    }

    [Fact]
    public async Task TheFeed_RefusesAnotherSite()
    {
        var server = Substitute.For<IScreenServer>();
        server.GetConnectedScreensAsync().Returns(_ => AsyncEnumerable.Empty<IScreenConnection>());
        await using var host = await StartAsync(server);

        using var client = new HttpClient { BaseAddress = host.Address };
        using var request = new HttpRequestMessage(HttpMethod.Get, HostDisplayEndpoints.FeedPath);
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private static async Task<string> NextEventTypeAsync(StreamReader reader)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var line = await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException("the feed ended");
            if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;

            using var message = JsonDocument.Parse(line["data: ".Length..]);
            return message.RootElement.GetProperty("type").GetString()!;
        }
    }

    private static async Task<RunningHost> StartAsync(IScreenServer server)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(server);
        builder.Services.AddSingleton(sp => new HostDisplayFeed(server, NullLogger<HostDisplayFeed>.Instance));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<HostDisplayFeed>());
        var app = builder.Build();
        app.MapHostDisplayFeed();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new RunningHost(app, new Uri(address));
    }

    private sealed record RunningHost(WebApplication App, Uri Address) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }
}
