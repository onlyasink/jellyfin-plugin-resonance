using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Resonance.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.YouTubeMusic;

/// <summary>Search filters supported by <see cref="YtMusicClient.SearchAsync"/>.</summary>
public enum YtSearchFilter
{
    /// <summary>No filter.</summary>
    None,

    /// <summary>Songs only.</summary>
    Songs,

    /// <summary>Videos only.</summary>
    Videos,

    /// <summary>Albums only.</summary>
    Albums,

    /// <summary>Artists only.</summary>
    Artists,

    /// <summary>Community playlists.</summary>
    CommunityPlaylists,

    /// <summary>Featured (editorial) playlists.</summary>
    FeaturedPlaylists,
}

/// <summary>Unauthenticated YouTube Music InnerTube client.</summary>
public sealed class YtMusicClient
{
    private const string BaseUrl = "https://music.youtube.com/youtubei/v1/";
    private const string Origin = "https://music.youtube.com";
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<YtMusicClient> _logger;
    private readonly SemaphoreSlim _visitorLock = new(1, 1);
    private string? _visitorId;

    /// <summary>Initializes a new instance of the <see cref="YtMusicClient"/> class.</summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="cache">Memory cache.</param>
    /// <param name="logger">Logger.</param>
    public YtMusicClient(IHttpClientFactory httpClientFactory, IMemoryCache cache, ILogger<YtMusicClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
    }

    private static string Language => Plugin.Instance?.Configuration.Language is { Length: > 0 } l ? l : "en";

    private static string Region => Plugin.Instance?.Configuration.Region is { Length: > 0 } r ? r : "US";

    // ================================================================== public API

    /// <summary>Searches YouTube Music.</summary>
    /// <param name="query">Query.</param>
    /// <param name="filter">Filter.</param>
    /// <param name="limit">Maximum results per category (filtered searches follow continuations).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The shelves.</returns>
    public async Task<List<Shelf>> SearchAsync(string query, YtSearchFilter filter = YtSearchFilter.None, int limit = 20, CancellationToken ct = default)
    {
        var body = new JsonObject { ["query"] = query };
        var p = GetSearchParams(filter);
        if (p is not null)
        {
            body["params"] = p;
        }

        var cacheKey = "yt:search:" + filter + ":" + query + ":" + limit;
        if (_cache.TryGetValue(cacheKey, out List<Shelf>? cached) && cached is not null)
        {
            return cached;
        }

        using var doc = await PostAsync("search", body, null, ct).ConfigureAwait(false);
        var raw = YtParser.FindShelves(doc.RootElement);
        var shelves = YtParser.ToShelves(raw);

        if (filter != YtSearchFilter.None)
        {
            var first = raw.FirstOrDefault(r => r.Kind == "musicShelfRenderer");
            var shelf = shelves.FirstOrDefault();
            var token = first?.ContinuationToken;
            var legacy = first?.LegacyContinuation ?? false;
            var guard = 0;
            while (shelf is not null && token is not null && shelf.Items.Count < limit && guard++ < 5)
            {
                using var cont = await ContinueAsync("search", body, token, legacy, ct).ConfigureAwait(false);
                var items = ContinuationItems(cont.RootElement, "musicShelfContinuation", out token, out legacy);
                var before = shelf.Items.Count;
                foreach (var it in items)
                {
                    if (YtParser.ParseCard(it) is { } c)
                    {
                        shelf.Items.Add(c);
                    }
                }

                if (shelf.Items.Count == before)
                {
                    break;
                }
            }
        }

        _cache.Set(cacheKey, shelves, TimeSpan.FromMinutes(30));
        return shelves;
    }

    /// <summary>Runs a combined search (top result + per-type filtered searches in parallel).</summary>
    /// <param name="query">Query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Results.</returns>
    public async Task<SearchResults> SearchAllAsync(string query, CancellationToken ct = default)
    {
        var all = SafeSearch(query, YtSearchFilter.None, 10, ct);
        var songs = SafeSearch(query, YtSearchFilter.Songs, 20, ct);
        var albums = SafeSearch(query, YtSearchFilter.Albums, 12, ct);
        var artists = SafeSearch(query, YtSearchFilter.Artists, 8, ct);
        var playlists = SafeSearch(query, YtSearchFilter.CommunityPlaylists, 10, ct);
        var featured = SafeSearch(query, YtSearchFilter.FeaturedPlaylists, 6, ct);
        var videos = SafeSearch(query, YtSearchFilter.Videos, 10, ct);
        await Task.WhenAll(all, songs, albums, artists, playlists, featured, videos).ConfigureAwait(false);

        var res = new SearchResults();
        var allShelves = all.Result;
        res.Top = allShelves.FirstOrDefault()?.Items.FirstOrDefault();

        res.Songs = songs.Result.SelectMany(s => s.Items).Where(i => i.Type == "song" && i.Track is not null).Select(i => i.Track!).ToList();
        if (res.Songs.Count == 0)
        {
            res.Songs = allShelves.SelectMany(s => s.Items).Where(i => i.Type == "song" && i.Track is not null).Select(i => i.Track!).ToList();
        }

        res.Videos = videos.Result.SelectMany(s => s.Items).Where(i => i.Track is not null).Select(i => i.Track!).ToList();
        res.Albums = albums.Result.SelectMany(s => s.Items).Where(i => i.Type is "album" or "single").ToList();
        res.Artists = artists.Result.SelectMany(s => s.Items).Where(i => i.Type == "artist").ToList();
        res.Playlists = featured.Result.Concat(playlists.Result).SelectMany(s => s.Items).Where(i => i.Type == "playlist")
            .GroupBy(i => i.Id).Select(g => g.First()).ToList();
        return res;
    }

    private async Task<List<Shelf>> SafeSearch(string q, YtSearchFilter f, int limit, CancellationToken ct)
    {
        try
        {
            return await SearchAsync(q, f, limit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "YouTube Music search ({Filter}) failed for {Query}", f, q);
            return new List<Shelf>();
        }
    }

    /// <summary>Gets search suggestions.</summary>
    /// <param name="query">Partial query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Suggestions.</returns>
    public async Task<List<string>> GetSuggestionsAsync(string query, CancellationToken ct = default)
    {
        using var doc = await PostAsync("music/get_search_suggestions", new JsonObject { ["input"] = query }, null, ct).ConfigureAwait(false);
        var list = new List<string>();
        foreach (var s in doc.RootElement.FindAll("searchSuggestionRenderer"))
        {
            var text = s.Prop("suggestion").Text();
            if (!string.IsNullOrWhiteSpace(text))
            {
                list.Add(text);
            }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
    }

    /// <summary>Gets an artist page.</summary>
    /// <param name="browseId">Artist channel id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The artist.</returns>
    public async Task<ArtistInfo> GetArtistAsync(string browseId, CancellationToken ct = default)
    {
        if (browseId.StartsWith("MPLA", StringComparison.Ordinal))
        {
            browseId = browseId[4..];
        }

        return await Cached("yt:artist:" + browseId, TimeSpan.FromHours(6), async () =>
        {
            using var doc = await BrowseAsync(browseId, null, ct).ConfigureAwait(false);
            return YtParser.ParseArtist(doc.RootElement, browseId);
        }).ConfigureAwait(false);
    }

    /// <summary>Gets an album.</summary>
    /// <param name="browseId">Album browse id (MPREb_...) or OLAK playlist id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The album.</returns>
    public async Task<AlbumInfo> GetAlbumAsync(string browseId, CancellationToken ct = default)
    {
        if (browseId.StartsWith("OLAK", StringComparison.Ordinal))
        {
            var resolved = await ResolveAlbumBrowseIdAsync(browseId, ct).ConfigureAwait(false);
            if (resolved is null)
            {
                var pl = await GetPlaylistAsync(browseId, 500, ct).ConfigureAwait(false);
                return new AlbumInfo { PlaylistId = browseId, Title = pl.Title, Thumbnail = pl.Thumbnail, Tracks = pl.Tracks, Description = pl.Description };
            }

            browseId = resolved;
        }

        return await Cached("yt:album:" + browseId, TimeSpan.FromHours(12), async () =>
        {
            using var doc = await BrowseAsync(browseId, null, ct).ConfigureAwait(false);
            return YtParser.ParseAlbum(doc.RootElement, browseId);
        }).ConfigureAwait(false);
    }

    /// <summary>Gets a playlist with tracks (follows continuations up to <paramref name="limit"/>).</summary>
    /// <param name="playlistId">Playlist id (with or without VL prefix).</param>
    /// <param name="limit">Maximum tracks.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The playlist.</returns>
    public async Task<PlaylistInfo> GetPlaylistAsync(string playlistId, int limit = 1000, CancellationToken ct = default)
    {
        if (playlistId.StartsWith("VL", StringComparison.Ordinal))
        {
            playlistId = playlistId[2..];
        }

        if (playlistId.StartsWith("RD", StringComparison.Ordinal))
        {
            // Radio / mix playlists can't be browsed; use the watch endpoint instead.
            var wp = await GetWatchPlaylistAsync(null, playlistId, false, Math.Min(limit, 100), ct).ConfigureAwait(false);
            return new PlaylistInfo
            {
                Id = playlistId,
                Title = "Mix",
                Tracks = wp.Tracks,
                TrackCount = wp.Tracks.Count,
                Thumbnail = wp.Tracks.FirstOrDefault()?.Thumbnail,
            };
        }

        return await Cached("yt:playlist:" + playlistId + ":" + limit, TimeSpan.FromMinutes(30), async () =>
        {
            var body = new JsonObject { ["browseId"] = "VL" + playlistId };
            using var doc = await PostAsync("browse", body, null, ct).ConfigureAwait(false);
            var (pl, shelf) = YtParser.ParsePlaylist(doc.RootElement, playlistId);
            var token = shelf?.ContinuationToken;
            var legacy = shelf?.LegacyContinuation ?? false;

            // Newer responses put the continuation in the secondary contents rather than the shelf
            token ??= doc.RootElement.FindAll("continuationItemRenderer").Select(c => c.FindFirst("token")?.GetString()).FirstOrDefault(t => t is not null);
            var guard = 0;
            while (token is not null && pl.Tracks.Count < limit && guard++ < 60)
            {
                using var cont = await ContinueAsync("browse", body, token, legacy, ct).ConfigureAwait(false);
                var items = ContinuationItems(cont.RootElement, "musicPlaylistShelfContinuation", out token, out legacy);
                var before = pl.Tracks.Count;
                foreach (var it in items)
                {
                    if (YtParser.ParseTrack(it) is { } t)
                    {
                        pl.Tracks.Add(t);
                    }
                }

                if (pl.Tracks.Count == before)
                {
                    break;
                }
            }

            pl.TrackCount ??= pl.Tracks.Count;
            pl.Duration = pl.Tracks.Sum(t => t.Duration ?? 0);
            return pl;
        }).ConfigureAwait(false);
    }

    /// <summary>Gets a watch playlist ("up next" / radio).</summary>
    /// <param name="videoId">Seed video id.</param>
    /// <param name="playlistId">Playlist id (RDAMVM.. radio, OLAK album, PL.. playlist).</param>
    /// <param name="radio">Whether to request a radio (playlist radio when playlistId given).</param>
    /// <param name="limit">Maximum tracks.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The queue.</returns>
    public async Task<WatchPlaylist> GetWatchPlaylistAsync(string? videoId, string? playlistId = null, bool radio = false, int limit = 50, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["enablePersistentPlaylistPanel"] = true,
            ["isAudioOnly"] = true,
            ["tunerSettingValue"] = "AUTOMIX_SETTING_NORMAL",
        };
        if (videoId is not null)
        {
            body["videoId"] = videoId;
            playlistId ??= "RDAMVM" + videoId;
            if (!radio)
            {
                body["watchEndpointMusicSupportedConfigs"] = new JsonObject
                {
                    ["watchEndpointMusicConfig"] = new JsonObject
                    {
                        ["hasPersistentPlaylistPanel"] = true,
                        ["musicVideoType"] = "MUSIC_VIDEO_TYPE_ATV",
                    },
                };
            }
        }

        if (playlistId is not null)
        {
            body["playlistId"] = playlistId.StartsWith("VL", StringComparison.Ordinal) ? playlistId[2..] : playlistId;
        }

        if (radio)
        {
            body["params"] = "wAEB";
        }

        var key = "yt:watch:" + videoId + ":" + playlistId + ":" + radio + ":" + limit;
        return await Cached(key, TimeSpan.FromMinutes(20), async () =>
        {
            using var doc = await PostAsync("next", body, null, ct).ConfigureAwait(false);
            var wp = YtParser.ParseWatch(doc.RootElement);
            var guard = 0;
            while (wp.Continuation is not null && wp.Tracks.Count < limit && guard++ < 10)
            {
                var token = wp.Continuation;
                using var cont = await ContinueAsync("next", body, token, true, ct, "&type=next").ConfigureAwait(false);
                var more = YtParser.ParseWatch(cont.RootElement);
                var before = wp.Tracks.Count;
                var seen = wp.Tracks.Select(t => t.VideoId).ToHashSet();
                wp.Tracks.AddRange(more.Tracks.Where(t => seen.Add(t.VideoId)));
                wp.Continuation = more.Continuation;
                if (wp.Tracks.Count == before)
                {
                    break;
                }
            }

            return wp;
        }).ConfigureAwait(false);
    }

    /// <summary>Gets the details of a single track via the watch endpoint.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The track or null.</returns>
    public async Task<TrackInfo?> GetTrackAsync(string videoId, CancellationToken ct = default)
    {
        var wp = await GetWatchPlaylistAsync(videoId, null, false, 1, ct).ConfigureAwait(false);
        return wp.Tracks.FirstOrDefault(t => t.VideoId == videoId) ?? wp.Tracks.FirstOrDefault();
    }

    /// <summary>Gets content related to a track ("You might also like", "Recommended playlists", "Similar artists").</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public async Task<List<Shelf>> GetRelatedAsync(string videoId, CancellationToken ct = default)
    {
        return await Cached("yt:related:" + videoId, TimeSpan.FromHours(6), async () =>
        {
            var wp = await GetWatchPlaylistAsync(videoId, null, false, 1, ct).ConfigureAwait(false);
            if (wp.RelatedId is null)
            {
                return new List<Shelf>();
            }

            using var doc = await BrowseAsync(wp.RelatedId, null, ct).ConfigureAwait(false);
            return YtParser.ToShelves(YtParser.FindShelves(doc.RootElement));
        }).ConfigureAwait(false);
    }

    /// <summary>Gets lyrics for a track.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Lyrics or null.</returns>
    public async Task<LyricsInfo?> GetLyricsAsync(string videoId, CancellationToken ct = default)
    {
        var wp = await GetWatchPlaylistAsync(videoId, null, false, 1, ct).ConfigureAwait(false);
        if (wp.LyricsId is null)
        {
            return null;
        }

        using var doc = await BrowseAsync(wp.LyricsId, null, ct).ConfigureAwait(false);
        return YtParser.ParseLyrics(doc.RootElement);
    }

    /// <summary>Gets the (non-personalised) YouTube Music home feed.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public Task<List<Shelf>> GetHomeAsync(CancellationToken ct = default)
        => BrowseShelvesAsync("FEmusic_home", null, TimeSpan.FromHours(3), ct);

    /// <summary>Gets the explore page (new releases, charts, moods).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public Task<List<Shelf>> GetExploreAsync(CancellationToken ct = default)
        => BrowseShelvesAsync("FEmusic_explore", null, TimeSpan.FromHours(3), ct);

    /// <summary>Gets the new releases page.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public Task<List<Shelf>> GetNewReleasesAsync(CancellationToken ct = default)
        => BrowseShelvesAsync("FEmusic_new_releases", null, TimeSpan.FromHours(6), ct);

    /// <summary>Gets the moods &amp; genres categories.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves of category cards.</returns>
    public Task<List<Shelf>> GetMoodsAsync(CancellationToken ct = default)
        => BrowseShelvesAsync("FEmusic_moods_and_genres", null, TimeSpan.FromHours(24), ct);

    /// <summary>Gets playlists for a mood/genre category.</summary>
    /// <param name="parameters">Category params.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public Task<List<Shelf>> GetMoodPlaylistsAsync(string parameters, CancellationToken ct = default)
        => BrowseShelvesAsync("FEmusic_moods_and_genres_category", parameters, TimeSpan.FromHours(12), ct);

    /// <summary>Gets charts for a country.</summary>
    /// <param name="country">ISO country code or ZZ for global.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public async Task<List<Shelf>> GetChartsAsync(string? country, CancellationToken ct = default)
    {
        country = string.IsNullOrEmpty(country) ? Region : country;
        return await Cached("yt:charts:" + country, TimeSpan.FromHours(6), async () =>
        {
            var body = new JsonObject
            {
                ["browseId"] = "FEmusic_charts",
                ["formData"] = new JsonObject { ["selectedValues"] = new JsonArray(country) },
            };
            using var doc = await PostAsync("browse", body, null, ct).ConfigureAwait(false);
            return YtParser.ToShelves(YtParser.FindShelves(doc.RootElement));
        }).ConfigureAwait(false);
    }

    /// <summary>Browses an arbitrary browse id and returns its shelves (used for "more" links).</summary>
    /// <param name="browseId">Browse id.</param>
    /// <param name="parameters">Params.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public Task<List<Shelf>> BrowseAnyAsync(string browseId, string? parameters, CancellationToken ct = default)
        => BrowseShelvesAsync(browseId, parameters, TimeSpan.FromHours(1), ct);

    // ================================================================== internals

    private async Task<List<Shelf>> BrowseShelvesAsync(string browseId, string? parameters, TimeSpan ttl, CancellationToken ct)
    {
        return await Cached("yt:browse:" + browseId + ":" + parameters + ":" + Language + Region, ttl, async () =>
        {
            using var doc = await BrowseAsync(browseId, parameters, ct).ConfigureAwait(false);
            var raw = YtParser.FindShelves(doc.RootElement);
            var shelves = YtParser.ToShelves(raw);

            // home feed: pull one continuation page for more rows
            if (browseId == "FEmusic_home")
            {
                var token = doc.RootElement.FindFirst("sectionListRenderer")?.Nav("continuations", 0)?.FindFirst("continuation")?.GetString();
                if (token is not null)
                {
                    try
                    {
                        using var cont = await ContinueAsync("browse", new JsonObject { ["browseId"] = browseId }, token, true, ct).ConfigureAwait(false);
                        shelves.AddRange(YtParser.ToShelves(YtParser.FindShelves(cont.RootElement)));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogDebug(ex, "Home continuation failed");
                    }
                }
            }

            return shelves;
        }).ConfigureAwait(false);
    }

    private async Task<string?> ResolveAlbumBrowseIdAsync(string audioPlaylistId, CancellationToken ct)
    {
        return await Cached<string?>("yt:olak:" + audioPlaylistId, TimeSpan.FromDays(7), async () =>
        {
            var client = CreateClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, Origin + "/playlist?list=" + Uri.EscapeDataString(audioPlaylistId));
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var m = Regex.Match(html, @"""MPRE[_a-zA-Z0-9]+");
            if (!m.Success)
            {
                m = Regex.Match(Regex.Unescape(html), @"MPRE[_a-zA-Z0-9]+");
                return m.Success ? m.Value : null;
            }

            return m.Value.TrimStart('"');
        }).ConfigureAwait(false);
    }

    private static List<JsonElement> ContinuationItems(JsonElement root, string legacyKey, out string? nextToken, out bool legacy)
    {
        nextToken = null;
        legacy = false;
        var items = new List<JsonElement>();

        var actions = root.Prop("onResponseReceivedActions").Items().ToList();
        foreach (var a in actions)
        {
            var ci = a.Nav("appendContinuationItemsAction", "continuationItems");
            foreach (var it in ci.Items())
            {
                if (it.Prop("continuationItemRenderer") is { } cir)
                {
                    nextToken = cir.FindFirst("token")?.GetString();
                }
                else
                {
                    items.Add(it);
                }
            }
        }

        if (items.Count > 0 || nextToken is not null)
        {
            return items;
        }

        var cc = root.Nav("continuationContents", legacyKey) ?? root.Prop("continuationContents")?.EnumerateObject().Select(p => p.Value).FirstOrDefault();
        if (cc is { } c)
        {
            items.AddRange((c.Prop("contents") ?? c.Prop("items")).Items());
            nextToken = c.Nav("continuations", 0)?.FindFirst("continuation")?.GetString();
            legacy = true;
            if (items.Count > 0 && items[^1].Prop("continuationItemRenderer") is { } last)
            {
                nextToken = last.FindFirst("token")?.GetString();
                legacy = false;
                items.RemoveAt(items.Count - 1);
            }
        }

        return items;
    }

    private Task<JsonDocument> BrowseAsync(string browseId, string? parameters, CancellationToken ct)
    {
        var body = new JsonObject { ["browseId"] = browseId };
        if (!string.IsNullOrEmpty(parameters))
        {
            body["params"] = parameters;
        }

        return PostAsync("browse", body, null, ct);
    }

    private Task<JsonDocument> ContinueAsync(string endpoint, JsonObject originalBody, string token, bool legacy, CancellationToken ct, string extra = "")
    {
        var body = (JsonObject)originalBody.DeepClone();
        if (legacy)
        {
            var enc = Uri.EscapeDataString(token);
            return PostAsync(endpoint, body, "&ctoken=" + enc + "&continuation=" + enc + extra, ct);
        }

        body["continuation"] = token;
        return PostAsync(endpoint, body, null, ct);
    }

    private HttpClient CreateClient()
    {
        var client = _httpClientFactory.CreateClient(nameof(YtMusicClient));
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }

    private async Task<string?> GetVisitorIdAsync(CancellationToken ct)
    {
        if (_visitorId is not null)
        {
            return _visitorId;
        }

        await _visitorLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_visitorId is not null)
            {
                return _visitorId;
            }

            var client = CreateClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, Origin);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            req.Headers.TryAddWithoutValidation("Cookie", "SOCS=CAI");
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var m = Regex.Match(html, "\"VISITOR_DATA\"\\s*:\\s*\"([^\"]+)\"");
            _visitorId = m.Success ? m.Groups[1].Value : string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not obtain YouTube Music visitor id");
            _visitorId = string.Empty;
        }
        finally
        {
            _visitorLock.Release();
        }

        return _visitorId;
    }

    private async Task<JsonDocument> PostAsync(string endpoint, JsonObject body, string? extraQuery, CancellationToken ct)
    {
        body["context"] = new JsonObject
        {
            ["client"] = new JsonObject
            {
                ["clientName"] = "WEB_REMIX",
                ["clientVersion"] = "1." + DateTime.UtcNow.AddDays(-2).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".01.00",
                ["hl"] = Language,
                ["gl"] = Region,
            },
            ["user"] = new JsonObject(),
        };

        var visitor = await GetVisitorIdAsync(ct).ConfigureAwait(false);
        var url = BaseUrl + endpoint + "?prettyPrint=false&alt=json" + (extraQuery ?? string.Empty);

        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var client = CreateClient();
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                req.Headers.TryAddWithoutValidation("Origin", Origin);
                req.Headers.TryAddWithoutValidation("Referer", Origin + "/");
                req.Headers.TryAddWithoutValidation("Cookie", "SOCS=CAI");
                req.Headers.TryAddWithoutValidation("X-Youtube-Client-Name", "67");
                req.Headers.TryAddWithoutValidation("X-Youtube-Client-Version", "1." + DateTime.UtcNow.AddDays(-2).ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".01.00");
                if (!string.IsNullOrEmpty(visitor))
                {
                    req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitor);
                }

                req.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(Language));
                using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
                var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    var msg = doc.RootElement.Str("error", "message") ?? resp.ReasonPhrase;
                    doc.Dispose();
                    if (resp.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
                    {
                        last = new HttpRequestException($"YouTube Music returned {(int)resp.StatusCode}: {msg}");
                        await Task.Delay(500 * (attempt + 1), ct).ConfigureAwait(false);
                        continue;
                    }

                    throw new HttpRequestException($"YouTube Music returned {(int)resp.StatusCode}: {msg}", null, resp.StatusCode);
                }

                return doc;
            }
            catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException { StatusCode: null } && !ct.IsCancellationRequested)
            {
                last = ex;
                await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }

        throw last ?? new HttpRequestException("YouTube Music request failed");
    }

    private async Task<T> Cached<T>(string key, TimeSpan ttl, Func<Task<T>> factory)
    {
        if (_cache.TryGetValue(key, out T? value) && value is not null)
        {
            return value;
        }

        var v = await factory().ConfigureAwait(false);
        if (v is not null)
        {
            _cache.Set(key, v, ttl);
        }

        return v;
    }

    private static string? GetSearchParams(YtSearchFilter filter)
    {
        const string Filtered = "EgWKAQ";
        const string Tail = "AWoMEA4QChADEAQQCRAF";
        return filter switch
        {
            YtSearchFilter.Songs => Filtered + "II" + Tail,
            YtSearchFilter.Videos => Filtered + "IQ" + Tail,
            YtSearchFilter.Albums => Filtered + "IY" + Tail,
            YtSearchFilter.Artists => Filtered + "Ig" + Tail,
            YtSearchFilter.CommunityPlaylists => "EgeKAQQoAEABagwQDhAKEAMQBBAJEAU=",
            YtSearchFilter.FeaturedPlaylists => "EgeKAQQoADgBagwQDhAKEAMQBBAJEAU=",
            _ => null,
        };
    }
}
