using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Import;

/// <summary>A playlist read from an import source.</summary>
public sealed class ParsedPlaylist
{
    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = "Imported playlist";

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the cover image URL.</summary>
    public string? Image { get; set; }

    /// <summary>Gets or sets the source kind (spotify, apple, youtube, text, csv, m3u, itunes-xml, spotify-json).</summary>
    public string Source { get; set; } = "text";

    /// <summary>Gets or sets the tracks.</summary>
    public List<SourceTrack> Tracks { get; set; } = new();

    /// <summary>Gets or sets warnings produced while reading.</summary>
    public List<string> Warnings { get; set; } = new();
}

/// <summary>What to import.</summary>
public sealed class ImportInput
{
    /// <summary>Gets or sets a URL (Spotify / Apple Music / YouTube Music playlist, album or track).</summary>
    public string? Url { get; set; }

    /// <summary>Gets or sets raw file or pasted text content.</summary>
    public string? Content { get; set; }

    /// <summary>Gets or sets the original file name (used to detect the format).</summary>
    public string? FileName { get; set; }

    /// <summary>Gets or sets the line format for plain text: "artist-title" (default) or "title-artist".</summary>
    public string? LineFormat { get; set; }
}

/// <summary>Reads playlists from URLs and exported files.</summary>
public sealed partial class ImportSourceReader
{
    private const string BrowserUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly YtMusicClient _yt;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<ImportSourceReader> _logger;
    private string? _spotifyToken;
    private DateTime _spotifyTokenExpires;

    /// <summary>Initializes a new instance of the <see cref="ImportSourceReader"/> class.</summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="yt">YouTube Music client.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="logger">Logger.</param>
    public ImportSourceReader(IHttpClientFactory httpClientFactory, YtMusicClient yt, ILibraryManager libraryManager, ILogger<ImportSourceReader> logger)
    {
        _httpClientFactory = httpClientFactory;
        _yt = yt;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    [GeneratedRegex(@"open\.spotify\.com/(?:intl-[a-z]{2}/)?(?:embed/)?(playlist|album|track|artist)/([A-Za-z0-9]{10,})|spotify:(playlist|album|track|artist):([A-Za-z0-9]{10,})")]
    private static partial Regex SpotifyUrlRegex();

    [GeneratedRegex(@"music\.apple\.com/([a-z]{2})/(playlist|album|song)/[^/]*/?(pl\.[A-Za-z0-9\-]+|\d+)(?:\?i=(\d+))?")]
    private static partial Regex AppleUrlRegex();

    [GeneratedRegex(@"[?&]list=([A-Za-z0-9_\-]+)")]
    private static partial Regex YtListRegex();

    [GeneratedRegex(@"(?:youtu\.be/|[?&]v=|/shorts/|/embed/)([A-Za-z0-9_\-]{11})")]
    private static partial Regex YtVideoRegex();

    [GeneratedRegex(@"^#EXTINF:\s*(-?\d+)[^,]*,(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExtInfRegex();

    [GeneratedRegex(@"^PT(?:(\d+)H)?(?:(\d+)M)?(?:(\d+(?:\.\d+)?)S)?$")]
    private static partial Regex IsoDurationRegex();

    // ======================================================================== entry

    /// <summary>Reads one or more playlists from the input.</summary>
    /// <param name="input">Input.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Playlists.</returns>
    public async Task<List<ParsedPlaylist>> ReadAsync(ImportInput input, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(input.Url))
        {
            var url = input.Url.Trim();
            if (SpotifyUrlRegex().Match(url) is { Success: true } sm)
            {
                var kind = sm.Groups[1].Success ? sm.Groups[1].Value : sm.Groups[3].Value;
                var id = sm.Groups[2].Success ? sm.Groups[2].Value : sm.Groups[4].Value;
                return new List<ParsedPlaylist> { await ReadSpotifyAsync(kind, id, ct).ConfigureAwait(false) };
            }

            if (AppleUrlRegex().Match(url) is { Success: true })
            {
                return new List<ParsedPlaylist> { await ReadAppleMusicUrlAsync(url, ct).ConfigureAwait(false) };
            }

            if (url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
            {
                return new List<ParsedPlaylist> { await ReadYouTubeAsync(url, ct).ConfigureAwait(false) };
            }

            throw new NotSupportedException("Unrecognised URL. Paste a Spotify, Apple Music or YouTube (Music) playlist/album link.");
        }

        var content = input.Content ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Nothing to import: provide a URL, a file or some text.");
        }

        content = content.TrimStart('\uFEFF');
        var name = string.IsNullOrWhiteSpace(input.FileName) ? "Imported playlist" : Path.GetFileNameWithoutExtension(input.FileName);
        var ext = Path.GetExtension(input.FileName ?? string.Empty).ToLowerInvariant();
        var trimmed = content.TrimStart();

        if (trimmed.StartsWith("<?xml", StringComparison.Ordinal) || trimmed.StartsWith("<plist", StringComparison.Ordinal) || ext == ".xml")
        {
            return ReadITunesXml(content);
        }

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return ReadJson(content, name);
        }

        if (ext is ".m3u" or ".m3u8" || trimmed.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
        {
            return new List<ParsedPlaylist> { await ReadM3uAsync(content, name, ct).ConfigureAwait(false) };
        }

        var firstLine = content.Split('\n', 2)[0];
        if (firstLine.Contains('\t', StringComparison.Ordinal) && Regex.IsMatch(firstLine, @"\b(Name|Title|Track)\b", RegexOptions.IgnoreCase))
        {
            return new List<ParsedPlaylist> { ReadDelimited(content, '\t', name, "apple-text") };
        }

        if (ext == ".csv" || (firstLine.Contains(',', StringComparison.Ordinal) && Regex.IsMatch(firstLine, @"(track|title|song|name).*(artist)|(artist).*(track|title|song|name)", RegexOptions.IgnoreCase)))
        {
            return new List<ParsedPlaylist> { ReadDelimited(content, DetectDelimiter(firstLine), name, "csv") };
        }

        return new List<ParsedPlaylist> { await ReadPlainTextAsync(content, name, input.LineFormat, ct).ConfigureAwait(false) };
    }

    // ======================================================================== Spotify

    private async Task<ParsedPlaylist> ReadSpotifyAsync(string kind, string id, CancellationToken ct)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (!string.IsNullOrWhiteSpace(cfg.SpotifyClientId) && !string.IsNullOrWhiteSpace(cfg.SpotifyClientSecret))
        {
            try
            {
                return await ReadSpotifyApiAsync(kind, id, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Spotify Web API import failed for {Kind} {Id}; falling back to the public embed page", kind, id);
            }
        }

        var pl = await ReadSpotifyEmbedAsync(kind, id, ct).ConfigureAwait(false);
        if (kind == "playlist" && pl.Tracks.Count >= 100)
        {
            pl.Warnings.Add("Spotify's public page lists at most 100 tracks. Add Spotify API credentials in the plugin settings, or import an Exportify CSV / Spotify data export, to import the full playlist.");
        }

        return pl;
    }

    private async Task<string> GetSpotifyTokenAsync(CancellationToken ct)
    {
        if (_spotifyToken is not null && DateTime.UtcNow < _spotifyTokenExpires)
        {
            return _spotifyToken;
        }

        var cfg = Plugin.Instance!.Configuration;
        var client = _httpClientFactory.CreateClient(nameof(ImportSourceReader));
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials" }),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(cfg.SpotifyClientId + ":" + cfg.SpotifyClientSecret)));
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        _spotifyToken = doc.RootElement.GetProperty("access_token").GetString();
        _spotifyTokenExpires = DateTime.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 60);
        return _spotifyToken!;
    }

    private async Task<JsonDocument> SpotifyGetAsync(string url, CancellationToken ct)
    {
        var token = await GetSpotifyTokenAsync(ct).ConfigureAwait(false);
        var client = _httpClientFactory.CreateClient(nameof(ImportSourceReader));
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if ((int)resp.StatusCode == 429 && attempt < 4)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 * (attempt + 1));
                await Task.Delay(wait, ct).ConfigureAwait(false);
                continue;
            }

            resp.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
    }

    private async Task<ParsedPlaylist> ReadSpotifyApiAsync(string kind, string id, CancellationToken ct)
    {
        var pl = new ParsedPlaylist { Source = "spotify" };
        switch (kind)
        {
            case "track":
            {
                using var doc = await SpotifyGetAsync("https://api.spotify.com/v1/tracks/" + id, ct).ConfigureAwait(false);
                var t = SpotifyTrack(doc.RootElement);
                pl.Name = t?.Display ?? "Spotify track";
                if (t is not null)
                {
                    pl.Tracks.Add(t);
                }

                break;
            }

            case "album":
            {
                using var doc = await SpotifyGetAsync("https://api.spotify.com/v1/albums/" + id, ct).ConfigureAwait(false);
                var root = doc.RootElement;
                pl.Name = root.GetProperty("name").GetString() ?? "Spotify album";
                pl.Image = FirstImage(root);
                var albumArtists = root.GetProperty("artists").EnumerateArray().Select(a => a.GetProperty("name").GetString()!).ToList();
                pl.Description = string.Join(", ", albumArtists);
                string? next = "https://api.spotify.com/v1/albums/" + id + "/tracks?limit=50";
                while (next is not null)
                {
                    using var page = await SpotifyGetAsync(next, ct).ConfigureAwait(false);
                    foreach (var it in page.RootElement.GetProperty("items").EnumerateArray())
                    {
                        if (SpotifyTrack(it) is { } t)
                        {
                            t.Album = pl.Name;
                            pl.Tracks.Add(t);
                        }
                    }

                    next = page.RootElement.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                }

                break;
            }

            case "artist":
            {
                using var doc = await SpotifyGetAsync("https://api.spotify.com/v1/artists/" + id + "/top-tracks?market=" + Plugin.Instance!.Configuration.Region, ct).ConfigureAwait(false);
                pl.Name = "Top tracks";
                foreach (var it in doc.RootElement.GetProperty("tracks").EnumerateArray())
                {
                    if (SpotifyTrack(it) is { } t)
                    {
                        pl.Tracks.Add(t);
                    }
                }

                if (pl.Tracks.Count > 0)
                {
                    pl.Name = pl.Tracks[0].Artists.FirstOrDefault() + " – top tracks";
                }

                break;
            }

            default:
            {
                using var doc = await SpotifyGetAsync("https://api.spotify.com/v1/playlists/" + id + "?fields=name,description,images,owner(display_name)", ct).ConfigureAwait(false);
                var root = doc.RootElement;
                pl.Name = root.GetProperty("name").GetString() ?? "Spotify playlist";
                pl.Description = root.TryGetProperty("description", out var d) ? StripHtml(d.GetString()) : null;
                pl.Image = FirstImage(root);
                string? next = "https://api.spotify.com/v1/playlists/" + id + "/tracks?limit=100&fields=next,items(track(name,duration_ms,type,artists(name),album(name),external_ids))";
                while (next is not null)
                {
                    using var page = await SpotifyGetAsync(next, ct).ConfigureAwait(false);
                    foreach (var it in page.RootElement.GetProperty("items").EnumerateArray())
                    {
                        if (it.TryGetProperty("track", out var tr) && tr.ValueKind == JsonValueKind.Object && SpotifyTrack(tr) is { } t)
                        {
                            pl.Tracks.Add(t);
                        }
                    }

                    next = page.RootElement.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                }

                break;
            }
        }

        return pl;
    }

    private static SourceTrack? SpotifyTrack(JsonElement t)
    {
        if (t.TryGetProperty("type", out var type) && type.GetString() == "episode")
        {
            return null;
        }

        var name = t.TryGetProperty("name", out var n) ? n.GetString() : null;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var st = new SourceTrack { Title = name };
        if (t.TryGetProperty("artists", out var artists))
        {
            st.Artists = artists.EnumerateArray().Select(a => a.TryGetProperty("name", out var an) ? an.GetString() : null).Where(a => a is not null).Cast<string>().ToList();
        }

        if (t.TryGetProperty("album", out var album) && album.TryGetProperty("name", out var aln))
        {
            st.Album = aln.GetString();
        }

        if (t.TryGetProperty("duration_ms", out var dur) && dur.ValueKind == JsonValueKind.Number)
        {
            st.Duration = (int)Math.Round(dur.GetDouble() / 1000);
        }

        if (t.TryGetProperty("external_ids", out var ext) && ext.TryGetProperty("isrc", out var isrc))
        {
            st.Isrc = isrc.GetString();
        }

        return st;
    }

    private static string? FirstImage(JsonElement root)
        => root.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Array && imgs.GetArrayLength() > 0
            ? imgs[0].GetProperty("url").GetString()
            : null;

    private async Task<ParsedPlaylist> ReadSpotifyEmbedAsync(string kind, string id, CancellationToken ct)
    {
        var html = await GetHtmlAsync($"https://open.spotify.com/embed/{kind}/{id}", ct).ConfigureAwait(false);
        var json = ExtractScriptJson(html, "__NEXT_DATA__")
                   ?? throw new InvalidOperationException("Could not read the Spotify page. The playlist may be private, or Spotify changed its page format; try a CSV export (e.g. Exportify) instead.");
        using var doc = JsonDocument.Parse(json);
        var entity = doc.RootElement.FindFirst("entity") ?? throw new InvalidOperationException("Spotify page did not contain playlist data.");
        var pl = new ParsedPlaylist
        {
            Source = "spotify",
            Name = entity.Str("name") ?? entity.Str("title") ?? "Spotify " + kind,
            Description = entity.Str("subtitle"),
            Image = entity.Nav("coverArt", "sources", 0)?.Str("url") ?? entity.Nav("visualIdentity", "image", 0)?.Str("url"),
        };

        var list = entity.Prop("trackList");
        if (list is { ValueKind: JsonValueKind.Array })
        {
            foreach (var t in list.Value.EnumerateArray())
            {
                var title = t.Str("title");
                if (string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                pl.Tracks.Add(new SourceTrack
                {
                    Title = title,
                    Artists = SplitArtistString(t.Str("subtitle")),
                    Duration = t.Prop("duration") is { ValueKind: JsonValueKind.Number } d ? (int)Math.Round(d.GetDouble() / 1000) : null,
                    Album = kind == "album" ? pl.Name : null,
                });
            }
        }
        else if (kind == "track")
        {
            pl.Tracks.Add(new SourceTrack
            {
                Title = pl.Name,
                Artists = entity.Prop("artists").Items().Select(a => a.Str("name")).Where(a => a is not null).Cast<string>().ToList() is { Count: > 0 } arts ? arts : SplitArtistString(entity.Str("subtitle")),
                Duration = entity.Prop("duration") is { ValueKind: JsonValueKind.Number } d ? (int)Math.Round(d.GetDouble() / 1000) : null,
            });
        }

        return pl;
    }

    // ======================================================================== Apple Music

    private async Task<ParsedPlaylist> ReadAppleMusicUrlAsync(string url, CancellationToken ct)
    {
        var html = await GetHtmlAsync(url, ct).ConfigureAwait(false);
        var pl = new ParsedPlaylist { Source = "apple" };
        pl.Name = Regex.Match(html, "<meta\\s+property=\"og:title\"\\s+content=\"([^\"]*)\"").Groups[1].Value is { Length: > 0 } t ? System.Net.WebUtility.HtmlDecode(t) : "Apple Music playlist";
        pl.Name = Regex.Replace(pl.Name, @"\s+(on|in) Apple Music$", string.Empty);
        pl.Image = Regex.Match(html, "<meta\\s+property=\"og:image\"\\s+content=\"([^\"]*)\"").Groups[1].Value is { Length: > 0 } img ? img : null;
        pl.Description = Regex.Match(html, "<meta\\s+name=\"description\"\\s+content=\"([^\"]*)\"").Groups[1].Value is { Length: > 0 } desc ? System.Net.WebUtility.HtmlDecode(desc) : null;

        var json = ExtractScriptJson(html, "serialized-server-data");
        if (json is not null)
        {
            using var doc = JsonDocument.Parse(json);
            var seen = new HashSet<string>();
            foreach (var node in WalkObjects(doc.RootElement))
            {
                var title = node.Str("title");
                var artist = node.Str("artistName");
                if (title is null || artist is null)
                {
                    continue;
                }

                // only track lockups have a duration (album/playlist cards don't)
                var dur = node.Prop("duration") is { ValueKind: JsonValueKind.Number } d ? (int?)Math.Round(d.GetDouble() / 1000) : null;
                if (dur is null && node.Prop("trackNumber") is null)
                {
                    continue;
                }

                var key = node.Str("id") ?? node.FindFirst("adamId")?.ToString() ?? (artist + "|" + title + "|" + dur);
                if (!seen.Add(key))
                {
                    continue;
                }

                pl.Tracks.Add(new SourceTrack
                {
                    Title = title,
                    Artists = SplitArtistString(artist),
                    Duration = dur,
                    Album = node.Str("albumName") ?? node.Nav("tertiaryLinks", 0)?.Str("title"),
                });
            }
        }

        if (pl.Tracks.Count == 0)
        {
            // fall back to schema.org JSON-LD
            foreach (Match m in Regex.Matches(html, "<script[^>]+type=\"application/ld\\+json\"[^>]*>(.*?)</script>", RegexOptions.Singleline))
            {
                try
                {
                    using var ld = JsonDocument.Parse(m.Groups[1].Value);
                    foreach (var tr in ld.RootElement.FindAll("track").SelectMany(x => x.ValueKind == JsonValueKind.Array ? x.EnumerateArray().ToArray() : new[] { x }))
                    {
                        var name = tr.Str("name");
                        if (name is null)
                        {
                            continue;
                        }

                        pl.Tracks.Add(new SourceTrack
                        {
                            Title = name,
                            Artists = SplitArtistString(tr.Nav("byArtist")?.Str("name") ?? tr.Nav("byArtist", 0)?.Str("name") ?? tr.Nav("audio", "byArtist")?.Str("name")),
                            Duration = ParseIsoDuration(tr.Str("duration")),
                        });
                    }
                }
                catch (JsonException)
                {
                }
            }
        }

        if (pl.Tracks.Count == 0)
        {
            throw new InvalidOperationException("No tracks found on the Apple Music page. Make sure the playlist is public, or export it from the Music app (File › Library › Export Playlist…) and import the file instead.");
        }

        if (pl.Tracks.Count >= 100 && url.Contains("/playlist/", StringComparison.Ordinal))
        {
            pl.Warnings.Add("Apple Music's public page may list only the first 100–300 tracks. For very large playlists export them from the Music app and import the .txt/.xml file.");
        }

        return pl;
    }

    private static List<ParsedPlaylist> ReadITunesXml(string content)
    {
        var doc = XDocument.Parse(content, LoadOptions.None);
        var rootDict = doc.Root?.Element("dict") ?? throw new InvalidOperationException("Not a valid iTunes/Music library XML file.");
        var root = ParsePlistDict(rootDict);
        var tracks = new Dictionary<string, SourceTrack>();
        if (root.TryGetValue("Tracks", out var tObj) && tObj is Dictionary<string, object?> tdict)
        {
            foreach (var (key, value) in tdict)
            {
                if (value is not Dictionary<string, object?> t)
                {
                    continue;
                }

                var name = t.GetValueOrDefault("Name") as string;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                tracks[key] = new SourceTrack
                {
                    Title = name,
                    Artists = SplitArtistString(t.GetValueOrDefault("Artist") as string ?? t.GetValueOrDefault("Album Artist") as string),
                    Album = t.GetValueOrDefault("Album") as string,
                    Duration = t.GetValueOrDefault("Total Time") is long ms ? (int)(ms / 1000) : null,
                };
            }
        }

        var result = new List<ParsedPlaylist>();
        if (root.TryGetValue("Playlists", out var pObj) && pObj is List<object?> plist)
        {
            foreach (var p in plist.OfType<Dictionary<string, object?>>())
            {
                if (p.ContainsKey("Master") || p.ContainsKey("Distinguished Kind") || p.ContainsKey("Folder"))
                {
                    continue;
                }

                var pl = new ParsedPlaylist { Source = "itunes-xml", Name = p.GetValueOrDefault("Name") as string ?? "Playlist", Description = p.GetValueOrDefault("Description") as string };
                if (p.GetValueOrDefault("Playlist Items") is List<object?> items)
                {
                    foreach (var it in items.OfType<Dictionary<string, object?>>())
                    {
                        var id = it.GetValueOrDefault("Track ID")?.ToString();
                        if (id is not null && tracks.TryGetValue(id, out var t))
                        {
                            pl.Tracks.Add(t);
                        }
                    }
                }

                if (pl.Tracks.Count > 0)
                {
                    result.Add(pl);
                }
            }
        }

        if (result.Count == 0 && tracks.Count > 0)
        {
            result.Add(new ParsedPlaylist { Source = "itunes-xml", Name = "Music library", Tracks = tracks.Values.ToList() });
        }

        return result;
    }

    private static Dictionary<string, object?> ParsePlistDict(XElement dict)
    {
        var res = new Dictionary<string, object?>();
        string? key = null;
        foreach (var el in dict.Elements())
        {
            if (el.Name.LocalName == "key")
            {
                key = el.Value;
                continue;
            }

            if (key is null)
            {
                continue;
            }

            res[key] = ParsePlistValue(el);
            key = null;
        }

        return res;
    }

    private static object? ParsePlistValue(XElement el) => el.Name.LocalName switch
    {
        "dict" => ParsePlistDict(el),
        "array" => el.Elements().Select(ParsePlistValue).ToList(),
        "integer" => long.TryParse(el.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null,
        "true" => true,
        "false" => false,
        _ => el.Value,
    };

    // ======================================================================== YouTube

    private async Task<ParsedPlaylist> ReadYouTubeAsync(string url, CancellationToken ct)
    {
        var list = YtListRegex().Match(url);
        if (list.Success && !list.Groups[1].Value.StartsWith("RD", StringComparison.Ordinal))
        {
            var p = await _yt.GetPlaylistAsync(list.Groups[1].Value, 5000, ct).ConfigureAwait(false);
            return new ParsedPlaylist
            {
                Source = "youtube",
                Name = string.IsNullOrWhiteSpace(p.Title) ? "YouTube playlist" : p.Title,
                Description = p.Description,
                Image = p.Thumbnail,
                Tracks = p.Tracks.Select(t => new SourceTrack
                {
                    Title = t.Title,
                    Artists = t.Artists.Select(a => a.Name).ToList(),
                    Album = t.Album?.Name,
                    Duration = t.Duration,
                    VideoId = t.VideoId,
                }).ToList(),
            };
        }

        var v = YtVideoRegex().Match(url);
        if (v.Success)
        {
            return new ParsedPlaylist { Source = "youtube", Name = "YouTube track", Tracks = { new SourceTrack { VideoId = v.Groups[1].Value } } };
        }

        throw new NotSupportedException("Unrecognised YouTube URL.");
    }

    // ======================================================================== text formats

    private static List<ParsedPlaylist> ReadJson(string content, string name)
    {
        using var doc = JsonDocument.Parse(content);
        var root = doc.RootElement;
        var result = new List<ParsedPlaylist>();

        // Spotify account data export: Playlist1.json
        if (root.Prop("playlists") is { ValueKind: JsonValueKind.Array } pls)
        {
            foreach (var p in pls.EnumerateArray())
            {
                var pl = new ParsedPlaylist { Source = "spotify-json", Name = p.Str("name") ?? "Spotify playlist", Description = p.Str("description") };
                foreach (var it in p.Prop("items").Items())
                {
                    var tr = it.Prop("track");
                    if (tr is not { ValueKind: JsonValueKind.Object } t)
                    {
                        continue;
                    }

                    var title = t.Str("trackName");
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        continue;
                    }

                    pl.Tracks.Add(new SourceTrack { Title = title, Artists = SplitArtistString(t.Str("artistName")), Album = t.Str("albumName") });
                }

                if (pl.Tracks.Count > 0)
                {
                    result.Add(pl);
                }
            }

            return result;
        }

        // Spotify YourLibrary.json
        if (root.Prop("tracks") is { ValueKind: JsonValueKind.Array } lib && lib.GetArrayLength() > 0 && lib[0].Prop("track") is { ValueKind: JsonValueKind.String })
        {
            var pl = new ParsedPlaylist { Source = "spotify-json", Name = "Spotify liked songs" };
            foreach (var t in lib.EnumerateArray())
            {
                pl.Tracks.Add(new SourceTrack { Title = t.Str("track") ?? string.Empty, Artists = SplitArtistString(t.Str("artist")), Album = t.Str("album") });
            }

            result.Add(pl);
            return result;
        }

        // generic: array (or {tracks:[...]}) of objects with title/name + artist
        var arr = root.ValueKind == JsonValueKind.Array ? root : root.Prop("tracks") ?? root.Prop("items") ?? root.Prop("songs");
        var generic = new ParsedPlaylist { Source = "json", Name = root.Str("name") ?? root.Str("title") ?? name };
        foreach (var it in arr.Items())
        {
            if (it.ValueKind == JsonValueKind.String)
            {
                var (a, ti) = SplitLine(it.GetString()!, "artist-title");
                generic.Tracks.Add(new SourceTrack { Title = ti, Artists = SplitArtistString(a) });
                continue;
            }

            var obj = it.Prop("track") is { ValueKind: JsonValueKind.Object } inner ? inner : it;
            var title = obj.Str("title") ?? obj.Str("name") ?? obj.Str("trackName") ?? obj.Str("track") ?? obj.Str("song");
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            var artistEl = obj.Prop("artists") ?? obj.Prop("artist") ?? obj.Prop("artistName");
            List<string> artists = artistEl switch
            {
                { ValueKind: JsonValueKind.Array } aa => aa.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.Str("name")).Where(x => x is not null).Cast<string>().ToList(),
                { ValueKind: JsonValueKind.String } s => SplitArtistString(s.GetString()),
                { ValueKind: JsonValueKind.Object } o => SplitArtistString(o.Str("name")),
                _ => new List<string>(),
            };
            generic.Tracks.Add(new SourceTrack
            {
                Title = title,
                Artists = artists,
                Album = obj.Str("album") ?? obj.Nav("album", "name")?.GetString(),
                Isrc = obj.Str("isrc"),
                VideoId = obj.Str("videoId"),
                Duration = obj.Prop("duration") is { ValueKind: JsonValueKind.Number } d ? (int)(d.GetDouble() > 10000 ? d.GetDouble() / 1000 : d.GetDouble()) : null,
            });
        }

        if (generic.Tracks.Count == 0)
        {
            throw new InvalidOperationException("Unrecognised JSON format.");
        }

        result.Add(generic);
        return result;
    }

    private async Task<ParsedPlaylist> ReadM3uAsync(string content, string name, CancellationToken ct)
    {
        var pl = new ParsedPlaylist { Source = "m3u", Name = name };
        int? pendingDuration = null;
        string? pendingTitle = null;
        foreach (var raw in content.Split('\n'))
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("#PLAYLIST:", StringComparison.OrdinalIgnoreCase))
            {
                pl.Name = line[10..].Trim();
                continue;
            }

            var m = ExtInfRegex().Match(line);
            if (m.Success)
            {
                pendingDuration = int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : null;
                pendingTitle = m.Groups[2].Value.Trim();
                continue;
            }

            if (line.StartsWith('#'))
            {
                continue;
            }

            var st = new SourceTrack { Duration = pendingDuration };
            var yt = YtVideoRegex().Match(line);
            if (yt.Success)
            {
                st.VideoId = yt.Groups[1].Value;
            }
            else if (!line.Contains("://", StringComparison.Ordinal))
            {
                // a file path — try the library directly
                var item = _libraryManager.FindByPath(line, false);
                if (item is not null)
                {
                    st.ItemId = item.Id;
                }
            }

            if (pendingTitle is not null)
            {
                var (artist, title) = SplitLine(pendingTitle, "artist-title");
                st.Title = title;
                st.Artists = SplitArtistString(artist);
            }
            else if (st.VideoId is null && st.ItemId is null)
            {
                var file = Path.GetFileNameWithoutExtension(line.Replace('\\', '/').Split('/').Last());
                file = Regex.Replace(file, @"^\d+[\s.\-_]+", string.Empty);
                var (artist, title) = SplitLine(file, "artist-title");
                st.Title = title;
                st.Artists = SplitArtistString(artist);
            }

            pl.Tracks.Add(st);
            pendingDuration = null;
            pendingTitle = null;
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return pl;
    }

    private static ParsedPlaylist ReadDelimited(string content, char delim, string name, string source)
    {
        var rows = ParseDelimited(content, delim);
        if (rows.Count < 2)
        {
            throw new InvalidOperationException("The file has no data rows.");
        }

        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names)
        {
            foreach (var n in names)
            {
                var i = header.FindIndex(h => h == n);
                if (i >= 0)
                {
                    return i;
                }
            }

            foreach (var n in names)
            {
                var i = header.FindIndex(h => h.Contains(n, StringComparison.Ordinal));
                if (i >= 0)
                {
                    return i;
                }
            }

            return -1;
        }

        var titleCol = Col("track name", "title", "name", "song", "track", "song name");
        var artistCol = Col("artist name(s)", "artist name", "artists", "artist", "album artist");
        var albumCol = Col("album name", "album");
        var durCol = Col("duration (ms)", "duration_ms", "time", "duration", "length");
        var isrcCol = Col("isrc");
        var playlistCol = Col("playlist name", "playlist");
        var urlCol = Col("url", "link", "youtube", "uri");
        if (titleCol < 0)
        {
            throw new InvalidOperationException("Couldn't find a title column in the file header.");
        }

        var byPlaylist = new Dictionary<string, ParsedPlaylist>();
        var pl = new ParsedPlaylist { Source = source, Name = name };
        foreach (var r in rows.Skip(1))
        {
            string Get(int i) => i >= 0 && i < r.Count ? r[i].Trim() : string.Empty;
            var title = Get(titleCol);
            if (title.Length == 0)
            {
                continue;
            }

            var st = new SourceTrack
            {
                Title = title,
                Artists = SplitArtistString(Get(artistCol).Replace(";", ",", StringComparison.Ordinal)),
                Album = Get(albumCol) is { Length: > 0 } a ? a : null,
                Isrc = Get(isrcCol) is { Length: > 0 } i ? i : null,
            };
            var dur = Get(durCol);
            if (dur.Length > 0)
            {
                if (dur.Contains(':', StringComparison.Ordinal))
                {
                    st.Duration = YtJson.ParseDuration(dur);
                }
                else if (double.TryParse(dur, NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
                {
                    st.Duration = (int)Math.Round(header[durCol].Contains("ms", StringComparison.Ordinal) || dv > 20000 ? dv / 1000 : dv);
                }
            }

            if (Get(urlCol) is { Length: > 0 } u && YtVideoRegex().Match(u) is { Success: true } vm)
            {
                st.VideoId = vm.Groups[1].Value;
            }

            var target = pl;
            if (playlistCol >= 0 && Get(playlistCol) is { Length: > 0 } pn)
            {
                if (!byPlaylist.TryGetValue(pn, out target!))
                {
                    target = byPlaylist[pn] = new ParsedPlaylist { Source = source, Name = pn };
                }
            }

            target.Tracks.Add(st);
        }

        if (byPlaylist.Count == 1 && pl.Tracks.Count == 0)
        {
            return byPlaylist.Values.First();
        }

        if (byPlaylist.Count > 0)
        {
            // multiple playlists in one CSV: merge into one but keep the first playlist's name; callers
            // that want them separate can split the file. (Most exports contain a single playlist.)
            var merged = new ParsedPlaylist { Source = source, Name = byPlaylist.Keys.First() };
            merged.Tracks.AddRange(pl.Tracks);
            foreach (var p in byPlaylist.Values)
            {
                merged.Tracks.AddRange(p.Tracks);
            }

            merged.Warnings.Add($"The file contained {byPlaylist.Count} playlists; they were combined.");
            return merged;
        }

        return pl;
    }

    private async Task<ParsedPlaylist> ReadPlainTextAsync(string content, string name, string? lineFormat, CancellationToken ct)
    {
        var pl = new ParsedPlaylist { Source = "text", Name = name };
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            // numbered lists: "1. Artist - Title" / "01) ..."
            line = Regex.Replace(line, @"^\d{1,4}[\.\)]\s+", string.Empty);

            var yt = YtVideoRegex().Match(line);
            if (line.Contains("youtu", StringComparison.OrdinalIgnoreCase) && yt.Success)
            {
                pl.Tracks.Add(new SourceTrack { VideoId = yt.Groups[1].Value });
                continue;
            }

            var sp = SpotifyUrlRegex().Match(line);
            if (sp.Success)
            {
                var kind = sp.Groups[1].Success ? sp.Groups[1].Value : sp.Groups[3].Value;
                var id = sp.Groups[2].Success ? sp.Groups[2].Value : sp.Groups[4].Value;
                try
                {
                    var sub = await ReadSpotifyAsync(kind, id, ct).ConfigureAwait(false);
                    pl.Tracks.AddRange(sub.Tracks);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    pl.Warnings.Add("Could not read " + line + ": " + ex.Message);
                }

                continue;
            }

            // trailing duration "(3:45)" or "[3:45]"
            int? dur = null;
            var dm = Regex.Match(line, @"[\(\[]?(\d{1,2}:\d{2})[\)\]]?\s*$");
            if (dm.Success && dm.Index > 0)
            {
                dur = YtJson.ParseDuration(dm.Groups[1].Value);
                line = line[..dm.Index].Trim();
            }

            var (artist, title) = SplitLine(line, lineFormat ?? "artist-title");
            pl.Tracks.Add(new SourceTrack { Title = title, Artists = SplitArtistString(artist), Duration = dur });
        }

        return pl;
    }

    // ======================================================================== helpers

    /// <summary>Splits a line like "Artist - Title", "Title by Artist" or "Title\tArtist".</summary>
    /// <param name="line">Line.</param>
    /// <param name="format">"artist-title", "title-artist" or "title" (title only).</param>
    /// <returns>Artist and title.</returns>
    public static (string? Artist, string Title) SplitLine(string line, string format)
    {
        if (format == "title")
        {
            return (null, line.Trim());
        }

        if (line.Contains('\t', StringComparison.Ordinal))
        {
            var p = line.Split('\t', 2);
            return format == "title-artist" ? (p[1].Trim(), p[0].Trim()) : (p[0].Trim(), p[1].Trim());
        }

        foreach (var sep in new[] { " - ", " – ", " — ", " | ", " -- " })
        {
            var idx = line.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0)
            {
                var a = line[..idx].Trim();
                var b = line[(idx + sep.Length)..].Trim();
                return format == "title-artist" ? (b, a) : (a, b);
            }
        }

        var by = Regex.Match(line, @"^(.+?)\s+by\s+(.+)$", RegexOptions.IgnoreCase);
        if (by.Success)
        {
            return (by.Groups[2].Value.Trim(), by.Groups[1].Value.Trim());
        }

        return (null, line.Trim());
    }

    private static List<string> SplitArtistString(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return new List<string>();
        }

        // keep well-known "A & B" act names intact by only splitting on commas/semicolons and "feat."
        return Regex.Split(s, @"\s*(?:,|;|\bfeat\.?\s|\bft\.?\s|\bfeaturing\s)\s*", RegexOptions.IgnoreCase)
            .Select(a => a.Trim())
            .Where(a => a.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static char DetectDelimiter(string header)
    {
        var counts = new[] { ',', ';', '\t', '|' }.Select(c => (c, header.Count(x => x == c))).OrderByDescending(x => x.Item2).First();
        return counts.Item2 > 0 ? counts.c : ',';
    }

    private static List<List<string>> ParseDelimited(string content, char delim)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"' && field.Length == 0)
            {
                inQuotes = true;
            }
            else if (c == delim)
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(field.ToString());
                field.Clear();
                if (row.Any(f => f.Length > 0))
                {
                    rows.Add(row);
                }

                row = new List<string>();
            }
            else
            {
                field.Append(c);
            }
        }

        row.Add(field.ToString());
        if (row.Any(f => f.Length > 0))
        {
            rows.Add(row);
        }

        return rows;
    }

    private async Task<string> GetHtmlAsync(string url, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient(nameof(ImportSourceReader));
        client.Timeout = TimeSpan.FromSeconds(30);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
        req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{url} returned {(int)resp.StatusCode}. Is the playlist public?");
        }

        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static string? ExtractScriptJson(string html, string id)
    {
        var m = Regex.Match(html, "<script[^>]*id=\"" + Regex.Escape(id) + "\"[^>]*>(.*?)</script>", RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static IEnumerable<JsonElement> WalkObjects(JsonElement root)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(root);
        var ordered = new List<JsonElement>();
        while (stack.Count > 0)
        {
            var el = stack.Pop();
            if (el.ValueKind == JsonValueKind.Object)
            {
                ordered.Add(el);
                var children = el.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind is JsonValueKind.Object or JsonValueKind.Array).ToList();
                for (var i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push(children[i]);
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                var children = el.EnumerateArray().ToList();
                for (var i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push(children[i]);
                }
            }
        }

        return ordered;
    }

    private static int? ParseIsoDuration(string? s)
    {
        if (s is null)
        {
            return null;
        }

        var m = IsoDurationRegex().Match(s);
        if (!m.Success)
        {
            return null;
        }

        double total = 0;
        if (m.Groups[1].Success)
        {
            total += int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600;
        }

        if (m.Groups[2].Success)
        {
            total += int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60;
        }

        if (m.Groups[3].Success)
        {
            total += double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        }

        return (int)Math.Round(total);
    }

    private static string? StripHtml(string? s) => s is null ? null : System.Net.WebUtility.HtmlDecode(Regex.Replace(s, "<[^>]+>", string.Empty));
}
