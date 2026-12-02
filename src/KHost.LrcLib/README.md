# KHost.LrcLib

A typed .NET HTTP client for the [LRCLIB](https://lrclib.net) lyrics API. Provides `ILrcLibClient` with DI registration and strongly-typed request/response models.

## Registration

Call `AddLrcLib()` on your `IServiceCollection`. It is already called by `KHost.Domain`'s `AddDomain()` — you only need this directly if consuming the client outside of that context.

```csharp
services.AddLrcLib();
```

This registers:
- `ILrcLibClient` → `LrcLibClient` (typed `HttpClient`)
- `LrcLibOptions` bound from the `LrcLibClient` configuration section

### Configuration

```json
{
  "LrcLibClient": {
    "BaseAddress": "https://lrclib.net/",
    "UserAgent": "MyApp/1.0 (+https://example.com)"
  }
}
```

Both fields have defaults and are optional.

## API

### `ILrcLibClient`

#### `SearchAsync(SearchLyricsRequest, CancellationToken)`

Full-text search across the LRCLIB catalogue. Maps to `GET /api/search`. Either `Query` or `TrackName` must be provided.

```csharp
var results = await client.SearchAsync(new SearchLyricsRequest(Query: "brightside killers"));
// or
var results = await client.SearchAsync(new SearchLyricsRequest(TrackName: "Mr. Brightside", ArtistName: "The Killers"));
```

Returns `IReadOnlyList<LyricsRecord>`.

## Models

### `SearchLyricsRequest`

| Property | Type | Description |
|---|---|---|
| `Query` | `string?` | Free-text query (`q` parameter) |
| `TrackName` | `string?` | Track title filter |
| `ArtistName` | `string?` | Artist name filter |
| `AlbumName` | `string?` | Album name filter |

### `LyricsRecord`

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | LRCLIB record ID |
| `TrackName` | `string` | Track title |
| `ArtistName` | `string` | Artist name |
| `AlbumName` | `string?` | Album name |
| `Duration` | `double?` | Duration in seconds |
| `Instrumental` | `bool` | Whether the track is instrumental |
| `PlainLyrics` | `string?` | Unsynced lyrics text |
| `SyncedLyrics` | `string?` | LRC-format synced lyrics |

`SyncedLyrics` takes precedence over `PlainLyrics` where available.

## Notes

- No match is an empty list. HTTP errors (a 404 included) surface as `HttpRequestException`.
- The `UserAgent` header is required by the LRCLIB API's fair-use policy — keep it set to something that identifies your application.
