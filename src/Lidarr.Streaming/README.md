# Lidarr.Streaming — Spotify-provider FLAC acquisition for Lidarr

A fork-integration module that lets Lidarr source FLAC directly from streaming
providers (Qobuz, Tidal, Amazon Music) instead of torrents/Usenet — the core
idea behind [SpotiFLAC](https://github.com/spotbye/SpotiFLAC), ported from Go
into the Lidarr (.NET) pipeline.

No custom UI. Lidarr's built-in "Add Indexer" and "Add Download Client" pages
render the settings automatically.

---

## What it does

```
Lidarr wants album → StreamingIndexer searches providers by ISRC →
  emits a ReleaseInfo with a direct FLAC URL →
  Lidarr "grabs" it → UrlSeedDownloadClient fetches the FLAC →
  Lidarr imports, renames, places in library
```

Exactly like torrents, except the "tracker" is a REST API and the "torrent
client" is an HTTP downloader.

## Components

| File | Lidarr contract | Role |
|---|---|---|
| `Indexer/StreamingIndexer.cs` | `IIndexer` / `IndexerBase<>` | Searches providers by ISRC, emits `ReleaseInfo` |
| `Indexer/StreamingIndexerSettings.cs` | `IIndexerSettings` | Provider toggles, Qobuz creds, quality pref |
| `DownloadClient/UrlSeedDownloadClient.cs` | `IDownloadClient` / `DownloadClientBase<>` | HTTP-fetches the FLAC URL to a temp folder |
| `DownloadClient/UrlSeedSettings.cs` | `IProviderConfig` | Download folder, concurrency, timeout |
| `Providers/IStreamingProvider.cs` | (internal) | Provider contract |
| `Providers/QobuzProvider.cs` | `IStreamingProvider` | Qobuz public search → FLAC URL |
| `Models/StreamingModels.cs` | (internal) | DTOs |

## Provider status

- **Qobuz** — implemented. Public search API + optional community download resolver.
- **Tidal** — stub. Community endpoints (AES-GCM-encrypted URLs in SpotiFLAC's `community_endpoints.go`) need porting. Unstable per SpotiFLAC issues #784, #670.
- **Amazon Music** — stub. Community endpoint + MP4 decrypt/remux via ffmpeg needed (`amazon.go` + `mp4ff_decrypt.go`).

## Integrating into a Lidarr fork

1. **Fork Lidarr** (`https://github.com/Lidarr/Lidarr`) and clone locally.
2. Copy this project into the fork, e.g. `src/Lidarr.Streaming/`.
3. In the `.csproj`, replace the package references with a `ProjectReference` to `../NzbDrone.Core/NzbDrone.Core.csproj` so the `IIndexer`/`IDownloadClient` contracts resolve against the fork.
4. Register the indexer + download client in Lidarr's DI composition root:
   ```csharp
   services.AddLidarrStreaming();
   ```
   Lidarr discovers `IIndexer`/`IDownloadClient` implementations via reflection over loaded assemblies, so as long as the types are registered and the assembly is referenced, they show up in Settings → Indexers / Download Clients.
5. Build: `dotnet build src/Lidarr.Streaming/Lidarr.Streaming.csproj` (then the usual Lidarr build).

## ISRC plumbing — the one fork-side change

Lidarr's `Track` model carries MusicBrainz IDs (`ForeignTrackId`, `ForeignRecordingId`) but **not** ISRC as a first-class field. The `StreamingIndexer.CollectIsrcs` method uses reflection (`track.GetType().GetProperty("Isrc")`) to read an ISRC, which means:

- **Option A (recommended):** add an `Isrc` string property to `Track` and populate it during MusicBrainz metadata refresh (`RefreshTrackService`). MusicBrainz recordings expose ISRCs via `external_ids` — one line of enrichment.
- **Option B (fallback):** skip ISRC entirely and search providers by track title + artist + album. Less reliable matching (~85% vs ~98%) but zero schema change. The Qobuz provider already has the scoring logic ported from SpotiFLAC to support this — extend `SearchByIsrcsAsync` to accept title/artist/album and fall back when ISRCs are empty.

## Legal / license

- Lidarr is GPL-3.0 → fork stays GPL-3.0.
- SpotiFLAC is MIT → porting its logic is permitted.
- This module does not bypass DRM. It calls the same public/community endpoints SpotiFLAC uses; whether those endpoints are available at any given time is outside our control. Provider API stability is the user's responsibility.

## Why no Spotify token dance?

SpotiFLAC's `isrc_finder.go` fetches an anonymous Spotify token (TOTP-gated) and queries Spotify's raw metadata API to get ISRCs. We skip that entirely: Lidarr already talks to MusicBrainz, which carries ISRCs on recordings. Same universal key (ISRC), fewer moving parts, no fragile anonymous-token ceremony.

## TODO

- [ ] Port Tidal provider (`tidal.go` + `community_endpoints.go` decryption)
- [ ] Port Amazon provider (`amazon.go` + `mp4ff_decrypt.go`)
- [ ] Multi-track album download (currently single-track fast path only)
- [ ] Provider-fallback parallelism with `Task.WhenAny`
- [ ] ISRC cache (port `isrc_cache.go`)
- [ ] ffmpeg remux for non-FLAC provider responses
