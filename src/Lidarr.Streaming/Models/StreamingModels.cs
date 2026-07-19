namespace Lidarr.Streaming.Models;

/// <summary>
/// A track that a streaming provider has resolved from an ISRC search.
/// Carries the direct FLAC stream URL plus the quality metadata Lidarr needs
/// to score the release against the user's quality profile.
/// </summary>
public sealed class StreamingTrackResult
{
    /// <summary>Provider-native track id (e.g. Qobuz numeric id).</summary>
    public string TrackId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string? Isrc { get; set; }

    /// <summary>Bit depth of the best available stream (16 or 24).</summary>
    public int BitDepth { get; set; }

    /// <summary>Sample rate in kHz (44.1, 48, 96, 192...).</summary>
    public double SampleRate { get; set; }

    /// <summary>Direct URL to the FLAC file (or a manifest URL the download client can fetch).</summary>
    public string DownloadUrl { get; set; } = string.Empty;

    /// <summary>Expected file size in bytes, 0 if unknown.</summary>
    public long SizeBytes { get; set; }

    /// <summary>Provider name for logging/display: "Qobuz", "Tidal", "Amazon".</summary>
    public string Provider { get; set; } = string.Empty;
}

/// <summary>
/// Flattened album view returned by a provider album lookup.
/// Each entry pairs a track with its resolved stream URL.
/// </summary>
public sealed class StreamingAlbumResult
{
    public string Provider { get; set; } = string.Empty;
    public string AlbumTitle { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public IReadOnlyList<StreamingTrackResult> Tracks { get; set; } = Array.Empty<StreamingTrackResult>();
}
