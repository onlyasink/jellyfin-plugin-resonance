using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Resonance.Models;

namespace Jellyfin.Plugin.Resonance.YouTubeMusic;

/// <summary>A shelf found in a raw InnerTube response, before item parsing.</summary>
internal sealed class RawShelf
{
    public string Kind { get; set; } = string.Empty;

    public string? Title { get; set; }

    public string? Subtitle { get; set; }

    public List<JsonElement> Items { get; set; } = new();

    public string? MoreBrowseId { get; set; }

    public string? MoreParams { get; set; }

    public string? ContinuationToken { get; set; }

    public bool LegacyContinuation { get; set; }

    public JsonElement Element { get; set; }
}

/// <summary>
/// Parses YouTube Music InnerTube responses. Rather than following fixed paths, the parser
/// locates known renderer types anywhere in the tree and extracts fields defensively.
/// </summary>
internal static partial class YtParser
{
    private const string Mrlir = "musicResponsiveListItemRenderer";
    private const string Mtrir = "musicTwoRowItemRenderer";
    private const string Ppvr = "playlistPanelVideoRenderer";
    private const string Ppvwr = "playlistPanelVideoWrapperRenderer";
    private const string Mmrlir = "musicMultiRowListItemRenderer";
    private const string Mnbr = "musicNavigationButtonRenderer";

    private static readonly HashSet<string> ShelfKeys = new(StringComparer.Ordinal)
    {
        "musicShelfRenderer",
        "musicCarouselShelfRenderer",
        "musicImmersiveCarouselShelfRenderer",
        "musicPlaylistShelfRenderer",
        "gridRenderer",
        "musicCardShelfRenderer",
    };

    private static readonly HashSet<string> TypeSpecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Song", "Video", "Album", "Single", "EP", "Artist", "Playlist", "Episode", "Podcast", "Profile", "Station", "Audiobook",
    };

    private static readonly HashSet<string> Separators = new(StringComparer.Ordinal)
    {
        "•", "&", ",", "·", "and", "x", "X", "|", "-",
    };

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"^[\d.,]+\s*[KMBkmb]?\s*(views?|plays?|listeners?|subscribers?|monthly)", RegexOptions.IgnoreCase)]
    private static partial Regex ViewsRegex();

    // ------------------------------------------------------------------ shelves

    /// <summary>Finds all shelves in document order (does not descend into shelves).</summary>
    public static List<RawShelf> FindShelves(JsonElement root)
    {
        var result = new List<RawShelf>();
        Walk(root, 0);
        return result;

        void Walk(JsonElement el, int depth)
        {
            if (depth > 60)
            {
                return;
            }

            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in el.EnumerateObject())
                {
                    if (ShelfKeys.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.Object)
                    {
                        result.Add(ToRawShelf(p.Name, p.Value));
                        continue;
                    }

                    if (p.NameEquals("header") || p.NameEquals("frameworkUpdates") || p.NameEquals("responseContext"))
                    {
                        continue;
                    }

                    if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        Walk(p.Value, depth + 1);
                    }
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var i in el.EnumerateArray())
                {
                    Walk(i, depth + 1);
                }
            }
        }
    }

    private static RawShelf ToRawShelf(string kind, JsonElement s)
    {
        var shelf = new RawShelf { Kind = kind, Element = s };
        JsonElement? items = s.Prop("contents") ?? s.Prop("items");
        shelf.Items = items.Items().ToList();

        var carouselHeader = s.Nav("header", "musicCarouselShelfBasicHeaderRenderer");
        if (carouselHeader is { } ch)
        {
            shelf.Title = ch.Prop("title").Text();
            shelf.Subtitle = ch.Prop("strapline").Text();
            var more = ch.Nav("moreContentButton", "buttonRenderer", "navigationEndpoint", "browseEndpoint")
                       ?? ch.Nav("title", "runs", 0, "navigationEndpoint", "browseEndpoint");
            if (more is { } m)
            {
                shelf.MoreBrowseId = m.Str("browseId");
                shelf.MoreParams = m.Str("params");
            }
        }
        else if (s.Nav("header", "gridHeaderRenderer") is { } gh)
        {
            shelf.Title = gh.Prop("title").Text();
        }
        else if (kind == "musicCardShelfRenderer")
        {
            shelf.Title = s.Nav("header", "musicCardShelfHeaderBasicRenderer", "title").Text() ?? "Top result";
        }
        else
        {
            shelf.Title = s.Prop("title").Text();
        }

        if (s.Nav("bottomEndpoint", "browseEndpoint") is { } be)
        {
            shelf.MoreBrowseId ??= be.Str("browseId");
            shelf.MoreParams ??= be.Str("params");
        }

        // continuation tokens (2025 style: last item is a continuationItemRenderer)
        var last = shelf.Items.Count > 0 ? shelf.Items[^1] : (JsonElement?)null;
        if (last is { } l && l.Prop("continuationItemRenderer") is { } cir)
        {
            shelf.ContinuationToken = cir.FindFirst("token")?.GetString();
            shelf.Items.RemoveAt(shelf.Items.Count - 1);
        }
        else if (s.Nav("continuations", 0) is { } cont)
        {
            shelf.ContinuationToken = cont.FindFirst("continuation")?.GetString();
            shelf.LegacyContinuation = true;
        }

        return shelf;
    }

    /// <summary>Converts raw shelves into card shelves.</summary>
    public static List<Shelf> ToShelves(IEnumerable<RawShelf> raw)
    {
        var list = new List<Shelf>();
        foreach (var r in raw)
        {
            var shelf = new Shelf
            {
                Title = r.Title ?? string.Empty,
                Subtitle = r.Subtitle,
                MoreId = r.MoreBrowseId,
                MoreParams = r.MoreParams,
            };

            if (r.Kind == "musicCardShelfRenderer")
            {
                if (ParseCardShelf(r.Element) is { } top)
                {
                    shelf.Items.Add(top);
                }
            }

            foreach (var it in r.Items)
            {
                var card = ParseCard(it);
                if (card is not null)
                {
                    shelf.Items.Add(card);
                }
            }

            if (shelf.Items.Count == 0)
            {
                continue;
            }

            var songs = shelf.Items.Count(i => i.Type is "song" or "video");
            shelf.Layout = r.Kind == "musicShelfRenderer" || r.Kind == "musicPlaylistShelfRenderer" || (songs == shelf.Items.Count && r.Items.Count > 0 && r.Items[0].Prop(Mrlir) is not null)
                ? "list"
                : shelf.Items.All(i => i.Type == "category") ? "chips" : "cards";
            list.Add(shelf);
        }

        return list;
    }

    // ------------------------------------------------------------------ items

    /// <summary>Parses any supported item renderer wrapper into a card.</summary>
    public static CardItem? ParseCard(JsonElement wrapper)
    {
        if (wrapper.Prop(Mrlir) is { } mr)
        {
            return ParseResponsive(mr);
        }

        if (wrapper.Prop(Mtrir) is { } tr)
        {
            return ParseTwoRow(tr);
        }

        if (wrapper.Prop(Ppvwr) is { } wr && wr.Prop("primaryRenderer") is { } pr)
        {
            wrapper = pr;
        }

        if (wrapper.Prop(Ppvr) is { } pv)
        {
            var t = ParsePanelVideo(pv);
            return t is null ? null : SongCard(t);
        }

        if (wrapper.Prop(Mmrlir) is { } mm)
        {
            return ParseMultiRow(mm);
        }

        if (wrapper.Prop(Mnbr) is { } nb)
        {
            return ParseNavigationButton(nb);
        }

        return null;
    }

    /// <summary>Parses a track out of any supported renderer wrapper.</summary>
    public static TrackInfo? ParseTrack(JsonElement wrapper)
    {
        var c = ParseCard(wrapper);
        return c?.Track;
    }

    private static CardItem SongCard(TrackInfo t) => new()
    {
        Type = IsVideoType(t.VideoType) ? "video" : "song",
        Id = t.VideoId ?? string.Empty,
        Title = t.Title,
        Subtitle = string.Join(" • ", new[] { t.ArtistNames, t.Album?.Name }.Where(s => !string.IsNullOrEmpty(s))),
        Thumbnail = t.Thumbnail,
        Track = t,
    };

    /// <summary>Returns true when the music video type denotes a (non audio-track) video.</summary>
    public static bool IsVideoType(string? videoType)
        => videoType is not null && videoType != "MUSIC_VIDEO_TYPE_ATV" && videoType != "MUSIC_VIDEO_TYPE_PRIVATELY_OWNED_TRACK";

    private static CardItem? ParseResponsive(JsonElement r)
    {
        var flex = r.Prop("flexColumns").Items()
            .Select(c => c.Nav("musicResponsiveListItemFlexColumnRenderer", "text"))
            .ToList();
        if (flex.Count == 0)
        {
            return null;
        }

        var titleRuns = flex[0].Runs();
        var title = flex[0].Text() ?? string.Empty;
        var titleRun = titleRuns.Count > 0 ? titleRuns[0] : (JsonElement?)null;

        var videoId = r.Str("playlistItemData", "videoId")
                      ?? titleRun?.Str("navigationEndpoint", "watchEndpoint", "videoId")
                      ?? r.Nav("overlay")?.FindFirst("watchEndpoint")?.Str("videoId");

        var browse = r.Nav("navigationEndpoint", "browseEndpoint") ?? titleRun?.Nav("navigationEndpoint", "browseEndpoint");
        var pageType = browse?.FindFirst("pageType")?.GetString();
        var browseId = browse?.Str("browseId");

        var subtitleRuns = new List<JsonElement>();
        for (var i = 1; i < flex.Count; i++)
        {
            var runs = flex[i].Runs();
            if (runs.Count == 0)
            {
                continue;
            }

            if (subtitleRuns.Count > 0)
            {
                subtitleRuns.Add(SeparatorRun);
            }

            subtitleRuns.AddRange(runs);
        }

        var thumb = r.Prop("thumbnail").BestThumbnail();
        var isExplicit = HasExplicitBadge(r);
        var fixedText = r.Nav("fixedColumns", 0, "musicResponsiveListItemFixedColumnRenderer", "text").Text();
        var videoType = r.FindFirst("musicVideoType")?.GetString();
        var indexText = r.Prop("index").Text();

        var parsed = ParseRuns(subtitleRuns, skipTypeSpec: true);

        var isContainerRow = pageType is "MUSIC_PAGE_TYPE_ARTIST" or "MUSIC_PAGE_TYPE_PLAYLIST" or "MUSIC_PAGE_TYPE_ALBUM" or "MUSIC_PAGE_TYPE_USER_CHANNEL"
                             && r.Prop("navigationEndpoint") is not null;
        if (videoId is not null && !isContainerRow)
        {
            {
                var t = new TrackInfo
                {
                    VideoId = videoId,
                    Title = title,
                    Artists = parsed.Artists,
                    Album = parsed.Album,
                    Duration = YtJson.ParseDuration(fixedText) ?? parsed.Duration,
                    Thumbnail = thumb,
                    Explicit = isExplicit,
                    Year = parsed.Year,
                    VideoType = videoType ?? (parsed.TypeSpec?.Equals("Video", StringComparison.OrdinalIgnoreCase) == true ? "MUSIC_VIDEO_TYPE_OMV" : null),
                    TrackNumber = int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null,
                };
                if (parsed.TypeSpec is { } ts && ts.Equals("Episode", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return SongCard(t);
            }
        }

        if (browseId is null)
        {
            // Song rows without playable id (e.g. unavailable tracks in an album listing)
            return null;
        }

        var card = new CardItem
        {
            Title = title,
            Thumbnail = thumb,
            Subtitle = parsed.DisplayText,
        };
        ApplyBrowseType(card, browseId, pageType, parsed.TypeSpec);
        return card.Type == "unknown" ? null : card;
    }

    private static CardItem? ParseTwoRow(JsonElement r)
    {
        var title = r.Prop("title").Text() ?? string.Empty;
        var nav = r.Prop("navigationEndpoint") ?? r.Nav("title", "runs", 0, "navigationEndpoint");
        var thumb = r.Prop("thumbnailRenderer").BestThumbnail();
        var subtitleRuns = r.Prop("subtitle").Runs();
        var parsed = ParseRuns(subtitleRuns, skipTypeSpec: true);

        if (nav?.Prop("watchEndpoint") is { } we && we.Str("videoId") is { } vid)
        {
            var t = new TrackInfo
            {
                VideoId = vid,
                Title = title,
                Artists = parsed.Artists,
                Album = parsed.Album,
                Thumbnail = thumb,
                Explicit = HasExplicitBadge(r),
                Year = parsed.Year,
                Duration = parsed.Duration,
                VideoType = we.FindFirst("musicVideoType")?.GetString(),
            };
            var card = SongCard(t);
            card.Subtitle = parsed.DisplayText;
            return card;
        }

        if (nav?.Prop("watchPlaylistEndpoint") is { } wpe && wpe.Str("playlistId") is { } pid)
        {
            return new CardItem { Type = "playlist", Id = pid, Title = title, Subtitle = parsed.DisplayText, Thumbnail = thumb };
        }

        if (nav?.Prop("browseEndpoint") is { } be && be.Str("browseId") is { } bid)
        {
            var pageType = be.FindFirst("pageType")?.GetString();
            var card = new CardItem { Title = title, Subtitle = parsed.DisplayText, Thumbnail = thumb };
            ApplyBrowseType(card, bid, pageType, parsed.TypeSpec);
            return card.Type == "unknown" ? null : card;
        }

        return null;
    }

    private static CardItem? ParseMultiRow(JsonElement r)
    {
        var title = r.Prop("title").Text() ?? string.Empty;
        var vid = r.FindFirst("watchEndpoint")?.Str("videoId");
        if (vid is null)
        {
            return null;
        }

        var parsed = ParseRuns(r.Prop("subtitle").Runs(), skipTypeSpec: true);
        var t = new TrackInfo
        {
            VideoId = vid,
            Title = title,
            Artists = parsed.Artists,
            Thumbnail = r.Prop("thumbnail").BestThumbnail(),
            Duration = parsed.Duration,
        };
        return SongCard(t);
    }

    private static CardItem? ParseNavigationButton(JsonElement r)
    {
        var title = r.Prop("buttonText").Text();
        var be = r.Nav("clickCommand", "browseEndpoint");
        if (title is null || be is null)
        {
            return null;
        }

        string? color = null;
        if (r.Nav("solid", "leftStripeColor") is { ValueKind: JsonValueKind.Number } c)
        {
            var argb = unchecked((uint)c.GetInt64());
            color = "#" + (argb & 0xFFFFFF).ToString("x6", CultureInfo.InvariantCulture);
        }

        return new CardItem
        {
            Type = "category",
            Id = be.Value.Str("browseId") ?? string.Empty,
            Params = be.Value.Str("params"),
            Title = title,
            Color = color,
        };
    }

    private static CardItem? ParseCardShelf(JsonElement s)
    {
        var titleRun = s.Nav("title", "runs", 0);
        var title = s.Prop("title").Text() ?? string.Empty;
        var thumb = s.Prop("thumbnail").BestThumbnail();
        var parsed = ParseRuns(s.Prop("subtitle").Runs(), skipTypeSpec: true);
        var nav = titleRun?.Prop("navigationEndpoint");
        if (nav?.Prop("watchEndpoint") is { } we && we.Str("videoId") is { } vid)
        {
            var t = new TrackInfo
            {
                VideoId = vid,
                Title = title,
                Artists = parsed.Artists,
                Album = parsed.Album,
                Duration = parsed.Duration,
                Thumbnail = thumb,
                Explicit = HasExplicitBadge(s),
                VideoType = we.FindFirst("musicVideoType")?.GetString(),
            };
            var card = SongCard(t);
            card.Subtitle = parsed.DisplayText;
            return card;
        }

        if (nav?.Prop("browseEndpoint") is { } be && be.Str("browseId") is { } bid)
        {
            var card = new CardItem { Title = title, Thumbnail = thumb, Subtitle = parsed.DisplayText };
            ApplyBrowseType(card, bid, be.FindFirst("pageType")?.GetString(), parsed.TypeSpec);
            return card.Type == "unknown" ? null : card;
        }

        return null;
    }

    /// <summary>Parses a watch-queue entry.</summary>
    public static TrackInfo? ParsePanelVideo(JsonElement r)
    {
        if (r.Prop("unplayableText") is not null)
        {
            return null;
        }

        var vid = r.Str("videoId") ?? r.Nav("navigationEndpoint", "watchEndpoint")?.Str("videoId");
        if (vid is null)
        {
            return null;
        }

        var parsed = ParseRuns(r.Prop("longBylineText").Runs(), skipTypeSpec: false);
        return new TrackInfo
        {
            VideoId = vid,
            Title = r.Prop("title").Text() ?? string.Empty,
            Artists = parsed.Artists,
            Album = parsed.Album,
            Year = parsed.Year,
            Duration = YtJson.ParseDuration(r.Prop("lengthText").Text()) ?? parsed.Duration,
            Thumbnail = r.Prop("thumbnail").BestThumbnail(),
            Explicit = HasExplicitBadge(r),
            VideoType = r.Nav("navigationEndpoint")?.FindFirst("musicVideoType")?.GetString(),
        };
    }

    private static void ApplyBrowseType(CardItem card, string browseId, string? pageType, string? typeSpec)
    {
        card.Id = browseId;
        switch (pageType)
        {
            case "MUSIC_PAGE_TYPE_ALBUM":
            case "MUSIC_PAGE_TYPE_AUDIOBOOK":
                card.Type = typeSpec is not null && (typeSpec.Equals("Single", StringComparison.OrdinalIgnoreCase) || typeSpec.Equals("EP", StringComparison.OrdinalIgnoreCase))
                    ? "single"
                    : "album";
                break;
            case "MUSIC_PAGE_TYPE_ARTIST":
            case "MUSIC_PAGE_TYPE_LIBRARY_ARTIST":
                card.Type = "artist";
                break;
            case "MUSIC_PAGE_TYPE_USER_CHANNEL":
                card.Type = "artist";
                break;
            case "MUSIC_PAGE_TYPE_PLAYLIST":
                card.Type = "playlist";
                card.Id = browseId.StartsWith("VL", StringComparison.Ordinal) ? browseId[2..] : browseId;
                break;
            case "MUSIC_PAGE_TYPE_PODCAST_SHOW_DETAIL_PAGE":
            case "MUSIC_PAGE_TYPE_NON_MUSIC_AUDIO_TRACK_PAGE":
                card.Type = "unknown";
                break;
            default:
                if (browseId.StartsWith("MPRE", StringComparison.Ordinal))
                {
                    card.Type = "album";
                }
                else if (browseId.StartsWith("UC", StringComparison.Ordinal) || browseId.StartsWith("MPLA", StringComparison.Ordinal))
                {
                    card.Type = "artist";
                }
                else if (browseId.StartsWith("VL", StringComparison.Ordinal))
                {
                    card.Type = "playlist";
                    card.Id = browseId[2..];
                }
                else
                {
                    card.Type = "unknown";
                }

                break;
        }
    }

    private static bool HasExplicitBadge(JsonElement r)
    {
        foreach (var badges in r.FindAll("badges", 3))
        {
            foreach (var b in badges.Items())
            {
                if (b.FindFirst("iconType")?.GetString() == "MUSIC_EXPLICIT_BADGE")
                {
                    return true;
                }
            }
        }

        foreach (var badges in r.FindAll("subtitleBadges", 3))
        {
            foreach (var b in badges.Items())
            {
                if (b.FindFirst("iconType")?.GetString() == "MUSIC_EXPLICIT_BADGE")
                {
                    return true;
                }
            }
        }

        return false;
    }

    // ------------------------------------------------------------------ runs

    private static readonly JsonElement SeparatorRun = JsonDocument.Parse("{\"text\":\" • \"}").RootElement.Clone();

    /// <summary>Result of classifying a list of subtitle runs.</summary>
    internal sealed class ParsedRuns
    {
        public List<ArtistRef> Artists { get; } = new();

        public AlbumRef? Album { get; set; }

        public int? Year { get; set; }

        public int? Duration { get; set; }

        public string? Views { get; set; }

        public string? TypeSpec { get; set; }

        public string? DisplayText { get; set; }
    }

    /// <summary>Classifies subtitle runs into artists, album, year, duration and views.</summary>
    public static ParsedRuns ParseRuns(List<JsonElement> runs, bool skipTypeSpec)
    {
        var res = new ParsedRuns();
        var display = new List<string>();
        var first = true;
        foreach (var run in runs)
        {
            var text = run.Str("text") ?? string.Empty;
            var trimmed = text.Trim();
            if (trimmed.Length == 0 || Separators.Contains(trimmed))
            {
                continue;
            }

            var be = run.Nav("navigationEndpoint", "browseEndpoint");
            if (be is { } b && b.Str("browseId") is { } id)
            {
                var pt = b.FindFirst("pageType")?.GetString();
                if (id.StartsWith("MPRE", StringComparison.Ordinal) || pt == "MUSIC_PAGE_TYPE_ALBUM" || id.Contains("release_detail", StringComparison.Ordinal))
                {
                    res.Album = new AlbumRef { Name = trimmed, Id = id };
                }
                else if (pt is null or "MUSIC_PAGE_TYPE_ARTIST" or "MUSIC_PAGE_TYPE_USER_CHANNEL" || id.StartsWith("UC", StringComparison.Ordinal))
                {
                    res.Artists.Add(new ArtistRef { Name = trimmed, Id = id });
                }

                display.Add(trimmed);
                first = false;
                continue;
            }

            if (YtJson.IsDuration(trimmed))
            {
                res.Duration = YtJson.ParseDuration(trimmed);
            }
            else if (YearRegex().IsMatch(trimmed))
            {
                res.Year = int.Parse(trimmed, CultureInfo.InvariantCulture);
                display.Add(trimmed);
            }
            else if (ViewsRegex().IsMatch(trimmed))
            {
                res.Views = trimmed;
                display.Add(trimmed);
            }
            else if (first && skipTypeSpec && TypeSpecs.Contains(trimmed))
            {
                res.TypeSpec = trimmed;
                display.Add(trimmed);
            }
            else if (trimmed.EndsWith(" songs", StringComparison.OrdinalIgnoreCase) || trimmed.EndsWith(" tracks", StringComparison.OrdinalIgnoreCase) || trimmed.Contains("minutes", StringComparison.OrdinalIgnoreCase) || trimmed.Contains("hours", StringComparison.OrdinalIgnoreCase))
            {
                display.Add(trimmed);
            }
            else
            {
                // artist without a channel link (e.g. "Various Artists")
                res.Artists.Add(new ArtistRef { Name = trimmed });
                display.Add(trimmed);
            }

            first = false;
        }

        res.DisplayText = display.Count > 0 ? string.Join(" • ", display) : null;
        return res;
    }

    // ------------------------------------------------------------------ pages

    /// <summary>Parses an album page.</summary>
    public static AlbumInfo ParseAlbum(JsonElement root, string browseId)
    {
        var album = new AlbumInfo { Id = browseId };
        var header = FindHeader(root);
        if (header is { } h)
        {
            album.Title = h.Prop("title").Text() ?? string.Empty;
            var sub = ParseRuns(h.Prop("subtitle").Runs(), skipTypeSpec: true);
            album.Type = sub.TypeSpec ?? "Album";
            album.Year = sub.Year;
            var strap = ParseRuns(h.Prop("straplineTextOne").Runs(), skipTypeSpec: false);
            album.Artists = strap.Artists.Count > 0 ? strap.Artists : sub.Artists;
            album.Thumbnail = (h.Prop("thumbnail") ?? h.Prop("straplineThumbnail")).BestThumbnail();
            album.Description = h.Nav("description", "musicDescriptionShelfRenderer", "description").Text()
                                ?? h.Prop("description").Text();
        }

        album.PlaylistId = root.FindAll("playlistId")
            .Select(p => p.ValueKind == JsonValueKind.String ? p.GetString() : null)
            .FirstOrDefault(p => p is not null && p.StartsWith("OLAK", StringComparison.Ordinal));

        var shelves = FindShelves(root);
        var trackShelf = shelves.FirstOrDefault(s => s.Kind is "musicShelfRenderer" or "musicPlaylistShelfRenderer");
        if (trackShelf is not null)
        {
            var idx = 0;
            foreach (var it in trackShelf.Items)
            {
                idx++;
                var t = ParseTrack(it);
                if (t is null)
                {
                    continue;
                }

                if (t.Artists.Count == 0)
                {
                    t.Artists = album.Artists.Select(a => new ArtistRef { Name = a.Name, Id = a.Id }).ToList();
                }

                t.Album = new AlbumRef { Name = album.Title, Id = browseId };
                t.Thumbnail ??= album.Thumbnail;
                if (t.Thumbnail is null || album.Thumbnail is not null)
                {
                    t.Thumbnail = album.Thumbnail ?? t.Thumbnail;
                }

                t.Year ??= album.Year;
                t.TrackNumber ??= idx;
                album.Tracks.Add(t);
            }
        }

        foreach (var s in ToShelves(shelves.Where(s => s != trackShelf)))
        {
            album.Related.AddRange(s.Items.Where(i => i.Type is "album" or "single"));
        }

        return album;
    }

    /// <summary>Parses an artist page.</summary>
    public static ArtistInfo ParseArtist(JsonElement root, string browseId)
    {
        var artist = new ArtistInfo { Id = browseId };
        var header = FindHeader(root);
        if (header is { } h)
        {
            artist.Name = h.Prop("title").Text() ?? string.Empty;
            artist.Description = h.Prop("description").Text();
            artist.Thumbnail = (h.Prop("thumbnail") ?? h.Prop("foregroundThumbnail")).BestThumbnail();
            artist.Subscribers = h.FindFirst("subscriberCountText").Text() ?? h.Prop("monthlyListenerCount").Text();
            artist.ShuffleId = h.Str("playButton", "buttonRenderer", "navigationEndpoint", "watchEndpoint", "playlistId")
                ?? h.Str("playButton", "buttonRenderer", "navigationEndpoint", "watchPlaylistEndpoint", "playlistId");
            artist.RadioId = h.Str("startRadioButton", "buttonRenderer", "navigationEndpoint", "watchPlaylistEndpoint", "playlistId")
                ?? h.Str("startRadioButton", "buttonRenderer", "navigationEndpoint", "watchEndpoint", "playlistId");
            foreach (var wpe in h.FindAll("watchPlaylistEndpoint"))
            {
                var pid = wpe.Str("playlistId");
                if (pid is null)
                {
                    continue;
                }

                if (pid.StartsWith("RD", StringComparison.Ordinal))
                {
                    artist.RadioId ??= pid;
                }
                else
                {
                    artist.ShuffleId ??= pid;
                }
            }
        }

        var shelves = FindShelves(root);
        var songs = shelves.FirstOrDefault(s => s.Kind == "musicShelfRenderer");
        if (songs is not null)
        {
            foreach (var it in songs.Items)
            {
                if (ParseTrack(it) is { } t)
                {
                    if (t.Artists.Count == 0)
                    {
                        t.Artists.Add(new ArtistRef { Name = artist.Name, Id = browseId });
                    }

                    artist.TopSongs.Add(t);
                }
            }

            if (songs.MoreBrowseId is { } more)
            {
                artist.SongsPlaylistId = more.StartsWith("VL", StringComparison.Ordinal) ? more[2..] : more;
            }
        }

        artist.Shelves = ToShelves(shelves.Where(s => s != songs));
        return artist;
    }

    /// <summary>Parses a playlist page (first page).</summary>
    public static (PlaylistInfo Playlist, RawShelf? TrackShelf) ParsePlaylist(JsonElement root, string playlistId)
    {
        var pl = new PlaylistInfo { Id = playlistId };
        var header = FindHeader(root);
        if (header is { } h)
        {
            pl.Title = h.Prop("title").Text() ?? string.Empty;
            pl.Description = h.Nav("description", "musicDescriptionShelfRenderer", "description").Text() ?? h.Prop("description").Text();
            pl.Thumbnail = h.Prop("thumbnail").BestThumbnail();
            pl.Author = h.Prop("straplineTextOne").Text() ?? ParseRuns(h.Prop("subtitle").Runs(), true).Artists.FirstOrDefault()?.Name;
            var second = h.Prop("secondSubtitle").Text();
            if (second is not null)
            {
                var m = Regex.Match(second, @"([\d,.]+)\s+(songs|tracks|videos|episodes)", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                {
                    pl.TrackCount = n;
                }
            }
        }

        var shelves = FindShelves(root);
        var trackShelf = shelves.FirstOrDefault(s => s.Kind is "musicPlaylistShelfRenderer" or "musicShelfRenderer");
        if (trackShelf is not null)
        {
            foreach (var it in trackShelf.Items)
            {
                if (ParseTrack(it) is { } t)
                {
                    pl.Tracks.Add(t);
                }
            }
        }

        if (string.IsNullOrEmpty(pl.Thumbnail) && pl.Tracks.Count > 0)
        {
            pl.Thumbnail = pl.Tracks[0].Thumbnail;
        }

        // album playlists (OLAK…) sometimes come without a header: name them after their album
        if (string.IsNullOrEmpty(pl.Title) && pl.Tracks.Count > 0)
        {
            var albums = pl.Tracks.Select(t => t.Album?.Name).Distinct().ToList();
            pl.Title = albums.Count == 1 && albums[0] is { Length: > 0 } single ? single : "YouTube Music playlist";
            pl.Author ??= pl.Tracks[0].Artists.FirstOrDefault()?.Name;
        }

        return (pl, trackShelf);
    }

    /// <summary>Finds a page header renderer.</summary>
    public static JsonElement? FindHeader(JsonElement root)
    {
        string[] keys =
        {
            "musicResponsiveHeaderRenderer", "musicImmersiveHeaderRenderer", "musicVisualHeaderRenderer",
            "musicDetailHeaderRenderer", "musicEditablePlaylistDetailHeaderRenderer",
        };
        foreach (var k in keys)
        {
            var found = root.FindFirst(k);
            if (found is { } f)
            {
                if (k == "musicEditablePlaylistDetailHeaderRenderer")
                {
                    var inner = f.FindFirst("musicResponsiveHeaderRenderer") ?? f.FindFirst("musicDetailHeaderRenderer");
                    if (inner is not null)
                    {
                        return inner;
                    }
                }

                return f;
            }
        }

        return null;
    }

    /// <summary>Parses the "next" (watch) endpoint response.</summary>
    public static WatchPlaylist ParseWatch(JsonElement root)
    {
        var wp = new WatchPlaylist();
        var tabs = root.FindFirst("watchNextTabbedResultsRenderer")?.Prop("tabs").Items().ToList() ?? new List<JsonElement>();
        foreach (var tab in tabs)
        {
            var be = tab.Nav("tabRenderer", "endpoint", "browseEndpoint");
            if (be is null || tab.Nav("tabRenderer", "unselectable") is not null)
            {
                continue;
            }

            var pt = be.Value.FindFirst("pageType")?.GetString();
            if (pt == "MUSIC_PAGE_TYPE_TRACK_LYRICS")
            {
                wp.LyricsId = be.Value.Str("browseId");
            }
            else if (pt == "MUSIC_PAGE_TYPE_TRACK_RELATED")
            {
                wp.RelatedId = be.Value.Str("browseId");
            }
        }

        var panel = root.FindFirst("playlistPanelRenderer") ?? root.Nav("continuationContents", "playlistPanelContinuation");
        if (panel is { } p)
        {
            wp.PlaylistId = p.Str("playlistId");
            foreach (var c in p.Prop("contents").Items())
            {
                var w = c;
                if (w.Prop(Ppvwr) is { } wr && wr.Prop("primaryRenderer") is { } pr)
                {
                    w = pr;
                }

                if (w.Prop(Ppvr) is { } pv && ParsePanelVideo(pv) is { } t)
                {
                    wp.Tracks.Add(t);
                }
            }

            wp.Continuation = p.Nav("continuations", 0)?.FindFirst("continuation")?.GetString();
        }

        return wp;
    }

    /// <summary>Parses lyrics from a lyrics browse response.</summary>
    public static LyricsInfo? ParseLyrics(JsonElement root)
    {
        var shelf = root.FindFirst("musicDescriptionShelfRenderer");
        if (shelf is null)
        {
            return null;
        }

        var text = shelf.Value.Prop("description").Text();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return new LyricsInfo { Plain = text, Source = shelf.Value.Prop("footer").Text() ?? "YouTube Music" };
    }
}
