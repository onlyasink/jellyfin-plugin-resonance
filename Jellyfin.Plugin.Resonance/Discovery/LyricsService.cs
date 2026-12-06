using System.Text.Json;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Discovery;

/// <summary>Fetches lyrics from local .lrc/.txt files, LRCLIB (synced) and YouTube Music (plain).</summary>
public sealed class LyricsService
{
    private readonly YtMusicClient _yt;
    private readonly ILibraryManager _libraryManager;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<LyricsService> _logger;

    /// <summary>Initializes a new instance of the <see cref="LyricsService"/> class.</summary>
    /// <param name="yt">YouTube Music client.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="cache">Cache.</param>
    /// <param name="logger">Logger.</param>
    public LyricsService(YtMusicClient yt, ILibraryManager libraryManager, IHttpClientFactory httpClientFactory, IMemoryCache cache, ILogger<LyricsService> logger)
    {
        _yt = yt;
        _libraryManager = libraryManager;
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>Gets lyrics for a track.</summary>
    /// <param name="track">Track.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Lyrics or null.</returns>
    public async Task<LyricsInfo?> GetAsync(TrackInfo track, CancellationToken ct)
    {
        var key = "res:lyrics:" + track.Key;
        if (_cache.TryGetValue(key, out LyricsInfo? cached))
        {
            return cached;
        }

        LyricsInfo? result = null;

        // 1. sidecar files next to local tracks
        if (track.Source == "local" && track.ItemId is { } id && _libraryManager.GetItemById(id)?.Path is { Length: > 0 } path && File.Exists(path))
        {
            var basePath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            if (File.Exists(basePath + ".lrc"))
            {
                result = new LyricsInfo { Synced = await File.ReadAllTextAsync(basePath + ".lrc", ct).ConfigureAwait(false), Source = "Local file" };
            }
            else if (File.Exists(basePath + ".txt"))
            {
                result = new LyricsInfo { Plain = await File.ReadAllTextAsync(basePath + ".txt", ct).ConfigureAwait(false), Source = "Local file" };
            }
        }

        // 2. LRCLIB (synced)
        if (result?.Synced is null)
        {
            try
            {
                var lrc = await GetLrcLibAsync(track, ct).ConfigureAwait(false);
                if (lrc is not null)
                {
                    result = result is null ? lrc : new LyricsInfo { Plain = result.Plain ?? lrc.Plain, Synced = lrc.Synced, Source = lrc.Source };
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "LRCLIB lookup failed");
            }
        }

        // 3. YouTube Music (plain)
        if (result is null && track.VideoId is not null)
        {
            try
            {
                result = await _yt.GetLyricsAsync(track.VideoId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "YouTube Music lyrics lookup failed");
            }
        }

        _cache.Set(key, result, TimeSpan.FromHours(result is null ? 1 : 24));
        return result;
    }

    private async Task<LyricsInfo?> GetLrcLibAsync(TrackInfo t, CancellationToken ct)
    {
        var artist = t.Artists.FirstOrDefault()?.Name;
        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(t.Title))
        {
            return null;
        }

        var client = _httpClientFactory.CreateClient(nameof(LyricsService));
        client.Timeout = TimeSpan.FromSeconds(10);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Resonance-Jellyfin-Plugin/1.0");
        var url = "https://lrclib.net/api/get?artist_name=" + Uri.EscapeDataString(artist) + "&track_name=" + Uri.EscapeDataString(t.Title);
        if (!string.IsNullOrEmpty(t.Album?.Name))
        {
            url += "&album_name=" + Uri.EscapeDataString(t.Album.Name);
        }

        if (t.Duration is { } d)
        {
            url += "&duration=" + d;
        }

        using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
        JsonElement? hit = null;
        JsonDocument? doc = null;
        try
        {
            if (resp.IsSuccessStatusCode)
            {
                doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                hit = doc.RootElement;
            }
            else
            {
                using var search = await client.GetAsync("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(artist + " " + t.Title), ct).ConfigureAwait(false);
                if (search.IsSuccessStatusCode)
                {
                    doc = JsonDocument.Parse(await search.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    foreach (var r in doc.RootElement.EnumerateArray())
                    {
                        var dur = r.TryGetProperty("duration", out var dd) && dd.ValueKind == JsonValueKind.Number ? dd.GetDouble() : 0;
                        if (t.Duration is null || Math.Abs(dur - t.Duration.Value) < 5)
                        {
                            hit = r;
                            break;
                        }
                    }
                }
            }

            if (hit is not { } h)
            {
                return null;
            }

            var synced = h.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            var plain = h.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (synced is null && plain is null)
            {
                return null;
            }

            return new LyricsInfo { Synced = synced, Plain = plain, Source = "LRCLIB" };
        }
        finally
        {
            doc?.Dispose();
        }
    }
}
