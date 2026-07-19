using Lidarr.Streaming.DownloadClient;
using Lidarr.Streaming.Indexer;
using Microsoft.Extensions.DependencyInjection;
using NzbDrone.Core.Download;
using NzbDrone.Core.Indexers;

namespace Lidarr.Streaming;

/// <summary>
/// Extension helpers for registering the streaming-FLAC integration with
/// Lidarr's DI container. Call <see cref="AddLidarrStreaming"/> from the
/// fork's composition root (typically <c>ServiceExtensions</c> or wherever
/// <c>IIndexer</c>/<c>IDownloadClient</c> implementations are registered).
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddLidarrStreaming(this IServiceCollection services)
    {
        // Indexer and download client are resolved by Lidarr via reflection +
        // ConfigContract, but they still need their concrete types registered
        // so constructor injection works.
        services.AddTransient<StreamingIndexer>();
        services.AddTransient<UrlSeedDownloadClient>();
        return services;
    }
}
