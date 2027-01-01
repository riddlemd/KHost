using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KHost.Abstractions.Models.Plugins;
using KHost.Domain.Services.Plugins;
using KHost.UserInterface.Endpoints;
using KHost.UserInterface.Http;
using KHost.UserInterface.Middleware;
using KHost.UserInterface.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KHost.UnitTests.UserInterface.Endpoints;

/// <summary>A plugin's pages over real HTTP: the sample plugin installed and loaded as a host would, a loopback
/// host with the real pipeline (<see cref="LanAccessPolicy"/> first) and the real routes. These are the first
/// localhost endpoints that change state, so most of what follows is what they refuse.</summary>
public sealed class PluginPageEndpointsTests : IDisposable
{
    private const string Id = SamplePagePlugin.Id;
    private const string Key = SamplePagePlugin.PageKey;
    private const string Entry = $"/plugins/{Id}/pages/{Key}/index.html";
    private const string Api = $"/plugins/{Id}/pages/{Key}/api/";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("khost-plugin-pages-");
    private readonly RecordedLogs _logs = new();
    private readonly IThemeService _themes = Substitute.For<IThemeService>();

    private string PluginsDirectory => Path.Combine(_root.FullName, "plugins");

    public PluginPageEndpointsTests()
    {
        _themes.CurrentTheme.Returns("inkwell");
        _themes.ReadVariablesAsync("inkwell").Returns(_ => new Dictionary<string, string> { ["--kh-primary"] = "#123456" });
    }

    public void Dispose()
    {
        // A loaded plugin's assembly stays locked until the process ends.
        try { _root.Delete(recursive: true); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    // ---- The page's files ----

    [Fact]
    public async Task TheEntry_IsServedWithAFreshTokenAndTheApiWrittenIntoItsHead()
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(Entry);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Matches("<head><meta name=\"khost-page-token\" content=\"[A-Za-z0-9_-]{43}\">", html);
        Assert.Contains($"<meta name=\"khost-page-api\" content=\"{Api}\">", html);
        Assert.Contains("Sample counter", html);
        Assert.NotEqual(TokenIn(html), TokenIn(await host.Client.GetStringAsync(Entry)));
    }

    /// <summary>The token is in the body: never cached, never framed by another site, never sniffed as
    /// something else, never named to another site in a Referer.</summary>
    [Fact]
    public async Task TheEntry_IsNotCachedFramedSniffedOrReferred()
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(Entry);

        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal("frame-ancestors 'self'", Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("same-origin", Header(response, "Referrer-Policy"));
    }

    [Theory]
    [InlineData("app.js", "text/javascript")]
    [InlineData("app.css", "text/css")]
    public async Task APageFile_IsServedAsItsType(string file, string type)
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync($"/plugins/{Id}/pages/{Key}/{file}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(type, response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal(File.ReadAllText(Path.Combine(SamplePagePlugin.SourceFolder, "web", file)), await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ThePagesFolder_RedirectsToItsEntry()
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync($"/plugins/{Id}/pages/{Key}/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(Entry, response.Headers.Location!.OriginalString);
    }

    /// <summary>The browser says where a request came from: another site, or another port of this machine
    /// (same-site), gets nothing; the page itself, the person typing the address, and a client that says
    /// nothing get the page.</summary>
    [Theory]
    [InlineData("cross-site", HttpStatusCode.Forbidden)]
    [InlineData("same-site", HttpStatusCode.Forbidden)]
    [InlineData("same-origin", HttpStatusCode.OK)]
    [InlineData("none", HttpStatusCode.OK)]
    [InlineData(null, HttpStatusCode.OK)]
    public async Task APageFile_FromAnotherSite_IsRefused(string? site, HttpStatusCode expected)
    {
        await using var host = await StartAsync();

        var response = await host.SendAsync(HttpMethod.Get, Entry, site: site);

        Assert.Equal(expected, response.StatusCode);
        if (expected != HttpStatusCode.OK)
            Assert.DoesNotContain("khost-page-token", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Sent as written, past HttpClient's own clean-up: Kestrel and the route decide what these name,
    /// and none may serve a file outside the page's folder.</summary>
    [Theory]
    [InlineData("../manifest.json")]
    [InlineData("../../manifest.json")]
    [InlineData("..%2fmanifest.json")]
    [InlineData("..%2Fmanifest.json")]
    [InlineData("%2e%2e/manifest.json")]
    [InlineData("%2e%2e%2fmanifest.json")]
    [InlineData(".%2e/KHost.SamplePagePlugin.dll")]
    [InlineData("..%5cmanifest.json")]
    [InlineData("%5c..%5cmanifest.json")]
    [InlineData("%252e%252e/manifest.json")]
    [InlineData("C:%5cWindows%5cwin.ini")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("/etc/passwd")]
    [InlineData("%2fetc%2fpasswd")]
    [InlineData("..%00/manifest.json")]
    [InlineData("index.html%00.json")]
    public async Task APathOutOfThePagesFolder_ServesNothing(string file)
    {
        await using var host = await StartAsync();

        var (status, body) = await host.RawGetAsync($"/plugins/{Id}/pages/{Key}/{file}");

        Assert.True(status is 400 or 404, $"{file} answered {status}");
        Assert.DoesNotContain("entryAssembly", body);
        Assert.DoesNotContain("[fonts]", body);
    }

    /// <summary>Inside the folder, only plain names of the served types: the rest of what an author left there
    /// stays put.</summary>
    [Theory]
    [InlineData("notes.txt")]
    [InlineData("data.json")]
    [InlineData(".secret.js")]
    [InlineData("sub/.hidden/app.js")]
    [InlineData("app.js.map")]
    [InlineData("tool.exe")]
    public async Task AFileOfAnotherTypeOrName_InThePagesFolder_IsNotServed(string file)
    {
        var folder = SamplePagePlugin.InstallInto(PluginsDirectory);
        var path = Path.Combine(folder, "web", file.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "not for the page");
        await using var host = await StartAsync(install: false);

        var response = await host.Client.GetAsync($"/plugins/{Id}/pages/{Key}/{file}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AFileLinkedFromOutsideThePagesFolder_IsNotServed()
    {
        var folder = SamplePagePlugin.InstallInto(PluginsDirectory);
        var outside = Path.Combine(_root.FullName, "outside.js");
        File.WriteAllText(outside, "secret()");
        await using var host = await StartAsync(install: false);

        // Linked after discovery, as a file swapped in under a running host would be.
        File.CreateSymbolicLink(Path.Combine(folder, "web", "linked.js"), outside);

        var response = await host.Client.GetAsync($"/plugins/{Id}/pages/{Key}/linked.js");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("88f42c92-f15a-443c-afa0-0983f05fdbb4", Key)]
    [InlineData(Id, "other")]
    [InlineData(Id, "COUNTER")]
    public async Task AnUnknownPluginOrPage_IsNotFound(string pluginId, string key)
    {
        await using var host = await StartAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"/plugins/{pluginId}/pages/{key}/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, $"/plugins/{pluginId}/pages/{key}/api/count", token: "x")).StatusCode);
    }

    /// <summary>A plugin switched off is not running: its page is gone with it.</summary>
    [Fact]
    public async Task ADisabledPlugin_ServesNoPage()
    {
        await using var host = await StartAsync(enabled: false);

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(Entry)).StatusCode);
    }

    // ---- The page's API ----

    [Fact]
    public async Task TheApi_WithThePagesToken_ReachesThePlugin()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Get, Api + "count", token: token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("""{"count":0}""", await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task TheApi_APostWithABody_ChangesThePluginsState()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Post, Api + "count", token: token, json: """{"by":5}""");
        var after = await host.SendAsync(HttpMethod.Get, Api + "count", token: token);

        Assert.Equal("""{"count":5}""", await response.Content.ReadAsStringAsync());
        Assert.Equal("""{"count":5}""", await after.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheApi_HandsThePluginTheMethodPathQueryTypeAndBody()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Put, Api + "echo?Song=42&song=43&q=a%20b", token: token, json: """{"x":1}""");
        using var echo = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = echo.RootElement;

        Assert.Equal(Key, root.GetProperty("page").GetString());
        Assert.Equal("PUT", root.GetProperty("method").GetString());
        Assert.Equal("echo", root.GetProperty("path").GetString());
        var song = Assert.Single(root.GetProperty("query").EnumerateObject(), p => string.Equals(p.Name, "song", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("43", song.Value.GetString());
        Assert.Equal("a b", root.GetProperty("query").GetProperty("q").GetString());
        Assert.StartsWith("application/json", root.GetProperty("contentType").GetString());
        Assert.Equal("""{"x":1}""", root.GetProperty("body").GetString());
    }

    /// <summary>Another site can make this machine's browser send a request to localhost but never read what the
    /// page was given, so without the token nothing reaches the plugin.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task TheApi_WithoutAValidToken_IsRefusedAndThePluginNeverHearsOfIt(string? token)
    {
        await using var host = await StartAsync();

        var post = await host.SendAsync(HttpMethod.Post, Api + "count", token: token, json: """{"by":5}""");
        var check = await host.SendAsync(HttpMethod.Get, Api + "count", token: await host.OpenPageAsync());

        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Equal("", await post.Content.ReadAsStringAsync());
        Assert.Equal("""{"count":0}""", await check.Content.ReadAsStringAsync());
    }

    /// <summary>A page's token is its own: it opens no other page's API, not even the same plugin's.</summary>
    [Fact]
    public async Task TheApi_WithAnotherPagesToken_IsRefused()
    {
        var folder = SamplePagePlugin.InstallInto(PluginsDirectory);
        var manifest = Path.Combine(folder, PluginLoader.ManifestFileName);
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace(
            "\"pages\": [", "\"pages\": [\n    { \"key\": \"second\", \"folder\": \"web\" },"));
        await using var host = await StartAsync(install: false);

        var secondsToken = TokenIn(await host.Client.GetStringAsync($"/plugins/{Id}/pages/second/index.html"));
        var response = await host.SendAsync(HttpMethod.Get, Api + "count", token: secondsToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Even with a token, a call the browser says came from another site, another port of this machine,
    /// or the address bar is refused: only the page itself calls its API.</summary>
    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    [InlineData("none")]
    public async Task TheApi_FromAnywhereButThePage_IsRefusedEvenWithAToken(string site)
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Post, Api + "count", token: token, site: site, json: """{"by":1}""");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task TheApi_FromThePageItself_IsAnswered()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Get, Api + "count", token: token, site: "same-origin");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A preflight is never answered: a browser asked by another site's page to send the token header
    /// gives up before sending anything.</summary>
    [Fact]
    public async Task TheApi_APreflight_IsRefusedWithNoCorsHeaders()
    {
        await using var host = await StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Options, Api + "count");
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", PluginPageRequestRules.TokenHeader);
        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        AssertNoCorsHeaders(response);
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("TRACE")]
    public async Task TheApi_AMethodAPageNeverUses_IsRefused(string method)
    {
        await using var host = await StartAsync();

        // echo answers any method it is handed, so only the host's own refusal gives 405.
        var response = await host.SendAsync(new HttpMethod(method), Api + "echo", token: await host.OpenPageAsync());

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task NoAnswer_CarriesACorsHeader()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        foreach (var response in new[]
                 {
                     await host.SendAsync(HttpMethod.Get, Entry, origin: "https://evil.example"),
                     await host.SendAsync(HttpMethod.Get, Api + "count", token: token, origin: "https://evil.example"),
                     await host.SendAsync(HttpMethod.Get, Api + "count", origin: "https://evil.example"),
                     await host.SendAsync(HttpMethod.Get, PluginPageKitEndpoints.StylesheetRoute, origin: "https://evil.example"),
                 })
            AssertNoCorsHeaders(response);
    }

    [Fact]
    public async Task TheApi_ABodyOverTheCap_IsRefused()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Post, Api + "echo", token: token,
            body: new byte[PluginPageRequestRules.MaxBodyBytes + 1]);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    /// <summary>A sender that names no length (chunked) is still held to the cap as the body arrives.</summary>
    [Fact]
    public async Task TheApi_AChunkedBodyOverTheCap_IsRefused()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, Api + "echo")
        {
            Content = new StreamContent(new MemoryStream(new byte[PluginPageRequestRules.MaxBodyBytes + 10])),
        };
        request.Headers.TransferEncodingChunked = true;
        request.Headers.Add(PluginPageRequestRules.TokenHeader, token);
        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task TheApi_ABodyAtTheCap_IsTaken()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Post, Api + "echo", token: token, body: new byte[PluginPageRequestRules.MaxBodyBytes]);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The plugin's failure goes to the log; the page gets a bare 500 with nothing of it.</summary>
    [Fact]
    public async Task TheApi_AHandlerThatThrows_AnswersABare500AndLogsIt()
    {
        await using var host = await StartAsync();
        var token = await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Get, Api + "fail", token: token);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("", body);
        var logged = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains(Key, logged.Message);
        Assert.Contains("secret detail", logged.Exception!.Message);
    }

    [Fact]
    public async Task TheApi_ThePluginsOwnNotFound_IsPassedOn()
    {
        await using var host = await StartAsync();

        var response = await host.SendAsync(HttpMethod.Get, Api + "nothing-here", token: await host.OpenPageAsync());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>A plugin of content alone has pages but no code to answer them.</summary>
    [Fact]
    public async Task TheApi_OfAPluginWithNoHandler_IsNotFound()
    {
        var folder = SamplePagePlugin.InstallInto(PluginsDirectory);
        var manifest = Path.Combine(folder, PluginLoader.ManifestFileName);
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"entryAssembly\": \"KHost.SamplePagePlugin.dll\",", ""));
        await using var host = await StartAsync(install: false);

        var token = await host.OpenPageAsync();
        var response = await host.SendAsync(HttpMethod.Get, Api + "count", token: token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>A browser tab's host turns bare errors into the console's not-found page; a page's refusals and
    /// failures keep their own status and empty body, so its script reads what happened.</summary>
    [Theory]
    [InlineData("api/count", null, 403)]
    [InlineData("api/fail", "token", 500)]
    [InlineData("api/nothing-here", "token", 404)]
    [InlineData("notes.txt", null, 404)]
    public async Task ARefusalOrFailure_IsNotTurnedIntoTheConsolesErrorPage(string file, string? token, int status)
    {
        await using var host = await StartAsync(statusCodePages: true);
        var pageToken = token is null ? null : await host.OpenPageAsync();

        var response = await host.SendAsync(HttpMethod.Get, $"/plugins/{Id}/pages/{Key}/{file}", token: pageToken);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
    }

    // ---- Off this machine, and through a rebinding name ----

    /// <summary>A loopback request naming another host (DNS rebinding) is refused by the pipeline before any
    /// page route sees it.</summary>
    [Theory]
    [InlineData(Entry)]
    [InlineData(Api + "count")]
    [InlineData(PluginPageKitEndpoints.ScriptRoute)]
    public async Task ARequestNamingAForeignHost_IsRefusedBeforeThePage(string path)
    {
        await using var host = await StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Host = "attacker.example";
        var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Only /media answers off this machine: a path that climbs out of it is cleaned up by the server
    /// before the policy reads it, so it is a /plugins/ path and refused like one.</summary>
    [Theory]
    [InlineData("/media/../plugins/" + Id + "/pages/" + Key + "/api/count")]
    [InlineData("/media/%2e%2e/plugins/" + Id + "/pages/" + Key + "/index.html")]
    public async Task APathClimbingOutOfMedia_IsStillRefusedToAForeignHost(string path)
    {
        await using var host = await StartAsync();

        var (status, body) = await host.RawGetAsync(path, hostHeader: "attacker.example");

        Assert.Equal(404, status);
        Assert.DoesNotContain("khost-page-token", body);
    }

    // ---- The page kit ----

    [Fact]
    public async Task TheKitStylesheet_IsTheThemeInUseThenTheBaseClasses()
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(PluginPageKitEndpoints.StylesheetRoute);
        var css = await response.Content.ReadAsStringAsync();

        Assert.Equal("text/css", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("--kh-primary: #123456;", css);
        Assert.Contains(".kh-button", css);
        Assert.True(css.IndexOf("--kh-primary: #123456;", StringComparison.Ordinal) < css.IndexOf(".kh-button {", StringComparison.Ordinal));
        Assert.True(response.Headers.CacheControl!.NoCache);
    }

    /// <summary>A tab finds a theme switch by the stylesheet's ETag; an unchanged theme answers 304.</summary>
    [Fact]
    public async Task TheKitStylesheet_ChangesItsETagWithTheTheme()
    {
        await using var host = await StartAsync();
        var first = await host.Client.GetAsync(PluginPageKitEndpoints.StylesheetRoute);
        var etag = first.Headers.ETag!;

        using var again = new HttpRequestMessage(HttpMethod.Get, PluginPageKitEndpoints.StylesheetRoute);
        again.Headers.IfNoneMatch.Add(etag);
        var unchanged = await host.Client.SendAsync(again);

        _themes.ReadVariablesAsync("inkwell").Returns(_ => new Dictionary<string, string> { ["--kh-primary"] = "#654321" });
        var switched = await host.Client.GetAsync(PluginPageKitEndpoints.StylesheetRoute);

        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.NotEqual(etag, switched.Headers.ETag);
        Assert.Contains("#654321", await switched.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheKitScript_IsServedAsScript()
    {
        await using var host = await StartAsync();

        var response = await host.Client.GetAsync(PluginPageKitEndpoints.ScriptRoute);

        Assert.Equal("text/javascript", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains(PluginPageRequestRules.TokenHeader, await response.Content.ReadAsStringAsync());
    }

    // ---- Helpers ----

    private static string TokenIn(string html)
        => Regex.Match(html, "name=\"khost-page-token\" content=\"([^\"]+)\"").Groups[1].Value;

    private static string? Header(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : null;

    private static void AssertNoCorsHeaders(HttpResponseMessage response)
        => Assert.DoesNotContain(response.Headers.Concat(response.Content.Headers),
            h => h.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));

    private async Task<PageHost> StartAsync(bool install = true, bool enabled = true, bool statusCodePages = false)
    {
        if (install) SamplePagePlugin.InstallInto(PluginsDirectory);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_logs);
        SamplePagePlugin.LoadInto(builder.Services, PluginsDirectory, enabled ? [Id] : []);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IPluginPageTokens, PluginPageTokens>();
        builder.Services.AddSingleton(_themes);

        var app = builder.Build();
        // What a browser tab's host does with a bare error (UseStatusCodePagesWithReExecute in the pipeline).
        if (statusCodePages)
            app.UseStatusCodePages((Microsoft.AspNetCore.Diagnostics.StatusCodeContext status)
                => status.HttpContext.Response.WriteAsync("the console's not-found page"));
        app.MapPluginPageFiles();
        app.MapPluginPageApi();
        app.MapPluginPageKitStylesheet();
        app.MapPluginPageKitScript();
        app.UseKHostPipeline(serveConsole: false);
        await app.StartAsync();

        return new PageHost(app);
    }

    private sealed class PageHost(WebApplication app) : IAsyncDisposable
    {
        private readonly Uri _address = new(app.Urls.First());

        public HttpClient Client { get; } = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(app.Urls.First()),
        };

        /// <summary>Loads the page's entry, as the dialog or a tab does, and reads the token it was given.</summary>
        public async Task<string> OpenPageAsync() => TokenIn(await Client.GetStringAsync(Entry));

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token = null,
            string? site = null, string? json = null, byte[]? body = null, string? origin = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (token is not null) request.Headers.TryAddWithoutValidation(PluginPageRequestRules.TokenHeader, token);
            if (site is not null) request.Headers.Add("Sec-Fetch-Site", site);
            if (origin is not null) request.Headers.Add("Origin", origin);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (body is not null) request.Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } };

            var response = await Client.SendAsync(request);
            await response.Content.LoadIntoBufferAsync();
            return response;
        }

        /// <summary>A GET sent byte for byte as written, so no client tidies the path first.</summary>
        public async Task<(int Status, string Body)> RawGetAsync(string path, string? hostHeader = null)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(_address.Host, _address.Port);
            await using var stream = tcp.GetStream();
            var request = Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {hostHeader ?? $"127.0.0.1:{_address.Port}"}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(request);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = await reader.ReadToEndAsync();
            var status = int.Parse(text.Split(' ', 3)[1]);
            var bodyAt = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            return (status, bodyAt < 0 ? "" : text[(bodyAt + 4)..]);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
