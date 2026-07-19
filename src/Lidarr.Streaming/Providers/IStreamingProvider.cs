using Lidarr.Streaming.Models;

namespace Lidarr.Streaming.Providers;

/// <summary>
/// Contract for a streaming-FLAC source (Qobuz, Tidal, Amazon Music).
/// Implementations resolve an album by its constituent track ISRCs and return
/// direct download URLs for each track.
/// </summary>
public interface IStreamingProvider
{
    /// <summary>Stable identifier used in settings/logs: "qobuz", "tidal", "amazon".</summary>
    string Key { get; }

    /// <summary>Human label shown in indexer settings.</summary>
    string DisplayName { get; }

    /// <summary>
    /// Search the provider for an album matching the given ISRCs.
    /// Returns one <see cref="StreamingAlbumResult"/> when enough tracks match,
    /// or <c>null</c> when the album isn't available from this provider.
    /// </summary>
    /// <param name="isrcs">ISRC codes for the tracks of the wanted album.</param>
    /// <param name="preferredQuality">"16" | "24" | "hires" — best-effort hint.</param>
    /// <param name="cancellationToken">Cooperative cancellation.</param>
    Task<StreamingAlbumResult?> SearchByIsrcsAsync(
        IReadOnlyCollection<string> isrcs,
        string preferredQuality,
        CancellationToken cancellationToken);

    /// <summary>Lightweight connectivity/auth check invoked from the Lidarr indexer "Test" action.</summary>
    Task<bool> TestAsync(CancellationToken cancellationToken);
}
