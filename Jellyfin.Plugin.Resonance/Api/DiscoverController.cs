using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Discovery;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Discovery endpoints: home, search, artists, albums, playlists, browse, lyrics.</summary>
[Authorize]
public sealed class DiscoverController : ResonanceControllerBase
{
    private readonly YtMusicClient _yt;
    private readonly LocalLibraryService _local;
    private readonly StreamingLibraryService _streaming;
    private readonly RecommendationService _recs;
    private readonly LyricsService _lyrics;
    private readonly UserDataStore _store;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<DiscoverController> _logger;

    /// <summary>Initializes a new instance of the <see cref="DiscoverController"/> class.</summary>
    /// <param name="yt">YT Music.</param>
    /// <param name="local">Local library.</param>
    /// <param name="streaming">Streaming library.</param>
    /// <param name="recs">Recommendations.</param>
    /// <param name="lyrics">Lyrics.</param>
    /// <param name="store">Store.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="logger">Logger.</param>
    public DiscoverController(YtMusicClient yt, LocalLibraryService local, StreamingLibraryService streaming, RecommendationService recs, LyricsService lyrics, UserDataStore store, ILibraryManager libraryManager, ILogger<DiscoverController> logger)
    {
        _yt = yt;
        _local = local;
        _streaming = streaming;
        _recs = recs;
        _lyrics = lyrics;
        _store = store;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>Personalised home page.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("Home")]
    public async Task<IActionResult> Home(CancellationToken ct)
    {
        var user = CurrentUser;
        var shelves = await _recs.GetHomeAsync(user, ct).ConfigureAwait(false);
        AnnotateShelves(user, shelves);
        return Json(shelves);
    }

    /// <summary>Generated mix ("daily:1", "discover", "release", "onrepeat", "rewind", "liked", "artist:X", "genre:X").</summary>
    /// <param name="id">Mix id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Playlist.</returns>
    [HttpGet("Mix/{*id}")]
    public async Task<IActionResult> Mix([FromRoute] string id, CancellationToken ct)
    {
        var user = CurrentUser;
        var mix = await _recs.GetMixAsync(user, id, ct).ConfigureAwait(false);
        _streaming.Annotate(user, mix.Tracks);
        return Json(mix);
    }

    /// <summary>Search YouTube Music and the local library.</summary>
    /// <param name="q">Query.</param>
    /// <param name="filter">Optional filter (songs, videos, albums, artists, playlists, featured, local).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Results.</returns>
    [HttpGet("Search")]
    public async Task<IActionResult> Search([FromQuery] string q, [FromQuery] string? filter, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return Json(new SearchResults());
        }

        var user = CurrentUser;
        q = q.Trim();
        _ = _store.UpdateAsync(user.Id, d =>
        {
            d.RecentSearches.RemoveAll(s => s.Equals(q, StringComparison.OrdinalIgnoreCase));
            d.RecentSearches.Insert(0, q);
            if (d.RecentSearches.Count > 20)
            {
                d.RecentSearches.RemoveRange(20, d.RecentSearches.Count - 20);
            }

            return true;
        });

        var f = (filter ?? string.Empty).ToLowerInvariant() switch
        {
            "songs" => YtSearchFilter.Songs,
            "videos" => YtSearchFilter.Videos,
            "albums" => YtSearchFilter.Albums,
            "artists" => YtSearchFilter.Artists,
            "playlists" => YtSearchFilter.CommunityPlaylists,
            "featured" => YtSearchFilter.FeaturedPlaylists,
            _ => YtSearchFilter.None,
        };

        if (f != YtSearchFilter.None)
        {
            var shelves = await _yt.SearchAsync(q, f, 50, ct).ConfigureAwait(false);
            AnnotateShelves(user, shelves);
            return Json(shelves);
        }

        SearchResults results;
        if (filter == "local")
        {
            results = new SearchResults();
        }
        else
        {
            try
            {
                results = await _yt.SearchAllAsync(q, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "YouTube Music search failed");
                results = new SearchResults();
            }
        }

        _local.Search(user, q, results);
        _streaming.Annotate(user, results.Songs.Concat(results.Videos).Concat(results.LocalTracks), checkLocalCopies: true);
        if (results.Top?.Track is { } top)
        {
            _streaming.Annotate(user, new[] { top });
        }

        return Json(results);
    }

    /// <summary>Search suggestions.</summary>
    /// <param name="q">Query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Suggestions.</returns>
    [HttpGet("Search/Suggestions")]
    public async Task<IActionResult> Suggestions([FromQuery] string q, CancellationToken ct)
    {
        try
        {
            return Json(await _yt.GetSuggestionsAsync(q, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Suggestions failed");
            return Json(Array.Empty<string>());
        }
    }

    /// <summary>Recent searches.</summary>
    /// <returns>Searches.</returns>
    [HttpGet("Search/Recent")]
    public IActionResult RecentSearches()
    {
        var d = _store.Get(CurrentUserId);
        lock (d)
        {
            return Json(d.RecentSearches.ToList());
        }
    }

    /// <summary>Clears recent searches.</summary>
    /// <returns>A task.</returns>
    [HttpDelete("Search/Recent")]
    public async Task<IActionResult> ClearRecentSearches()
    {
        await _store.UpdateAsync(CurrentUserId, d =>
        {
            d.RecentSearches.Clear();
            return true;
        }).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Artist page. A GUID id is a local Jellyfin artist; anything else is a YouTube Music channel id.</summary>
    /// <param name="id">Artist id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Artist.</returns>
    [HttpGet("Artist/{id}")]
    public async Task<IActionResult> Artist([FromRoute] string id, CancellationToken ct)
    {
        var user = CurrentUser;
        ArtistInfo artist;
        if (Guid.TryParse(id, out var gid))
        {
            var item = _libraryManager.GetItemById(gid) as MusicArtist ?? throw new KeyNotFoundException("Artist not found");
            artist = await LocalArtistAsync(user, item, ct).ConfigureAwait(false);
        }
        else if (id.StartsWith("name:", StringComparison.Ordinal))
        {
            var name = Uri.UnescapeDataString(id[5..]);
            var item = _local.FindArtist(user, name);
            if (item is not null)
            {
                artist = await LocalArtistAsync(user, item, ct).ConfigureAwait(false);
            }
            else
            {
                var ytId = await FindYouTubeArtistAsync(name, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Artist not found");
                artist = await _yt.GetArtistAsync(ytId, ct).ConfigureAwait(false);
            }
        }
        else
        {
            artist = await _yt.GetArtistAsync(id, ct).ConfigureAwait(false);
            var localArtist = _local.FindArtist(user, artist.Name);
            artist.ItemId = localArtist?.Id;
            artist.LocalTracks = _local.ToTracks(_local.GetTracksByArtist(user, artist.Name, 50), user);
        }

        var data = _store.Get(user.Id);
        lock (data)
        {
            artist.Following = (artist.Id is not null && data.Artists.ContainsKey(artist.Id))
                || (artist.ItemId is { } li && data.Artists.ContainsKey("jf:" + li.ToString("N")))
                || data.Artists.Values.Any(a => a.Name.Equals(artist.Name, StringComparison.OrdinalIgnoreCase));
        }

        _streaming.Annotate(user, artist.TopSongs.Concat(artist.LocalTracks));
        AnnotateShelves(user, artist.Shelves);
        return Json(artist);
    }

    /// <summary>Album page. A GUID id is a local album; anything else is a YouTube Music browse id (MPRE…) or OLAK playlist id.</summary>
    /// <param name="id">Album id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Album.</returns>
    [HttpGet("Album/{id}")]
    public async Task<IActionResult> Album([FromRoute] string id, CancellationToken ct)
    {
        var user = CurrentUser;
        AlbumInfo album;
        if (Guid.TryParse(id, out var gid))
        {
            var item = _libraryManager.GetItemById(gid) as MusicAlbum ?? throw new KeyNotFoundException("Album not found");
            album = LocalAlbum(user, item);
        }
        else
        {
            album = await _yt.GetAlbumAsync(id, ct).ConfigureAwait(false);
            var data = _store.Get(user.Id);
            lock (data)
            {
                album.Saved = album.Id is not null && data.Albums.ContainsKey(album.Id);
            }
        }

        _streaming.Annotate(user, album.Tracks);
        AnnotateCards(user, album.Related);
        return Json(album);
    }

    /// <summary>Remote (YouTube Music) playlist.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Playlist.</returns>
    [HttpGet("Remote/Playlist/{id}")]
    public async Task<IActionResult> RemotePlaylist([FromRoute] string id, CancellationToken ct)
    {
        var user = CurrentUser;
        var p = await _yt.GetPlaylistAsync(id, 1000, ct).ConfigureAwait(false);
        _streaming.Annotate(user, p.Tracks);
        return Json(p);
    }

    /// <summary>A track's metadata.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Track.</returns>
    [HttpGet("Track/{videoId}")]
    public async Task<IActionResult> Track([FromRoute] string videoId, CancellationToken ct)
    {
        var t = await _yt.GetTrackAsync(videoId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("Track not found");
        _streaming.Annotate(CurrentUser, new[] { t });
        return Json(t);
    }

    /// <summary>Related content for a track.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("Related/{videoId}")]
    public async Task<IActionResult> Related([FromRoute] string videoId, CancellationToken ct)
    {
        var shelves = await _yt.GetRelatedAsync(videoId, ct).ConfigureAwait(false);
        AnnotateShelves(CurrentUser, shelves);
        return Json(shelves);
    }

    /// <summary>Explore page (new releases, moods, charts).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("Explore")]
    public async Task<IActionResult> Explore(CancellationToken ct)
    {
        var shelves = await _yt.GetExploreAsync(ct).ConfigureAwait(false);
        AnnotateShelves(CurrentUser, shelves);
        return Json(shelves);
    }

    /// <summary>New releases.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("NewReleases")]
    public async Task<IActionResult> NewReleases(CancellationToken ct)
        => Json(await _yt.GetNewReleasesAsync(ct).ConfigureAwait(false));

    /// <summary>Moods and genres categories.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("Moods")]
    public async Task<IActionResult> Moods(CancellationToken ct)
        => Json(await _yt.GetMoodsAsync(ct).ConfigureAwait(false));

    /// <summary>Playlists for a mood/genre category.</summary>
    /// <param name="params">Category params.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("Moods/Playlists")]
    public async Task<IActionResult> MoodPlaylists([FromQuery(Name = "params")] string @params, CancellationToken ct)
        => Json(await _yt.GetMoodPlaylistsAsync(@params, ct).ConfigureAwait(false));

    /// <summary>Charts.</summary>
    /// <param name="country">Country code (default: configured region).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("Charts")]
    public async Task<IActionResult> Charts([FromQuery] string? country, CancellationToken ct)
    {
        var shelves = await _yt.GetChartsAsync(country, ct).ConfigureAwait(false);
        AnnotateShelves(CurrentUser, shelves);
        return Json(shelves);
    }

    /// <summary>Generic browse (for "more" links).</summary>
    /// <param name="browseId">Browse id.</param>
    /// <param name="params">Params.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Shelves.</returns>
    [HttpGet("Browse/{browseId}")]
    public async Task<IActionResult> Browse([FromRoute] string browseId, [FromQuery(Name = "params")] string? @params, CancellationToken ct)
    {
        var shelves = await _yt.BrowseAnyAsync(browseId, @params, ct).ConfigureAwait(false);
        AnnotateShelves(CurrentUser, shelves);
        return Json(shelves);
    }

    /// <summary>Lyrics for a track.</summary>
    /// <param name="track">Track.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Lyrics or 404.</returns>
    [HttpPost("Lyrics")]
    public async Task<IActionResult> Lyrics([FromBody] TrackInfo track, CancellationToken ct)
    {
        var lyrics = await _lyrics.GetAsync(track, ct).ConfigureAwait(false);
        return lyrics is null ? NotFound(new { error = "No lyrics found" }) : Json(lyrics);
    }

    private async Task<string?> FindYouTubeArtistAsync(string name, CancellationToken ct)
    {
        try
        {
            var shelves = await _yt.SearchAsync(name, YtSearchFilter.Artists, 5, ct).ConfigureAwait(false);
            var cards = shelves.SelectMany(s => s.Items).Where(c => c.Type == "artist" && c.Id is not null).ToList();
            var best = cards.FirstOrDefault(c => TextMatch.Normalize(c.Title) == TextMatch.Normalize(name))
                ?? cards.FirstOrDefault(c => TextMatch.Similarity(c.Title, name) >= 0.85);
            return best?.Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Artist lookup failed for {Name}", name);
            return null;
        }
    }

    private async Task<ArtistInfo> LocalArtistAsync(User user, MusicArtist item, CancellationToken ct)
    {
        var artist = new ArtistInfo
        {
            ItemId = item.Id,
            Name = item.Name,
            Thumbnail = item.HasImage(MediaBrowser.Model.Entities.ImageType.Primary) ? LocalLibraryService.ImageUrl(item.Id) : null,
            Description = item.Overview,
        };

        var tracks = _local.GetTracksByArtist(user, item.Name, 500);
        var data = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true,
            ArtistIds = new[] { item.Id },
            OrderBy = new[] { (ItemSortBy.ProductionYear, SortOrder.Descending), (ItemSortBy.SortName, SortOrder.Ascending) },
        }).OfType<MusicAlbum>().ToList();

        var localTracks = _local.ToTracks(tracks, user);
        artist.LocalTracks = localTracks;
        if (data.Count > 0)
        {
            artist.Shelves.Add(new Shelf { Title = "In your library", Items = data.Select(LocalLibraryService.ToCard).ToList() });
        }

        // Enrich with YouTube Music: top songs, singles, similar artists
        var ytId = await FindYouTubeArtistAsync(item.Name, ct).ConfigureAwait(false);
        if (ytId is not null)
        {
            try
            {
                var yt = await _yt.GetArtistAsync(ytId, ct).ConfigureAwait(false);
                artist.Id = yt.Id;
                artist.Thumbnail ??= yt.Thumbnail;
                artist.Description ??= yt.Description;
                artist.Subscribers = yt.Subscribers;
                artist.RadioId = yt.RadioId;
                artist.ShuffleId = yt.ShuffleId;
                artist.SongsPlaylistId = yt.SongsPlaylistId;
                artist.TopSongs = yt.TopSongs;
                artist.Shelves.AddRange(yt.Shelves);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not enrich local artist {Name}", item.Name);
            }
        }

        if (artist.TopSongs.Count == 0)
        {
            artist.TopSongs = localTracks.Take(10).ToList();
        }

        return artist;
    }

    private AlbumInfo LocalAlbum(User user, MusicAlbum album)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            ParentId = album.Id,
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
            OrderBy = new[] { (ItemSortBy.ParentIndexNumber, SortOrder.Ascending), (ItemSortBy.IndexNumber, SortOrder.Ascending), (ItemSortBy.SortName, SortOrder.Ascending) },
        }).OfType<AudioItem>().ToList();

        var artists = album.AlbumArtists.Count > 0 ? album.AlbumArtists : album.Artists;
        var info = new AlbumInfo
        {
            ItemId = album.Id,
            Source = "local",
            Title = album.Name,
            Type = items.Count <= 3 ? "Single" : "Album",
            Year = album.ProductionYear,
            Thumbnail = LocalLibraryService.ImageUrl(album.Id),
            Description = album.Overview,
            Artists = artists.Select(a => new ArtistRef { Name = a, ItemId = _local.FindArtist(user, a)?.Id }).ToList(),
            Tracks = _local.ToTracks(items, user),
            Saved = true,
        };

        var primary = artists.FirstOrDefault();
        if (primary is not null)
        {
            info.Related = _libraryManager.GetItemList(new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
                Recursive = true,
                AlbumArtistIds = _local.FindArtist(user, primary) is { } fa ? new[] { fa.Id } : Array.Empty<Guid>(),
                Limit = 12,
            }).OfType<MusicAlbum>().Where(a => a.Id != album.Id).Select(LocalLibraryService.ToCard).ToList();
        }

        return info;
    }

    private void AnnotateShelves(User user, IEnumerable<Shelf> shelves)
    {
        foreach (var s in shelves)
        {
            AnnotateCards(user, s.Items);
        }
    }

    private void AnnotateCards(User user, IEnumerable<CardItem> cards)
    {
        var tracks = cards.Where(c => c.Track is not null).Select(c => c.Track!).ToList();
        if (tracks.Count > 0)
        {
            _streaming.Annotate(user, tracks, checkLocalCopies: false);
        }
    }
}
