using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Playlists;
using Jellyfin.Plugin.Resonance.Scrobbling;
using Jellyfin.Plugin.Resonance.Streaming;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Body for saving tracks.</summary>
public sealed class TracksBody
{
    /// <summary>Gets or sets the tracks.</summary>
    public List<TrackInfo> Tracks { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether to force (downloads) or skip duplicates (playlists).</summary>
    public bool Force { get; set; }
}

/// <summary>Body for like/unlike.</summary>
public sealed class LikeBody
{
    /// <summary>Gets or sets the track.</summary>
    public TrackInfo Track { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether the track is liked.</summary>
    public bool Liked { get; set; } = true;
}

/// <summary>Body for dislike.</summary>
public sealed class DislikeBody
{
    /// <summary>Gets or sets the track key.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the track is disliked.</summary>
    public bool Disliked { get; set; } = true;
}

/// <summary>Body for play reports.</summary>
public sealed class PlayedBody
{
    /// <summary>Gets or sets the track.</summary>
    public TrackInfo Track { get; set; } = new();

    /// <summary>Gets or sets seconds listened.</summary>
    public int Seconds { get; set; }

    /// <summary>Gets or sets a value indicating whether the track was skipped.</summary>
    public bool Skipped { get; set; }

    /// <summary>Gets or sets the play context (e.g. "playlist:…", "radio:…").</summary>
    public string? Context { get; set; }

    /// <summary>Gets or sets which Resonance app played it ("web", "desktop", "android", …).</summary>
    public string? Client { get; set; }

    /// <summary>Gets or sets when the listen ended, in Unix seconds, for plays reported late (the apps queue them while offline). Unset means now.</summary>
    public long? PlayedAt { get; set; }
}

/// <summary>"Your Library": saved tracks, albums, followed artists, likes and history.</summary>
[Authorize]
public sealed class LibraryController : ResonanceControllerBase
{
    private readonly UserDataStore _store;
    private readonly StreamingLibraryService _streaming;
    private readonly LocalLibraryService _local;
    private readonly PlaylistService _playlists;
    private readonly YtMusicClient _yt;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ScrobbleStore _scrobbles;

    /// <summary>Initializes a new instance of the <see cref="LibraryController"/> class.</summary>
    /// <param name="store">Store.</param>
    /// <param name="streaming">Streaming library.</param>
    /// <param name="local">Local library.</param>
    /// <param name="playlists">Playlists.</param>
    /// <param name="yt">YT Music.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="scrobbles">Scrobble store.</param>
    public LibraryController(UserDataStore store, StreamingLibraryService streaming, LocalLibraryService local, PlaylistService playlists, YtMusicClient yt, ILibraryManager libraryManager, IUserDataManager userDataManager, ScrobbleStore scrobbles)
    {
        _scrobbles = scrobbles;
        _store = store;
        _streaming = streaming;
        _local = local;
        _playlists = playlists;
        _yt = yt;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
    }

    /// <summary>Information about the current user and what they may do.</summary>
    /// <returns>Info.</returns>
    [HttpGet("Me")]
    public IActionResult Me()
    {
        var user = CurrentUser;
        var cfg = Plugin.Instance!.Configuration;
        return Json(new
        {
            id = user.Id,
            name = user.Username,
            imageTag = ImageTag(user),
            isAdmin = IsAdmin,
            canDownload = !string.IsNullOrWhiteSpace(cfg.DownloadPath) && (cfg.AllowUserDownloads || IsAdmin),
            version = Plugin.Instance.Version.ToString(),
        });
    }

    /// <summary>A tag that changes when the user's Jellyfin profile picture changes, or null without one.</summary>
    private static string? ImageTag(Jellyfin.Database.Implementations.Entities.User user)
        => user.ProfileImage is { } img ? img.LastModified.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>Other users on this server (for sharing and blends).</summary>
    /// <returns>Users.</returns>
    [HttpGet("Users")]
    public IActionResult Users()
    {
        var me = CurrentUserId;
        return Json(UserManager.GetUsers()
            .Where(u => u.Id != me)
            .Select(u => new { id = u.Id, name = u.Username, imageTag = ImageTag(u) })
            .OrderBy(u => u.name, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    /// <summary>Library overview: playlists, albums, artists and counts.</summary>
    /// <returns>Overview.</returns>
    [HttpGet("Library")]
    public IActionResult Overview()
    {
        var user = CurrentUser;
        var data = _store.Get(user.Id);
        List<SavedAlbum> albums;
        List<FollowedArtist> artists;
        int saved;
        lock (data)
        {
            albums = data.Albums.Values.OrderByDescending(a => a.AddedAt).ToList();
            artists = data.Artists.Values.OrderByDescending(a => a.AddedAt).ToList();
            saved = data.Tracks.Values.Count(t => t.InLibrary);
        }

        return Json(new
        {
            likedCount = _local.GetFavorites(user).Count,
            savedCount = saved,
            playlists = _playlists.List(user),
            albums = albums.Select(ToCard).ToList(),
            artists = artists.Select(ToCard).ToList(),
        });
    }

    /// <summary>Liked songs (Jellyfin favourites, local and streaming).</summary>
    /// <returns>Tracks.</returns>
    [HttpGet("Library/Liked")]
    public IActionResult Liked()
    {
        var user = CurrentUser;
        var tracks = _local.ToTracks(_local.GetFavorites(user), user);
        _streaming.Annotate(user, tracks);
        return Json(tracks);
    }

    /// <summary>Streaming tracks saved to the library.</summary>
    /// <returns>Tracks.</returns>
    [HttpGet("Library/Tracks")]
    public IActionResult SavedTracks()
    {
        var user = CurrentUser;
        var data = _store.Get(user.Id);
        List<TrackInfo> tracks;
        lock (data)
        {
            tracks = data.Tracks.Values.Where(t => t.InLibrary).OrderByDescending(t => t.AddedAt).Select(t => t.Track.Clone()).ToList();
        }

        _streaming.Annotate(user, tracks);
        return Json(tracks);
    }

    /// <summary>Saves streaming tracks to the library.</summary>
    /// <param name="body">Tracks.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Video id → item id.</returns>
    [HttpPost("Library/Tracks")]
    public async Task<IActionResult> SaveTracks([FromBody] TracksBody body, CancellationToken ct)
        => Json(await _streaming.SaveTracksAsync(CurrentUser, body.Tracks, true, ct).ConfigureAwait(false));

    /// <summary>Removes a streaming track from the library.</summary>
    /// <param name="videoId">Video id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Library/Tracks/{videoId}")]
    public async Task<IActionResult> UnsaveTrack([FromRoute] string videoId)
    {
        await _streaming.UnsaveTrackAsync(CurrentUser, videoId).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Local albums in the user's Jellyfin libraries.</summary>
    /// <param name="sort">"added", "name", "artist" or "year".</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Cards.</returns>
    [HttpGet("Library/LocalAlbums")]
    public IActionResult LocalAlbums([FromQuery] string? sort, [FromQuery] int limit = 1000)
    {
        var user = CurrentUser;
        var order = sort switch
        {
            "name" => new[] { (ItemSortBy.SortName, SortOrder.Ascending) },
            "artist" => new[] { (ItemSortBy.AlbumArtist, SortOrder.Ascending), (ItemSortBy.ProductionYear, SortOrder.Ascending) },
            "year" => new[] { (ItemSortBy.ProductionYear, SortOrder.Descending) },
            _ => new[] { (ItemSortBy.DateCreated, SortOrder.Descending) },
        };
        var albums = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true,
            OrderBy = order,
            Limit = Math.Clamp(limit, 1, 5000),
        }).OfType<MusicAlbum>().Select(LocalLibraryService.ToCard).ToList();
        return Json(albums);
    }

    /// <summary>Local artists in the user's Jellyfin libraries.</summary>
    /// <param name="limit">Limit.</param>
    /// <returns>Cards.</returns>
    [HttpGet("Library/LocalArtists")]
    public IActionResult LocalArtists([FromQuery] int limit = 2000)
    {
        var user = CurrentUser;
        var artists = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicArtist },
            Recursive = true,
            OrderBy = new[] { (ItemSortBy.SortName, SortOrder.Ascending) },
            Limit = Math.Clamp(limit, 1, 10000),
        }).OfType<MusicArtist>().Select(LocalLibraryService.ToCard).ToList();
        return Json(artists);
    }

    /// <summary>Saves a YouTube Music album to the library.</summary>
    /// <param name="id">Album browse id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>No content.</returns>
    [HttpPost("Library/Albums/{id}")]
    public async Task<IActionResult> SaveAlbum([FromRoute] string id, CancellationToken ct)
    {
        var album = await _yt.GetAlbumAsync(id, ct).ConfigureAwait(false);
        album.Id ??= id;
        await _streaming.SaveAlbumAsync(CurrentUser, album, ct).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Removes a saved album.</summary>
    /// <param name="id">Album id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Library/Albums/{id}")]
    public async Task<IActionResult> UnsaveAlbum([FromRoute] string id)
    {
        await _streaming.UnsaveAlbumAsync(CurrentUser, id).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Follows an artist.</summary>
    /// <param name="artist">Artist.</param>
    /// <returns>No content.</returns>
    [HttpPost("Library/Artists")]
    public async Task<IActionResult> Follow([FromBody] FollowedArtist artist)
    {
        if (artist.Id is null && artist.ItemId is null)
        {
            throw new ArgumentException("Artist id required");
        }

        artist.AddedAt = DateTime.UtcNow;
        await _streaming.FollowArtistAsync(CurrentUser, artist).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Unfollows an artist.</summary>
    /// <param name="key">Browse id, "jf:{guid}" or artist name.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Library/Artists/{key}")]
    public async Task<IActionResult> Unfollow([FromRoute] string key)
    {
        key = Uri.UnescapeDataString(key);
        await _store.UpdateAsync(CurrentUserId, d =>
        {
            var removed = d.Artists.Remove(key);
            if (Guid.TryParse(key, out var g))
            {
                removed |= d.Artists.Remove("jf:" + g.ToString("N"));
            }

            foreach (var k in d.Artists.Where(a => a.Value.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(a => a.Key).ToList())
            {
                removed |= d.Artists.Remove(k);
            }

            return removed;
        }).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Likes or unlikes a track (local or streaming). Liking a streaming track also saves it.</summary>
    /// <param name="body">Body.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The item id.</returns>
    [HttpPost("Library/Like")]
    public async Task<IActionResult> Like([FromBody] LikeBody body, CancellationToken ct)
    {
        var user = CurrentUser;
        var t = body.Track;
        Guid? id = null;
        if (t.Source == "local" && t.ItemId is { } li)
        {
            id = li;
        }
        else if (YtDlpService.IsValidVideoId(t.VideoId))
        {
            if (body.Liked)
            {
                var map = await _streaming.SaveTracksAsync(user, new[] { t }, true, ct).ConfigureAwait(false);
                id = map.TryGetValue(t.VideoId!, out var g) ? g : null;
            }
            else
            {
                var map = await _streaming.EnsureChannelItemsAsync(user, new[] { t.VideoId! }, ct).ConfigureAwait(false);
                id = map.TryGetValue(t.VideoId!, out var g) ? g : null;
            }
        }
        else if (t.ItemId is { } ci)
        {
            id = ci;
        }

        if (id is null)
        {
            throw new ArgumentException("Track cannot be liked");
        }

        _streaming.SetLiked(user, id.Value, body.Liked);
        return Json(new { itemId = id, liked = body.Liked });
    }

    /// <summary>Marks a track as "not interested" (excluded from radio and mixes).</summary>
    /// <param name="body">Body.</param>
    /// <returns>No content.</returns>
    [HttpPost("Library/Dislike")]
    public async Task<IActionResult> Dislike([FromBody] DislikeBody body)
    {
        await _store.UpdateAsync(CurrentUserId, d => body.Disliked ? d.Disliked.Add(body.Key) : d.Disliked.Remove(body.Key)).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Reports a play (for history, recommendations and play counts).</summary>
    /// <param name="body">Body.</param>
    /// <returns>No content.</returns>
    [HttpPost("Played")]
    public async Task<IActionResult> Played([FromBody] PlayedBody body)
    {
        var user = CurrentUser;
        var t = body.Track;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // a late report keeps its own time, if it's believable: not in the future, and not older than 30 days
        var ended = body.PlayedAt is { } at && at <= now + 60 && at >= now - (30 * 86400) ? Math.Min(at, now) : now;
        await _store.UpdateAsync(user.Id, d =>
        {
            var ev = new PlayEvent
            {
                Key = t.Key,
                VideoId = t.VideoId,
                ItemId = t.ItemId,
                Title = t.Title,
                Artists = t.Artists,
                Album = t.Album?.Name,
                Thumbnail = t.Thumbnail,
                Seconds = body.Seconds,
                Skipped = body.Skipped,
                Context = body.Context,
                PlayedAt = DateTimeOffset.FromUnixTimeSeconds(ended).UtcDateTime,
            };
            // the history is oldest first; a late report goes in its place
            var i = d.History.Count;
            while (i > 0 && d.History[i - 1].PlayedAt > ev.PlayedAt)
            {
                i--;
            }

            d.History.Insert(i, ev);
            if (d.History.Count > 5000)
            {
                d.History.RemoveRange(0, d.History.Count - 5000);
            }

            return true;
        }).ConfigureAwait(false);

        if (!body.Skipped && ScrobbleStore.Qualifies(t.Duration, body.Seconds) && t.Artists.Count > 0)
        {
            var client = body.Client is { Length: > 0 and <= 32 } c && c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') ? c.ToLowerInvariant() : "web";
            var s = ScrobblesController.FromTrack(t, "resonance:" + client);
            s.PlayedAt = ended - Math.Max(0, body.Seconds);
            _scrobbles.Add(user.Id, s, body.Seconds);
        }

        if (!body.Skipped && t.ItemId is { } id && _libraryManager.GetItemById(id) is { } item)
        {
            var ud = _userDataManager.GetUserData(user, item);
            if (ud is not null)
            {
                ud.PlayCount++;
                ud.Played = true;
                ud.LastPlayedDate = DateTime.UtcNow;
                ud.PlaybackPositionTicks = 0;
                _userDataManager.SaveUserData(user, item, ud, UserDataSaveReason.PlaybackFinished, CancellationToken.None);
            }
        }

        return NoContent();
    }

    /// <summary>Fills stream URLs and per-user flags on tracks (e.g. a restored queue whose URLs expired).</summary>
    /// <param name="body">Tracks.</param>
    /// <returns>The annotated tracks.</returns>
    [HttpPost("Annotate")]
    public IActionResult Annotate([FromBody] TracksBody body)
    {
        _streaming.Annotate(CurrentUser, body.Tracks);
        return Json(body.Tracks);
    }

    /// <summary>Listening history, newest first.</summary>
    /// <param name="limit">Limit.</param>
    /// <returns>Events.</returns>
    [HttpGet("History")]
    public IActionResult History([FromQuery] int limit = 200)
    {
        var data = _store.Get(CurrentUserId);
        lock (data)
        {
            return Json(Enumerable.Reverse(data.History).Take(Math.Clamp(limit, 1, 5000)).ToList());
        }
    }

    /// <summary>Clears listening history.</summary>
    /// <returns>No content.</returns>
    [HttpDelete("History")]
    public async Task<IActionResult> ClearHistory()
    {
        await _store.UpdateAsync(CurrentUserId, d =>
        {
            d.History.Clear();
            return true;
        }).ConfigureAwait(false);
        return NoContent();
    }

    private static CardItem ToCard(SavedAlbum a) => new()
    {
        Type = "album",
        Id = a.Id,
        Source = "youtube",
        Title = a.Title,
        Subtitle = string.Join(", ", a.Artists.Select(x => x.Name)) + (a.Year is { } y ? " • " + y : string.Empty),
        Thumbnail = a.Thumbnail,
    };

    private static CardItem ToCard(FollowedArtist a) => new()
    {
        Type = "artist",
        Id = a.Id ?? a.ItemId?.ToString("N") ?? string.Empty,
        Source = a.Id is null ? "local" : "youtube",
        Title = a.Name,
        Subtitle = "Artist",
        Thumbnail = a.Thumbnail,
    };
}
