using System.Globalization;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Configuration;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Playlists;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Discovery;

/// <summary>A weighted artist in a user's taste profile.</summary>
public sealed class TasteArtist
{
    /// <summary>Gets or sets the display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the YouTube Music browse id if known.</summary>
    public string? BrowseId { get; set; }

    /// <summary>Gets or sets the weight.</summary>
    public double Weight { get; set; }

    /// <summary>Gets or sets the genres (from the local library).</summary>
    public List<string> Genres { get; set; } = new();

    /// <summary>Gets or sets known tracks by this artist the user played (seeds).</summary>
    public List<TrackInfo> Tracks { get; set; } = new();

    /// <summary>Gets or sets an image.</summary>
    public string? Thumbnail { get; set; }
}

/// <summary>Personalised home feed and generated mixes.</summary>
public sealed class RecommendationService
{
    private static readonly string[] Palette = { "#e13300", "#1e3264", "#8d67ab", "#477d95", "#e8115b", "#148a08", "#ba5d07", "#503750", "#0d73ec", "#af2896", "#27856a", "#d84000" };

    private readonly YtMusicClient _yt;
    private readonly LocalLibraryService _local;
    private readonly UserDataStore _store;
    private readonly RadioService _radio;
    private readonly IMemoryCache _cache;
    private readonly ILogger<RecommendationService> _logger;

    /// <summary>Initializes a new instance of the <see cref="RecommendationService"/> class.</summary>
    /// <param name="yt">YouTube Music client.</param>
    /// <param name="local">Local library.</param>
    /// <param name="store">Store.</param>
    /// <param name="radio">Radio service.</param>
    /// <param name="cache">Cache.</param>
    /// <param name="logger">Logger.</param>
    public RecommendationService(YtMusicClient yt, LocalLibraryService local, UserDataStore store, RadioService radio, IMemoryCache cache, ILogger<RecommendationService> logger)
    {
        _yt = yt;
        _local = local;
        _store = store;
        _radio = radio;
        _cache = cache;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    // ================================================================= taste profile

    /// <summary>Builds the user's weighted top artists from Jellyfin play counts, favourites, Resonance history and follows.</summary>
    /// <param name="user">User.</param>
    /// <returns>Artists, strongest first.</returns>
    public List<TasteArtist> GetTopArtists(User user)
    {
        return _cache.GetOrCreate("res:taste:" + user.Id, e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(20);
            var map = new Dictionary<string, TasteArtist>();
            TasteArtist Get(string name)
            {
                var key = TextMatch.Normalize(name);
                if (!map.TryGetValue(key, out var a))
                {
                    map[key] = a = new TasteArtist { Name = name };
                }

                return a;
            }

            var since = DateTime.UtcNow.AddDays(-90);
            foreach (var item in _local.GetTopPlayed(user, 400))
            {
                var t = LocalLibraryService.ToTrack(item);
                var artist = t.Artists.FirstOrDefault()?.Name;
                if (string.IsNullOrWhiteSpace(artist))
                {
                    continue;
                }

                var a = Get(artist);
                a.Weight += 1.0 + Math.Log(1 + 1);
                a.Genres.AddRange(item.Genres);
                if (a.Tracks.Count < 8)
                {
                    a.Tracks.Add(t);
                }
            }

            foreach (var item in _local.GetFavorites(user).Take(400))
            {
                var t = LocalLibraryService.ToTrack(item);
                var artist = t.Artists.FirstOrDefault()?.Name;
                if (string.IsNullOrWhiteSpace(artist))
                {
                    continue;
                }

                var a = Get(artist);
                a.Weight += 2;
                a.Genres.AddRange(item.Genres);
                if (a.Tracks.Count < 8)
                {
                    a.Tracks.Add(t);
                }
            }

            var data = _store.Get(user.Id);
            lock (data)
            {
                foreach (var h in data.History)
                {
                    var artist = h.Artists.FirstOrDefault();
                    if (artist is null || string.IsNullOrWhiteSpace(artist.Name))
                    {
                        continue;
                    }

                    var a = Get(artist.Name);
                    var recency = h.PlayedAt > since ? 1.0 : 0.4;
                    a.Weight += h.Skipped ? -0.3 : 0.8 * recency;
                    a.BrowseId ??= artist.Id;
                    a.Thumbnail ??= h.Thumbnail;
                    if (!h.Skipped && h.VideoId is not null && a.Tracks.Count < 8 && a.Tracks.All(x => x.VideoId != h.VideoId))
                    {
                        a.Tracks.Add(new TrackInfo { VideoId = h.VideoId, Title = h.Title, Artists = h.Artists, Thumbnail = h.Thumbnail });
                    }
                }

                foreach (var f in data.Artists.Values)
                {
                    var a = Get(f.Name);
                    a.Weight += 4;
                    a.BrowseId ??= f.Id;
                    a.Thumbnail ??= f.Thumbnail;
                }

                foreach (var st in data.Tracks.Values.Where(s => s.InLibrary))
                {
                    var artist = st.Track.Artists.FirstOrDefault();
                    if (artist is null)
                    {
                        continue;
                    }

                    var a = Get(artist.Name);
                    a.Weight += 1.2;
                    a.BrowseId ??= artist.Id;
                    a.Thumbnail ??= st.Track.Thumbnail;
                    if (a.Tracks.Count < 8)
                    {
                        a.Tracks.Add(st.Track);
                    }
                }
            }

            foreach (var a in map.Values)
            {
                a.Genres = a.Genres.GroupBy(g => g, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(3).ToList();
                a.Thumbnail ??= a.Tracks.FirstOrDefault(t => t.Thumbnail is not null)?.Thumbnail;
            }

            return map.Values.Where(a => a.Weight > 0).OrderByDescending(a => a.Weight).Take(60).ToList();
        }) ?? new List<TasteArtist>();
    }

    // ================================================================= home

    /// <summary>Builds the personalised home page.</summary>
    /// <param name="user">User.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    public async Task<List<Shelf>> GetHomeAsync(User user, CancellationToken ct)
    {
        var shelves = new List<Shelf>();
        var top = GetTopArtists(user);
        var hasTaste = top.Count >= 3;

        // Quick access: recently played
        var recent = RecentContext(user);
        if (recent.Count > 0)
        {
            shelves.Add(new Shelf { Title = GreetingFor(DateTime.Now), Items = recent.Take(8).ToList(), Layout = "quick" });
        }

        // Made for you
        var made = new Shelf { Title = "Made for " + user.Username, Subtitle = "Mixes generated from your listening" };
        if (hasTaste)
        {
            made.Items.AddRange(DailyMixCards(user, top));
            made.Items.Add(GeneratedCard("discover", "Discover Weekly", "New music picked for you every Monday", "#1e3264", top.ElementAtOrDefault(1)?.Thumbnail));
            made.Items.Add(GeneratedCard("release", "Release Radar", "New releases from artists you follow and love", "#148a08", top.FirstOrDefault()?.Thumbnail));
            made.Items.Add(GeneratedCard("onrepeat", "On Repeat", "Songs you can't stop playing", "#e8115b", null));
            made.Items.Add(GeneratedCard("rewind", "Repeat Rewind", "Past favourites worth revisiting", "#8d67ab", null));
        }

        made.Items.Add(GeneratedCard("liked", "Liked Songs", "Everything you've liked", "#4b2fd2", null));
        shelves.Add(made);

        // Recently played tracks
        var recentTracks = _local.ToTracks(_local.GetRecentlyPlayed(user, 20), user);
        var hist = RecentHistoryTracks(user, 20);
        var recentMerged = PlaylistService.Dedupe(hist.Concat(recentTracks)).Take(20).ToList();
        if (recentMerged.Count > 0)
        {
            shelves.Add(new Shelf { Title = "Recently played", Items = recentMerged.Select(SongCard).ToList(), Layout = "list" });
        }

        // Your top artists
        if (top.Count > 0)
        {
            shelves.Add(new Shelf
            {
                Title = "Your top artists",
                Items = top.Take(12).Select(a => new CardItem
                {
                    Type = "artist",
                    Id = a.BrowseId ?? ("name:" + a.Name),
                    Source = a.BrowseId is null ? "local" : "youtube",
                    Title = a.Name,
                    Subtitle = "Artist",
                    Thumbnail = a.Thumbnail,
                }).ToList(),
            });
        }

        // Because you listened to ...
        if (Config.RadioMode != RadioSourceMode.LocalOnly)
        {
            var becauseTasks = top.Take(3).Select(a => BecauseYouListenedAsync(user, a, ct)).ToList();
            foreach (var t in becauseTasks)
            {
                try
                {
                    if (await t.ConfigureAwait(false) is { Items.Count: > 0 } s)
                    {
                        shelves.Add(s);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "'Because you listened' shelf failed");
                }
            }
        }

        // Recently added
        var added = _local.GetRecentlyAddedAlbums(user, 16);
        if (added.Count > 0)
        {
            shelves.Add(new Shelf { Title = "Recently added to your library", Items = added.Select(LocalLibraryService.ToCard).ToList() });
        }

        // YouTube Music public feed
        if (Config.ShowYouTubeMusicHome && Config.RadioMode != RadioSourceMode.LocalOnly)
        {
            try
            {
                var home = await _yt.GetHomeAsync(ct).ConfigureAwait(false);
                shelves.AddRange(home.Where(s => s.Items.Count > 0).Take(8));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not load the YouTube Music home feed");
            }
        }

        return shelves;
    }

    private static string GreetingFor(DateTime now) => now.Hour switch
    {
        < 5 => "Good night",
        < 12 => "Good morning",
        < 18 => "Good afternoon",
        _ => "Good evening",
    };

    private List<CardItem> RecentContext(User user)
    {
        var cards = new List<CardItem>();
        var seen = new HashSet<string>();
        foreach (var item in _local.GetRecentlyPlayed(user, 60))
        {
            var album = item.AlbumEntity;
            if (album is not null && seen.Add("a" + album.Id))
            {
                cards.Add(LocalLibraryService.ToCard(album));
            }
        }

        var data = _store.Get(user.Id);
        lock (data)
        {
            foreach (var h in Enumerable.Reverse(data.History).Take(200))
            {
                if (h.Context is { Length: > 0 } ctx && ctx.Contains(':', StringComparison.Ordinal) && seen.Add(ctx))
                {
                    var parts = ctx.Split(':', 3);
                    if (parts.Length >= 3)
                    {
                        cards.Insert(Math.Min(cards.Count, 2), new CardItem { Type = parts[0], Id = parts[1], Title = parts[2], Thumbnail = h.Thumbnail, Source = Guid.TryParse(parts[1], out _) ? "local" : "youtube" });
                    }
                }
            }
        }

        return cards;
    }

    private List<TrackInfo> RecentHistoryTracks(User user, int n)
    {
        var data = _store.Get(user.Id);
        lock (data)
        {
            return Enumerable.Reverse(data.History).Where(h => h.VideoId is not null && !h.Skipped).DistinctBy(h => h.VideoId).Take(n)
                .Select(h => new TrackInfo { VideoId = h.VideoId, ItemId = h.ItemId, Title = h.Title, Artists = h.Artists, Thumbnail = h.Thumbnail, Album = h.Album is null ? null : new AlbumRef { Name = h.Album } })
                .ToList();
        }
    }

    private async Task<Shelf?> BecauseYouListenedAsync(User user, TasteArtist a, CancellationToken ct)
    {
        var seed = a.Tracks.FirstOrDefault(t => t.VideoId is not null);
        if (seed?.VideoId is null)
        {
            return null;
        }

        var related = await _yt.GetRelatedAsync(seed.VideoId, ct).ConfigureAwait(false);
        var items = related.SelectMany(s => s.Items).Where(i => i.Type is "artist" or "album" or "playlist" or "single").Take(12).ToList();
        if (items.Count == 0)
        {
            items = related.SelectMany(s => s.Items).Take(12).ToList();
        }

        return new Shelf { Title = "Because you listened to " + a.Name, Items = items };
    }

    private static CardItem SongCard(TrackInfo t) => new()
    {
        Type = "song",
        Id = t.Source == "local" ? t.ItemId!.Value.ToString("N") : t.VideoId ?? string.Empty,
        Source = t.Source,
        Title = t.Title,
        Subtitle = t.ArtistNames,
        Thumbnail = t.Thumbnail,
        Track = t,
    };

    private static CardItem GeneratedCard(string id, string title, string subtitle, string color, string? thumb) => new()
    {
        Type = "mix",
        Source = "generated",
        Id = id,
        Title = title,
        Subtitle = subtitle,
        Color = color,
        Thumbnail = thumb,
    };

    // ================================================================= daily mixes

    private List<List<TasteArtist>> DailyMixClusters(User user, List<TasteArtist> top)
    {
        var count = Math.Clamp(Config.DailyMixCount, 1, 10);
        var clusters = new List<List<TasteArtist>>();
        var byGenre = top.Where(a => a.Genres.Count > 0).GroupBy(a => a.Genres[0], StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(a => a.Weight)).ToList();
        foreach (var g in byGenre)
        {
            if (clusters.Count >= count)
            {
                break;
            }

            clusters.Add(g.OrderByDescending(a => a.Weight).Take(6).ToList());
        }

        // artists without a genre (typically streaming-only) seed their own mixes
        foreach (var a in top.Where(a => a.Genres.Count == 0 && clusters.All(c => !c.Contains(a))))
        {
            if (clusters.Count >= count)
            {
                break;
            }

            clusters.Add(new List<TasteArtist> { a });
        }

        // merge tiny clusters so each mix has some variety
        return clusters.OrderByDescending(c => c.Sum(a => a.Weight)).ToList();
    }

    private List<CardItem> DailyMixCards(User user, List<TasteArtist> top)
    {
        var clusters = DailyMixClusters(user, top);
        var cards = new List<CardItem>();
        for (var i = 0; i < clusters.Count; i++)
        {
            var c = clusters[i];
            var names = c.Take(3).Select(a => a.Name).ToList();
            cards.Add(new CardItem
            {
                Type = "mix",
                Source = "generated",
                Id = "daily:" + (i + 1).ToString(CultureInfo.InvariantCulture),
                Title = "Daily Mix " + (i + 1).ToString(CultureInfo.InvariantCulture),
                Subtitle = string.Join(", ", names) + (c.Count > 3 ? " and more" : string.Empty),
                Thumbnail = c.FirstOrDefault(a => a.Thumbnail is not null)?.Thumbnail,
                Color = Palette[Math.Abs(StableHash(c[0].Genres.FirstOrDefault() ?? c[0].Name)) % Palette.Length],
            });
        }

        return cards;
    }

    // ================================================================= mixes

    /// <summary>Gets (and caches for the day) a generated mix.</summary>
    /// <param name="user">User.</param>
    /// <param name="mixId">Mix id (daily:N, discover, release, onrepeat, rewind, liked, artist:NAME, genre:NAME).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The mix as a playlist.</returns>
    public async Task<PlaylistInfo> GetMixAsync(User user, string mixId, CancellationToken ct)
    {
        var period = mixId == "discover" ? ISOWeek.GetYear(DateTime.UtcNow) + "w" + ISOWeek.GetWeekOfYear(DateTime.UtcNow) : DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var key = "res:mix:" + user.Id + ":" + mixId + ":" + period;
        if (mixId is not ("liked" or "onrepeat") && _cache.TryGetValue(key, out PlaylistInfo? cached) && cached is not null)
        {
            return cached;
        }

        var rng = new Random(StableHash(user.Id + mixId + period));
        var len = Math.Clamp(Config.MixLength, 10, 200);
        PlaylistInfo mix;
        switch (mixId.Split(':')[0])
        {
            case "daily":
                mix = await DailyMixAsync(user, int.Parse(mixId.Split(':')[1], CultureInfo.InvariantCulture), len, rng, ct).ConfigureAwait(false);
                break;
            case "discover":
                mix = await DiscoverWeeklyAsync(user, 30, rng, ct).ConfigureAwait(false);
                break;
            case "release":
                mix = await ReleaseRadarAsync(user, 30, ct).ConfigureAwait(false);
                break;
            case "onrepeat":
                mix = OnRepeat(user, 30);
                break;
            case "rewind":
                mix = Rewind(user, 30, rng);
                break;
            case "liked":
                var liked = _local.ToTracks(_local.GetFavorites(user), user);
                mix = new PlaylistInfo { Id = "liked", Title = "Liked Songs", Tracks = liked, Description = liked.Count + " songs" };
                break;
            case "artist":
                mix = await ArtistMixAsync(user, mixId[7..], len, rng, ct).ConfigureAwait(false);
                break;
            case "genre":
                var g = mixId[6..];
                var st = await _radio.StartAsync(user, new RadioSeed { Type = "genre", Id = g }, ct).ConfigureAwait(false);
                mix = new PlaylistInfo { Id = mixId, Title = g + " Mix", Tracks = st.Tracks.Take(len).ToList() };
                break;
            default:
                throw new KeyNotFoundException("Unknown mix " + mixId);
        }

        mix.Id = mixId;
        mix.Source = "generated";
        mix.Author = "Resonance";
        mix.TrackCount = mix.Tracks.Count;
        mix.Duration = mix.Tracks.Sum(t => t.Duration ?? 0);
        mix.Thumbnail ??= mix.Tracks.FirstOrDefault(t => t.Thumbnail is not null)?.Thumbnail;
        _cache.Set(key, mix, TimeSpan.FromHours(mixId == "discover" ? 24 : 6));
        return mix;
    }

    private async Task<PlaylistInfo> DailyMixAsync(User user, int n, int len, Random rng, CancellationToken ct)
    {
        var top = GetTopArtists(user);
        var clusters = DailyMixClusters(user, top);
        if (n < 1 || n > clusters.Count)
        {
            throw new KeyNotFoundException("Daily mix not available");
        }

        var cluster = clusters[n - 1];
        var familiar = new List<TrackInfo>();
        foreach (var a in cluster)
        {
            familiar.AddRange(a.Tracks.OrderBy(_ => rng.Next()).Take(4));
            familiar.AddRange(_local.GetTracksByArtist(user, a.Name, 30).OrderBy(_ => rng.Next()).Take(4).Select(t => LocalLibraryService.ToTrack(t)));
        }

        if (cluster[0].Genres.Count > 0)
        {
            familiar.AddRange(_local.GetTracksByGenres(user, cluster[0].Genres.Take(1).ToList(), 40).Take(10).Select(t => LocalLibraryService.ToTrack(t)));
        }

        familiar = PlaylistService.Dedupe(familiar.OrderBy(_ => rng.Next()));
        var fresh = new List<TrackInfo>();
        if (Config.RadioMode != RadioSourceMode.LocalOnly)
        {
            var seeds = familiar.Take(4).ToList();
            fresh = await _radio.RecommendFromSeedsAsync(user, seeds.Count > 0 ? seeds : cluster.SelectMany(a => a.Tracks).Take(3).ToList(), len, ct).ConfigureAwait(false);
        }

        // ~60% familiar / 40% new
        var famCount = Math.Min(familiar.Count, (int)(len * 0.6));
        var tracks = PlaylistService.Dedupe(familiar.Take(famCount).Concat(fresh)).Take(len).ToList();
        tracks = PlaylistService.SmartShuffle(tracks, rng);
        return new PlaylistInfo
        {
            Title = "Daily Mix " + n,
            Description = string.Join(", ", cluster.Take(4).Select(a => a.Name)) + " and more",
            Thumbnail = cluster.FirstOrDefault(a => a.Thumbnail is not null)?.Thumbnail,
            Tracks = tracks,
        };
    }

    private async Task<PlaylistInfo> DiscoverWeeklyAsync(User user, int len, Random rng, CancellationToken ct)
    {
        var top = GetTopArtists(user);
        var seeds = top.Take(15).OrderBy(_ => rng.Next()).Take(6).SelectMany(a => a.Tracks.Take(1)).ToList();
        var recs = await _radio.RecommendFromSeedsAsync(user, seeds, len * 4, ct).ConfigureAwait(false);

        // drop anything the user already knows: played, saved, liked or by one of their top-10 artists
        var known = KnownSignatures(user);
        var topNames = top.Take(10).Select(a => TextMatch.Normalize(a.Name)).ToHashSet();
        var fresh = recs.Where(t => t.Source != "local" && !known.Contains(PlaylistService.Signature(t)) && !topNames.Contains(TextMatch.Normalize(t.Artists.FirstOrDefault()?.Name)))
            .GroupBy(t => TextMatch.Normalize(t.Artists.FirstOrDefault()?.Name))
            .SelectMany(g => g.Take(2))
            .OrderBy(_ => rng.Next())
            .Take(len)
            .ToList();
        return new PlaylistInfo { Title = "Discover Weekly", Description = "Your weekly mixtape of fresh music. Refreshed every Monday.", Tracks = fresh };
    }

    private async Task<PlaylistInfo> ReleaseRadarAsync(User user, int len, CancellationToken ct)
    {
        var top = GetTopArtists(user).Take(20).ToList();
        var year = DateTime.UtcNow.Year;
        var releases = new List<(CardItem Card, string Artist)>();
        var tasks = top.Select(async a =>
        {
            try
            {
                var id = a.BrowseId;
                if (id is null)
                {
                    var res = await _yt.SearchAsync(a.Name, YtSearchFilter.Artists, 3, ct).ConfigureAwait(false);
                    id = res.SelectMany(s => s.Items).FirstOrDefault(i => i.Type == "artist" && TextMatch.Normalize(i.Title) == TextMatch.Normalize(a.Name))?.Id;
                }

                if (id is null)
                {
                    return new List<(CardItem, string)>();
                }

                var artist = await _yt.GetArtistAsync(id, ct).ConfigureAwait(false);
                return artist.Shelves.SelectMany(s => s.Items)
                    .Where(i => i.Type is "album" or "single" && i.Subtitle is not null && (i.Subtitle.Contains(year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) || (DateTime.UtcNow.Month <= 2 && i.Subtitle.Contains((year - 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))))
                    .Select(i => (i, a.Name))
                    .ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Release radar lookup failed for {Artist}", a.Name);
                return new List<(CardItem, string)>();
            }
        }).ToList();

        foreach (var t in tasks)
        {
            releases.AddRange(await t.ConfigureAwait(false));
        }

        var tracks = new List<TrackInfo>();
        foreach (var (card, _) in releases.DistinctBy(r => r.Card.Id).Take(15))
        {
            try
            {
                var album = await _yt.GetAlbumAsync(card.Id, ct).ConfigureAwait(false);
                tracks.AddRange(album.Tracks.Take(card.Type == "single" ? 2 : 3));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Album lookup failed for {Id}", card.Id);
            }

            if (tracks.Count >= len)
            {
                break;
            }
        }

        return new PlaylistInfo { Title = "Release Radar", Description = "Catch all the latest music from artists you follow and love.", Tracks = tracks.Take(len).Select(t => _radio.Localize(user, t)).ToList() };
    }

    private PlaylistInfo OnRepeat(User user, int len)
    {
        var since = DateTime.UtcNow.AddDays(-30);
        var counts = new Dictionary<string, (TrackInfo Track, int Count)>();
        var data = _store.Get(user.Id);
        lock (data)
        {
            foreach (var h in data.History.Where(h => h.PlayedAt > since && !h.Skipped))
            {
                var t = new TrackInfo { Source = h.VideoId is null ? "local" : "youtube", VideoId = h.VideoId, ItemId = h.ItemId, Title = h.Title, Artists = h.Artists, Thumbnail = h.Thumbnail };
                if (h.VideoId is null && h.ItemId is { } iid && _local.GetItem(iid) is MediaBrowser.Controller.Entities.Audio.Audio a)
                {
                    t = LocalLibraryService.ToTrack(a);
                }

                var k = PlaylistService.Signature(t);
                counts[k] = counts.TryGetValue(k, out var e) ? (e.Track, e.Count + 1) : (t, 1);
            }
        }

        foreach (var item in _local.GetRecentlyPlayed(user, 200))
        {
            var t = LocalLibraryService.ToTrack(item);
            var k = PlaylistService.Signature(t);
            counts[k] = counts.TryGetValue(k, out var e) ? (e.Track, e.Count + 1) : (t, 1);
        }

        var tracks = counts.Values.Where(c => c.Count >= 2 || counts.Count < len).OrderByDescending(c => c.Count).Select(c => c.Track).Take(len).ToList();
        return new PlaylistInfo { Title = "On Repeat", Description = "Songs you've had on repeat lately.", Tracks = tracks };
    }

    private PlaylistInfo Rewind(User user, int len, Random rng)
    {
        var top = _local.GetTopPlayed(user, 500);
        var tracks = top.Select(i => (Item: i, Track: LocalLibraryService.ToTrack(i))).ToList();

        var recentKeys = _local.GetRecentlyPlayed(user, 300).Select(i => i.Id).ToHashSet();
        var picks = tracks.Where(t => !recentKeys.Contains(t.Item.Id)).Take(len * 2).OrderBy(_ => rng.Next()).Take(len).Select(t => t.Track).ToList();
        if (picks.Count < len / 2)
        {
            picks = tracks.Skip(10).OrderBy(_ => rng.Next()).Take(len).Select(t => t.Track).ToList();
        }

        return new PlaylistInfo { Title = "Repeat Rewind", Description = "Past favourites you haven't played in a while.", Tracks = picks };
    }

    private async Task<PlaylistInfo> ArtistMixAsync(User user, string artist, int len, Random rng, CancellationToken ct)
    {
        var st = await _radio.StartAsync(user, new RadioSeed { Type = "artist", Id = artist.StartsWith("UC", StringComparison.Ordinal) ? artist : null, Name = artist }, ct).ConfigureAwait(false);
        return new PlaylistInfo { Title = st.Title.Replace(" Radio", " Mix", StringComparison.Ordinal), Thumbnail = st.Thumbnail, Tracks = st.Tracks.Take(len).ToList() };
    }

    private HashSet<string> KnownSignatures(User user)
    {
        var known = new HashSet<string>();
        foreach (var i in _local.GetTopPlayed(user, 2000))
        {
            known.Add(PlaylistService.Signature(LocalLibraryService.ToTrack(i)));
        }

        foreach (var i in _local.GetFavorites(user))
        {
            known.Add(PlaylistService.Signature(LocalLibraryService.ToTrack(i)));
        }

        var data = _store.Get(user.Id);
        lock (data)
        {
            foreach (var h in data.History)
            {
                known.Add(PlaylistService.Signature(new TrackInfo { Title = h.Title, Artists = h.Artists }));
            }

            foreach (var t in data.Tracks.Values)
            {
                known.Add(PlaylistService.Signature(t.Track));
            }
        }

        return known;
    }

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 23;
            foreach (var c in s)
            {
                h = (h * 31) + c;
            }

            return h & 0x7FFFFFFF;
        }
    }
}
