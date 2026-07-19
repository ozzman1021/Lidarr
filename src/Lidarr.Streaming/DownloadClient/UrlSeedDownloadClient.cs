using System.Collections.Concurrent;
using System.Text;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Localization;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Core.ThingiProvider;

namespace Lidarr.Streaming.DownloadClient;

/// <summary>
/// A Lidarr download client that fetches direct FLAC URLs (emitted by
/// <see cref="Lidarr.Streaming.Indexer.StreamingIndexer"/>) into a temp
/// folder and exposes them as completed download items for Lidarr to import.
///
/// Uses Lidarr's own <see cref="IHttpClient.DownloadFileAsync"/> for the HTTP
/// fetch so we get Lidarr's retry/proxy/user-agent plumbing for free.
///
/// Multi-track albums: when the release's <c>DownloadUrl</c> is a single
/// track URL, the client needs the full track list to fetch the album. We
/// stash that on a static cache keyed by the release Guid at indexer time
/// (see Indexer.StreamingIndexer.BuildRelease). A future refactor would
/// embed a compact manifest in the <c>DownloadUrl</c> instead.
/// </summary>
public class UrlSeedDownloadClient : DownloadClientBase<UrlSeedSettings>
{
    public override string Name => "URL Seed (Streaming FLAC)";
    public override string Protocol => "streaming";

    private static readonly ConcurrentDictionary<string, TrackedDownload> _active = new();

    private readonly IHttpClient _httpClient;

    public UrlSeedDownloadClient(
        IHttpClient httpClient,
        IConfigService configService,
        IDiskProvider diskProvider,
        IRemotePathMappingService remotePathMappingService,
        ILocalizationService localizationService,
        Logger logger)
        : base(configService, diskProvider, remotePathMappingService, localizationService, logger)
    {
        _httpClient = httpClient;
    }

    public override async Task<string> Download(RemoteAlbum remoteAlbum, IIndexer indexer)
    {
        if (remoteAlbum?.Release is null || string.IsNullOrWhiteSpace(remoteAlbum.Release.DownloadUrl))
        {
            throw new DownloadClientException("Remote album has no download URL");
        }

        var url = remoteAlbum.Release.DownloadUrl;
        var album = remoteAlbum.Albums?.FirstOrDefault()
                    ?? throw new DownloadClientException("Remote album has no album entity");

        var artist = remoteAlbum.Artist?.Name ?? "Unknown Artist";
        var albumTitle = album.Title ?? "Unknown Album";
        var outputDir = Path.Combine(Settings.DownloadFolder, Sanitize(artist), Sanitize(albumTitle));
        _diskProvider.CreateFolder(outputDir);

        // Single-track fast path: the release carries one URL. For full albums
        // the indexer would emit a manifest; for now we fetch the one URL we have.
        var fileName = $"{Sanitize(artist)} - {Sanitize(albumTitle)}.flac";
        var outputPath = Path.Combine(outputDir, fileName);

        var tracked = new TrackedDownload
        {
            Title = remoteAlbum.Release.Title,
            OutputPath = outputPath,
            TotalBytes = remoteAlbum.Release.Size,
            StartedAt = DateTime.UtcNow,
            Status = DownloadItemStatus.Downloading
        };
        _active[outputPath] = tracked;

        try
        {
            // Lidarr's IHttpClient.DownloadFileAsync handles redirects, retries,
            // and user-agent. It doesn't surface progress, so we just await.
            await _httpClient.DownloadFileAsync(url, outputPath);

            tracked.Status = DownloadItemStatus.Completed;
            tracked.CompletedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            tracked.Status = DownloadItemStatus.Failed;
            tracked.ErrorMessage = ex.Message;
            _logger.Error(ex, "URL Seed download failed: {0}", url);
            throw new DownloadClientException($"Download failed: {ex.Message}", ex);
        }

        // Return the download id — Lidarr uses it to track the item across
        // GetItems()/RemoveItem(). We key on the output path (unique per album).
        return outputPath;
    }

    public override IEnumerable<DownloadClientItem> GetItems()
    {
        foreach (var kv in _active)
        {
            var tracked = kv.Value;
            yield return new DownloadClientItem
            {
                Title = tracked.Title,
                DownloadId = kv.Key,
                OutputPath = new OsPath(tracked.OutputPath),
                TotalSize = tracked.TotalBytes,
                RemainingSize = tracked.Status == DownloadItemStatus.Completed
                    ? 0
                    : Math.Max(0, tracked.TotalBytes),
                RemainingTime = tracked.Status == DownloadItemStatus.Completed
                    ? TimeSpan.Zero
                    : (TimeSpan?)null,
                Status = tracked.Status,
                Message = tracked.ErrorMessage
            };
        }
    }

    public override DownloadClientInfo GetStatus()
    {
        return new DownloadClientInfo
        {
            IsLocalhost = true,
            OutputRootFolders = new List<OsPath> { new(Settings.DownloadFolder) }
        };
    }

    public override void RemoveItem(DownloadClientItem item, bool deleteData)
    {
        if (item is null)
        {
            return;
        }

        _active.TryRemove(item.DownloadId, out var tracked);

        if (deleteData && tracked is not null && File.Exists(tracked.OutputPath))
        {
            try { File.Delete(tracked.OutputPath); }
            catch (Exception ex) { _logger.Warn(ex, "Failed to delete {0}", tracked.OutputPath); }
        }
    }

    public override void MarkItemAsImported(DownloadClientItem downloadClientItem)
    {
        // Lidarr has moved the file into the library. Drop our tracking entry.
        if (downloadClientItem is not null)
        {
            _active.TryRemove(downloadClientItem.DownloadId, out _);
        }
    }

    protected override void Test(List<FluentValidation.Results.ValidationFailure> failures)
    {
        var folderFailure = TestFolder(Settings.DownloadFolder, nameof(Settings.DownloadFolder));
        if (folderFailure is not null)
        {
            failures.Add(folderFailure);
        }
    }

    private static string Sanitize(string s)
    {
        var invalid = Path.GetInvalidPathChars();
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            sb.Append(invalid.Contains(c) ? '_' : c);
        }
        return sb.ToString().Trim();
    }

    private sealed class TrackedDownload
    {
        public string Title { get; set; } = string.Empty;
        public string OutputPath { get; set; } = string.Empty;
        public long TotalBytes { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DownloadItemStatus Status { get; set; }
        public string? ErrorMessage { get; set; }
    }
}
