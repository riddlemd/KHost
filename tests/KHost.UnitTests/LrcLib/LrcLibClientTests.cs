using System.Net;
using System.Text;
using KHost.LrcLib;
using KHost.LrcLib.Models;

namespace KHost.UnitTests.LrcLib;

public class LrcLibClientTests
{
    private const string BaseAddress = "https://lrclib.example/";

    private static (LrcLibClient Client, StubHandler Handler) MakeClient(
        HttpStatusCode statusCode = HttpStatusCode.OK,
        string body = "null")
    {
        var handler = new StubHandler(statusCode, body);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri(BaseAddress) };

        return (new LrcLibClient(httpClient), handler);
    }

    private static string RecordJson(long id = 1, string track = "Song", string artist = "Band") => $$"""
        {
          "id": {{id}},
          "trackName": "{{track}}",
          "artistName": "{{artist}}",
          "albumName": null,
          "duration": 210.5,
          "instrumental": false,
          "plainLyrics": "la la la",
          "syncedLyrics": null
        }
        """;

    [Fact]
    public async Task SearchAsync_EscapesQueryValues()
    {
        var (client, handler) = MakeClient(body: "[]");

        await client.SearchAsync(new SearchLyricsRequest(TrackName: "Rock & Roll", ArtistName: "AC/DC"));

        Assert.Contains("track_name=Rock%20%26%20Roll", handler.LastRequestUri);
        Assert.Contains("artist_name=AC%2FDC", handler.LastRequestUri);
    }

    [Fact]
    public async Task SearchAsync_OmitsFieldsNotSupplied()
    {
        var (client, handler) = MakeClient(body: "[]");

        await client.SearchAsync(new SearchLyricsRequest(Query: "song"));

        Assert.Equal($"{BaseAddress}api/search?q=song", handler.LastRequestUri);
    }

    [Fact]
    public async Task SearchAsync_Throws_WhenNeitherQueryNorTrackNameSupplied()
    {
        var (client, handler) = MakeClient();

        await Assert.ThrowsAsync<ArgumentException>(() => client.SearchAsync(new SearchLyricsRequest(ArtistName: "Band")));
        Assert.Null(handler.LastRequestUri);
    }

    [Fact]
    public async Task SearchAsync_AcceptsTrackNameWithoutQuery()
    {
        var (client, handler) = MakeClient(body: "[]");

        await client.SearchAsync(new SearchLyricsRequest(TrackName: "Song"));

        Assert.Contains("track_name=Song", handler.LastRequestUri);
    }

    [Fact]
    public async Task SearchAsync_ReturnsEmpty_WhenBodyIsNull()
    {
        var (client, _) = MakeClient(body: "null");

        var results = await client.SearchAsync(new SearchLyricsRequest(Query: "song"));

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_ReturnsAllRecords()
    {
        var (client, _) = MakeClient(body: $"[{RecordJson(1)},{RecordJson(2)}]");

        var results = await client.SearchAsync(new SearchLyricsRequest(Query: "song"));

        Assert.Equal([1L, 2L], results.Select(r => r.Id));
    }

    [Fact]
    public async Task SearchAsync_Throws_OnServerError()
    {
        var (client, _) = MakeClient(HttpStatusCode.BadGateway, "");

        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync(new SearchLyricsRequest(Query: "song")));
    }

    [Fact]
    public async Task SearchAsync_DoesNotTreatNotFoundAsEmpty()
    {
        var (client, _) = MakeClient(HttpStatusCode.NotFound, "");

        // Search answers no match with an empty list, so a 404 is a real failure.
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync(new SearchLyricsRequest(Query: "song")));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private readonly string _body;

        public string? LastRequestUri { get; private set; }

        public StubHandler(HttpStatusCode statusCode, string body)
        {
            _statusCode = statusCode;
            _body = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // AbsoluteUri preserves percent-encoding; ToString() unescapes it.
            LastRequestUri = request.RequestUri?.AbsoluteUri;

            return Task.FromResult(new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
