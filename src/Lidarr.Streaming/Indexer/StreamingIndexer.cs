using System.Collections.Concurrent;
using Lidarr.Streaming.Models;
using Lidarr.Streaming.Providers;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.ThingiProvider;
using System.Net.Http;

namespace Lidarr.Streaming.Indexer;

/// <summary>
/// A Lidarr indexer that sources releases from streaming-FLAC providers
/// (Qobuz / Tidal / Amazon Music) instead of Usenet/torrent trackers.
///
/// Flow per album search:
///   1. Gather the album's track ISRCs from the search criteria (Lidarr already
///      carries MusicBrainz recording ids; ISRCs come from the MB release).
///   2. Ask each enabled provider to resolve the album by ISRC.
///   3. Emit one <see cref="ReleaseInfo"/> per resolved album — the
///      <c>DownloadUrl</c> points at the provider's direct FLAC stream URL
///      (or a manifest URL the download client understands).
///
/// No RSS: streaming providers don't have a "recent releases" feed that maps
/// cleanly to Lidarr's wanted-album model, so <see cref="SupportsRss"/> is false.
/// </summary>
public class StreamingIndexer : IndexerBase<StreamingIndexerSettings>
{
    public override string Name => "Streaming (FLAC)";
    public override string Protocol => "streaming";
    public override bool SupportsRss => false;
    public override bool SupportsSearch => true;

    private readonly IHttpClient _httpClient;

    // Plain System.Net.Http.HttpClient for provider calls that don't need
    // Lidarr's request augmentation. Built once, reused across searches.
    private readonly System.Net.Http.HttpClient _rawHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    public StreamingIndexer(
        IHttpClient httpClient,
        IIndexerStatusService indexerStatusService,
        IConfigService configService,
        IParsingService parsingService,
        Logger logger)
        : base(indexerStatusService, configService, parsingService, logger)
    {
        _httpClient = httpClient;
    }

    public override Task<IList<ReleaseInfo>> FetchRecent()
    {
        // No RSS — return empty.
        return Task.FromResult<IList<ReleaseInfo>>(Array.Empty<ReleaseInfo>());
    }

    public override Task<IList<ReleaseInfo>> Fetch(AlbumSearchCriteria searchCriteria)
    {
        return SearchAsync(searchCriteria);
    }

    public override Task<IList<ReleaseInfo>> Fetch(ArtistSearchCriteria searchCriteria)
    {
        // Artist-wide search: iterate the artist's albums. Lidarr drives
        // per-album searches in the normal flow, so this is rarely hit.
        return Task.FromResult<IList<ReleaseInfo>>(Array.Empty<ReleaseInfo>());
    }

    public override HttpRequest GetDownloadRequest(string link)
    {
        // The "link" is the direct FLAC URL we emitted in DownloadUrl.
        return new HttpRequest(link);
    }

    private async Task<IList<ReleaseInfo>> SearchAsync(AlbumSearchCriteria criteria)
    {
        var isrcs = CollectIsrcs(criteria);
        if (isrcs.Count == 0)
        {
            _logger.Debug("StreamingIndexer: no ISRCs available for [{0} - {1}], skipping.",
                criteria.Artist?.Name, criteria.AlbumTitle);
            return Array.Empty<ReleaseInfo>();
        }

        var providers = BuildProviders();
        var releases = new List<ReleaseInfo>();

        // Sequential with first-wins fallback — mirrors SpotiFLAC's provider
        // chain. Could parallelize, but providers share rate limits and
        // sequential keeps the rate-limit state coherent.
        foreach (var provider in providers)
        {
            try
            {
                var album = await provider.SearchByIsrcsAsync(isrcs, Settings.PreferredQuality, default);
                if (album is null)
                {
                    _logger.Debug("StreamingIndexer: {0} did not resolve album [{1} - {2}].",
                        provider.Key, criteria.Artist?.Name, criteria.AlbumTitle);
                    continue;
                }

                releases.Add(BuildRelease(criteria, album));
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "StreamingIndexer: provider {0} threw during search for [{1} - {2}].",
                    provider.Key, criteria.Artist?.Name, criteria.AlbumTitle);
            }
        }

        return CleanupReleases(releases);
    }

    private ReleaseInfo BuildRelease(AlbumSearchCriteria criteria, StreamingAlbumResult album)
    {
        var firstTrack = album.Tracks.FirstOrDefault();
        var sizeBytes = album.Tracks.Sum(t => t.SizeBytes);

        var title = $"{criteria.Artist?.Name} - {criteria.AlbumTitle} " +
                    $"[{album.Provider} FLAC {BestBitDepth(album)}]";

        return new ReleaseInfo
        {
            Guid = $"{album.Provider}:{firstTrack?.TrackId}",
            Title = title,
            DownloadUrl = firstTrack?.DownloadUrl ?? string.Empty,
            InfoUrl = string.Empty,
            CommentUrl = string.Empty,
            PublishDate = DateTime.UtcNow,
            Size = sizeBytes,
            Artist = criteria.Artist?.Name,
            Album = criteria.AlbumTitle,
            DownloadProtocol = Protocol,
            Source = "FLAC",
            Container = "FLAC",
            Codec = "FLAC"
        };
    }

    private static string BestBitDepth(StreamingAlbumResult album)
    {
        var max = album.Tracks.Max(t => t.BitDepth);
        return max >= 24 ? "24-bit" : "16-bit";
    }

    /// <summary>
    /// Pull ISRCs out of the search criteria. Lidarr exposes tracks via
    /// <see cref="SearchCriteriaBase.Albums"/> → album releases → tracks; the
    /// ISRC lives on the MusicBrainz recording as an external identifier.
    /// Implementation note: the exact accessor depends on how the fork wires
    /// MB ISRCs onto the Track entity — see the README's "ISRC plumbing" note.
    /// </summary>
    private List<string> CollectIsrcs(SearchCriteriaBase criteria)
    {
        var isrcs = new List<string>();
        if (criteria.Albums is null)
        {
            return isrcs;
        }

        foreach (var album in criteria.Albums)
        {
            // AlbumReleases → each release's Tracks (LazyLoaded). ISRC is
            // carried on each Track as a property the fork must plumb from MB.
            var releases = album.AlbumReleases?.Value;
            if (releases is null)
            {
                continue;
            }

            foreach (var release in releases)
            {
                var tracks = release.Tracks?.Value;
                if (tracks is null)
                {
                    continue;
                }

                foreach (var track in tracks)
                {
                    // ForeignRecordingId is the MB recording id; ISRC is a
                    // separate field added by the fork's MB enrichment step.
                    // If the fork hasn't plumbed ISRCs yet, fall back to
                    // ForeignTrackId (MB recording id) — providers can
                    // search by recording id too, though less reliably.
                    var isrc = track.GetType().GetProperty("Isrc")?.GetValue(track) as string;
                    if (!string.IsNullOrWhiteSpace(isrc))
                    {
                        isrcs.Add(isrc);
                    }
                }
            }
        }

        return isrcs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<IStreamingProvider> BuildProviders()
    {
        var list = new List<IStreamingProvider>();

        if (Settings.EnableQobuz && !string.IsNullOrWhiteSpace(Settings.QobuzAppId))
        {
            list.Add(new QobuzProvider(_rawHttp, Settings.QobuzAppId, Settings.QobuzAppSecret, Settings.CustomDownloadApiUrl));
        }

        // Tidal & Amazon providers added in later iterations — see TODO in README.
        // They follow the same IStreamingProvider contract; add conditional
        // instantiation here once implemented.

        return list;
    }

    protected override Task Test(List<FluentValidation.Results.ValidationFailure> failures)
    {
        var providers = BuildProviders();
        if (providers.Count == 0)
        {
            failures.Add(new FluentValidation.Results.ValidationFailure(
                string.Empty, "No streaming providers configured"));
            return Task.CompletedTask;
        }

        foreach (var provider in providers)
        {
            if (!provider.TestAsync(default).GetAwaiter().GetResult())
            {
                failures.Add(new FluentValidation.Results.ValidationFailure(
                    string.Empty, $"{provider.DisplayName} test failed"));
            }
        }

        return Task.CompletedTask;
    }
}
