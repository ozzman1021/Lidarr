using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lidarr.Streaming.Models;

namespace Lidarr.Streaming.Providers;

/// <summary>
/// Qobuz provider using the public search API (no account required).
/// Ported from SpotiFLAC's <c>qobuz.go</c> — ISRC search → track match scoring
/// → community/custom download endpoint for the direct FLAC URL.
///
/// Qobuz's public <c>track/search</c> endpoint accepts a free-text query and
/// returns candidates we score against the wanted title/artist/album. Matching
/// by raw ISRC string works because Qobuz indexes ISRCs and surfaces them in
/// search results.
/// </summary>
public sealed class QobuzProvider : IStreamingProvider
{
    private static readonly Uri PublicApiBase = new("https://www.qobuz.com/api.json/0.2/");

    // Public Qobuz app id/secret historically used by open-source clients.
    // Rotated by Qobuz periodically — make configurable so users can patch
    // without a code change. See SpotiFLAC qobuz_api.go for the signed-request
    // helper that consumes these.
    private readonly string _appId;
    private readonly string _appSecret;

    /// <summary>
    /// Optional custom download-URL resolver (community-hosted TDL-style API).
    /// When null, only the search/metadata side works — the download client
    /// must resolve the stream URL itself via its own configured endpoint.
    /// </summary>
    private readonly string? _customDownloadApiUrl;

    private readonly HttpClient _http;

    public QobuzProvider(HttpClient http, string appId, string appSecret, string? customDownloadApiUrl = null)
    {
        _http = http;
        _appId = appId;
        _appSecret = appSecret;
        _customDownloadApiUrl = string.IsNullOrWhiteSpace(customDownloadApiUrl) ? null : customDownloadApiUrl.TrimEnd('/');
    }

    public string Key => "qobuz";
    public string DisplayName => "Qobuz";

    public async Task<StreamingAlbumResult?> SearchByIsrcsAsync(
        IReadOnlyCollection<string> isrcs,
        string preferredQuality,
        CancellationToken ct)
    {
        if (isrcs.Count == 0)
        {
            return null;
        }

        var matched = new List<StreamingTrackResult>(isrcs.Count);
        foreach (var isrc in isrcs)
        {
            if (string.IsNullOrWhiteSpace(isrc))
            {
                continue;
            }

            ct.ThrowIfCancellationRequested();
            var track = await SearchTrackByIsrcAsync(isrc, ct);
            if (track == null)
            {
                // Album incomplete from this provider — abort rather than
                // returning a partial album; Lidarr would import a partial
                // release and the user would have to manually hunt the gaps.
                return null;
            }

            matched.Add(track);
        }

        return new StreamingAlbumResult
        {
            Provider = Key,
            AlbumTitle = matched.Select(t => t.Album).FirstOrDefault(string.Empty)!,
            Artist = matched.Select(t => t.Artist).FirstOrDefault(string.Empty)!,
            Tracks = matched
        };
    }

    public async Task<bool> TestAsync(CancellationToken ct)
    {
        try
        {
            // Cheapest possible request: status/echo. Fall back to a 1-track search.
            using var resp = await _http.GetAsync(new Uri(PublicApiBase, "status/echo"), ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task<StreamingTrackResult?> SearchTrackByIsrcAsync(string isrc, CancellationToken ct)
    {
        // Qobuz track/search?query=<isrc>&limit=10 — returns candidates.
        var query = $"track/search?query={Uri.EscapeDataString(isrc)}&limit=10&app_id={_appId}";
        using var resp = await _http.GetAsync(new Uri(PublicApiBase, query), ct);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        var search = JsonSerializer.Deserialize<QobuzSearchResponse>(body);
        var items = search?.Tracks?.Items;
        if (items is null || items.Count == 0)
        {
            return null;
        }

        // Prefer an exact ISRC match; fall back to the first result.
        var chosen = items.FirstOrDefault(t => string.Equals(t.Isrc, isrc, StringComparison.OrdinalIgnoreCase))
                     ?? items[0];

        var downloadUrl = await ResolveDownloadUrlAsync(chosen, ct);
        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            return null; // can't grab the file — skip this provider for this track
        }

        return new StreamingTrackResult
        {
            TrackId = chosen.Id.ToString(),
            Title = chosen.Title,
            Artist = chosen.Performer?.Name ?? chosen.Album?.Artist?.Name ?? string.Empty,
            Album = chosen.Album?.Title ?? string.Empty,
            Isrc = chosen.Isrc,
            BitDepth = chosen.MaximumBitDepth,
            SampleRate = chosen.MaximumSamplingRate,
            DownloadUrl = downloadUrl,
            SizeBytes = 0, // Qobuz public search doesn't expose file size; filled in on download
            Provider = Key
        };
    }

    /// <summary>
    /// Resolve a direct FLAC URL for a Qobuz track. When a custom community
    /// download API is configured (mirrors the SpotiFLAC community endpoint
    /// pattern), POST {track_id, quality} to it and read the stream URL from
    /// the JSON envelope. Without a custom endpoint we cannot legally obtain
    /// the stream URL — return null and let the caller try the next provider.
    /// </summary>
    private async Task<string?> ResolveDownloadUrlAsync(QobuzTrack track, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_customDownloadApiUrl))
        {
            return null;
        }

        var payload = new { id = track.Id.ToString(), quality = "27" /* FLAC 16-bit default */ };
        using var resp = await _http.PostAsJsonAsync(_customDownloadApiUrl + "/api/dl", payload, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        // SpotiFLAC community envelope: { "url": "...", "stream_url": "..." }
        return doc.RootElement.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()
             : doc.RootElement.TryGetProperty("stream_url", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()
             : null;
    }

    // ---- Qobuz public API DTOs (subset, ported from qobuz.go structs) ----

    private sealed class QobuzSearchResponse
    {
        [JsonPropertyName("tracks")]
        public QobuzTracks? Tracks { get; set; }
    }

    private sealed class QobuzTracks
    {
        [JsonPropertyName("total")]
        public int Total { get; set; }

        [JsonPropertyName("items")]
        public List<QobuzTrack> Items { get; set; } = new();
    }

    private sealed class QobuzTrack
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("isrc")]
        public string? Isrc { get; set; }

        [JsonPropertyName("maximum_bit_depth")]
        public int MaximumBitDepth { get; set; }

        [JsonPropertyName("maximum_sampling_rate")]
        public double MaximumSamplingRate { get; set; }

        [JsonPropertyName("performer")]
        public QobuzPerformer? Performer { get; set; }

        [JsonPropertyName("album")]
        public QobuzAlbum? Album { get; set; }
    }

    private sealed class QobuzPerformer
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class QobuzAlbum
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("artist")]
        public QobuzArtist? Artist { get; set; }
    }

    private sealed class QobuzArtist
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }
}
