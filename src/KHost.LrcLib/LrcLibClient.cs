using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using KHost.LrcLib.Models;

namespace KHost.LrcLib;

public class LrcLibClient : ILrcLibClient
{
    private readonly HttpClient _httpClient;

    public LrcLibClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<IReadOnlyList<LyricsRecord>> SearchAsync(SearchLyricsRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Query) && string.IsNullOrWhiteSpace(request.TrackName))
            throw new ArgumentException("Either Query (q) or TrackName is required.", nameof(request));

        var builder = new QueryStringBuilder("api/search");
        builder.Add("q", request.Query);
        builder.Add("track_name", request.TrackName);
        builder.Add("artist_name", request.ArtistName);
        builder.Add("album_name", request.AlbumName);

        using var response = await _httpClient.GetAsync(builder.Build(), cancellationToken);
        response.EnsureSuccessStatusCode();

        var results = await response.Content.ReadFromJsonAsync<List<LyricsRecord>>(JsonSerializerOptions.Web, cancellationToken);

        return results ?? [];
    }

    private sealed class QueryStringBuilder
    {
        private readonly StringBuilder _buffer;
        private bool _hasQuery;

        public QueryStringBuilder(string path)
        {
            _buffer = new StringBuilder(path);
        }

        public void Add(string name, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;

            _buffer.Append(_hasQuery ? '&' : '?');
            _buffer.Append(Uri.EscapeDataString(name));
            _buffer.Append('=');
            _buffer.Append(Uri.EscapeDataString(value));
            _hasQuery = true;
        }

        public string Build() => _buffer.ToString();
    }
}
