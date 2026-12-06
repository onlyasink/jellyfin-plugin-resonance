using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Resonance.Models;

/// <summary>Reference to an artist, either on YouTube Music, in Jellyfin, or both.</summary>
public sealed class ArtistRef
{
    /// <summary>Gets or sets the artist name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the YouTube Music browse id (UC... / MPLA...).</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the Jellyfin item id, if the artist exists locally.</summary>
    public Guid? ItemId { get; set; }
}

/// <summary>Reference to an album.</summary>
public sealed class AlbumRef
{
    /// <summary>Gets or sets the album name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the YouTube Music browse id (MPREb_...).</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the Jellyfin item id, if the album exists locally.</summary>
    public Guid? ItemId { get; set; }
}

/// <summary>A playable track from either the local library or YouTube Music.</summary>
public sealed class TrackInfo
{
    /// <summary>Gets or sets the source: "local" or "youtube".</summary>
    public string Source { get; set; } = "youtube";

    /// <summary>Gets the unique key ("jf:{guid}" or "yt:{videoId}").</summary>
    public string Key => Source == "local" && ItemId.HasValue ? "jf:" + ItemId.Value.ToString("N") : "yt:" + VideoId;

    /// <summary>Gets or sets the YouTube video id.</summary>
    public string? VideoId { get; set; }

    /// <summary>Gets or sets the Jellyfin item id (local file, or streaming channel item).</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the artists.</summary>
    public List<ArtistRef> Artists { get; set; } = new();

    /// <summary>Gets or sets the album.</summary>
    public AlbumRef? Album { get; set; }

    /// <summary>Gets or sets the duration in seconds.</summary>
    public int? Duration { get; set; }

    /// <summary>Gets or sets the thumbnail / cover URL.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets a value indicating whether the track is explicit.</summary>
    public bool Explicit { get; set; }

    /// <summary>Gets or sets the release year.</summary>
    public int? Year { get; set; }

    /// <summary>Gets or sets the track number on its album.</summary>
    public int? TrackNumber { get; set; }

    /// <summary>Gets or sets the YouTube music video type (ATV = audio track, OMV = official video, UGC = user upload).</summary>
    public string? VideoType { get; set; }

    /// <summary>Gets or sets genres (local tracks).</summary>
    public List<string>? Genres { get; set; }

    /// <summary>Gets or sets a value indicating whether the track is saved in the user's library (per-user, response only).</summary>
    public bool? Saved { get; set; }

    /// <summary>Gets or sets a value indicating whether the track is liked/favourited (per-user, response only).</summary>
    public bool? Liked { get; set; }

    /// <summary>Gets or sets a value indicating whether a local file exists for this track (response only).</summary>
    public bool? Downloaded { get; set; }

    /// <summary>Gets or sets the URL the web player streams from (response only).</summary>
    public string? StreamUrl { get; set; }

    /// <summary>Gets the primary artist display string.</summary>
    [JsonIgnore]
    public string ArtistNames => string.Join(", ", Artists.Select(a => a.Name));

    /// <summary>Creates a shallow copy.</summary>
    /// <returns>The copy.</returns>
    public TrackInfo Clone() => (TrackInfo)MemberwiseClone();
}

/// <summary>An album with tracks.</summary>
public sealed class AlbumInfo
{
    /// <summary>Gets or sets the browse id.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the OLAK audio playlist id.</summary>
    public string? PlaylistId { get; set; }

    /// <summary>Gets or sets the Jellyfin item id for local albums.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets the source ("local" / "youtube").</summary>
    public string Source { get; set; } = "youtube";

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the album type (Album, Single, EP).</summary>
    public string? Type { get; set; }

    /// <summary>Gets or sets the artists.</summary>
    public List<ArtistRef> Artists { get; set; } = new();

    /// <summary>Gets or sets the year.</summary>
    public int? Year { get; set; }

    /// <summary>Gets or sets the cover.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the tracks.</summary>
    public List<TrackInfo> Tracks { get; set; } = new();

    /// <summary>Gets or sets other versions / related albums.</summary>
    public List<CardItem> Related { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether the album is saved (response only).</summary>
    public bool? Saved { get; set; }
}

/// <summary>Artist page.</summary>
public sealed class ArtistInfo
{
    /// <summary>Gets or sets the browse id.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the Jellyfin item id for local artists.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the image.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets the biography.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the subscriber / listener text.</summary>
    public string? Subscribers { get; set; }

    /// <summary>Gets or sets the artist radio playlist id.</summary>
    public string? RadioId { get; set; }

    /// <summary>Gets or sets the artist shuffle playlist id.</summary>
    public string? ShuffleId { get; set; }

    /// <summary>Gets or sets the "all songs" playlist id.</summary>
    public string? SongsPlaylistId { get; set; }

    /// <summary>Gets or sets the top songs.</summary>
    public List<TrackInfo> TopSongs { get; set; } = new();

    /// <summary>Gets or sets the remaining shelves (albums, singles, related artists ...).</summary>
    public List<Shelf> Shelves { get; set; } = new();

    /// <summary>Gets or sets tracks the user has in the local library by this artist.</summary>
    public List<TrackInfo> LocalTracks { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether the user follows this artist (response only).</summary>
    public bool? Following { get; set; }
}

/// <summary>A remote (YouTube Music) or local playlist.</summary>
public sealed class PlaylistInfo
{
    /// <summary>Gets or sets the id (YT playlist id or Jellyfin guid).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the source.</summary>
    public string Source { get; set; } = "youtube";

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the author/owner.</summary>
    public string? Author { get; set; }

    /// <summary>Gets or sets the image.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets the track count.</summary>
    public int? TrackCount { get; set; }

    /// <summary>Gets or sets the total duration in seconds.</summary>
    public int? Duration { get; set; }

    /// <summary>Gets or sets the tracks.</summary>
    public List<TrackInfo> Tracks { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether the current user can edit (local playlists).</summary>
    public bool? CanEdit { get; set; }

    /// <summary>Gets or sets a value indicating whether the cover was chosen by a user rather than generated from the songs.</summary>
    public bool? CustomImage { get; set; }

    /// <summary>Gets or sets a value indicating whether the playlist is public on this server.</summary>
    public bool? IsPublic { get; set; }

    /// <summary>Gets or sets the owner user id (local playlists).</summary>
    public Guid? OwnerId { get; set; }

    /// <summary>Gets or sets users the playlist is shared with.</summary>
    public List<ShareInfo>? Shares { get; set; }
}

/// <summary>Playlist share entry.</summary>
public sealed class ShareInfo
{
    /// <summary>Gets or sets the user id.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the user name.</summary>
    public string? UserName { get; set; }

    /// <summary>Gets or sets a value indicating whether the user can edit.</summary>
    public bool CanEdit { get; set; }
}

/// <summary>A generic card in a shelf (album, artist, playlist, song, mix ...).</summary>
public sealed class CardItem
{
    /// <summary>Gets or sets the type: song, video, album, single, artist, playlist, mix, radio, category.</summary>
    public string Type { get; set; } = "song";

    /// <summary>Gets or sets the identifier (browse id, playlist id, video id, Jellyfin guid or generated mix id).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the source ("youtube", "local", "generated").</summary>
    public string Source { get; set; } = "youtube";

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the subtitle.</summary>
    public string? Subtitle { get; set; }

    /// <summary>Gets or sets the image.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets the track payload for song cards.</summary>
    public TrackInfo? Track { get; set; }

    /// <summary>Gets or sets an extra parameter (e.g. mood params).</summary>
    public string? Params { get; set; }

    /// <summary>Gets or sets an accent colour for generated cards.</summary>
    public string? Color { get; set; }
}

/// <summary>A titled row of cards.</summary>
public sealed class Shelf
{
    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the subtitle / strapline.</summary>
    public string? Subtitle { get; set; }

    /// <summary>Gets or sets the cards.</summary>
    public List<CardItem> Items { get; set; } = new();

    /// <summary>Gets or sets a browse id that lists more of this shelf.</summary>
    public string? MoreId { get; set; }

    /// <summary>Gets or sets browse params for <see cref="MoreId"/>.</summary>
    public string? MoreParams { get; set; }

    /// <summary>Gets or sets the layout hint ("cards", "list", "chips").</summary>
    public string Layout { get; set; } = "cards";
}

/// <summary>Combined search results.</summary>
public sealed class SearchResults
{
    /// <summary>Gets or sets the top result.</summary>
    public CardItem? Top { get; set; }

    /// <summary>Gets or sets songs.</summary>
    public List<TrackInfo> Songs { get; set; } = new();

    /// <summary>Gets or sets videos.</summary>
    public List<TrackInfo> Videos { get; set; } = new();

    /// <summary>Gets or sets albums.</summary>
    public List<CardItem> Albums { get; set; } = new();

    /// <summary>Gets or sets artists.</summary>
    public List<CardItem> Artists { get; set; } = new();

    /// <summary>Gets or sets playlists.</summary>
    public List<CardItem> Playlists { get; set; } = new();

    /// <summary>Gets or sets matches from the local library.</summary>
    public List<TrackInfo> LocalTracks { get; set; } = new();

    /// <summary>Gets or sets local albums.</summary>
    public List<CardItem> LocalAlbums { get; set; } = new();

    /// <summary>Gets or sets local artists.</summary>
    public List<CardItem> LocalArtists { get; set; } = new();

    /// <summary>Gets or sets local playlists.</summary>
    public List<CardItem> LocalPlaylists { get; set; } = new();
}

/// <summary>Watch/radio queue.</summary>
public sealed class WatchPlaylist
{
    /// <summary>Gets or sets the tracks.</summary>
    public List<TrackInfo> Tracks { get; set; } = new();

    /// <summary>Gets or sets the playlist id of the queue.</summary>
    public string? PlaylistId { get; set; }

    /// <summary>Gets or sets the lyrics browse id.</summary>
    public string? LyricsId { get; set; }

    /// <summary>Gets or sets the related-content browse id.</summary>
    public string? RelatedId { get; set; }

    /// <summary>Gets or sets the continuation token.</summary>
    public string? Continuation { get; set; }
}

/// <summary>Lyrics.</summary>
public sealed class LyricsInfo
{
    /// <summary>Gets or sets the plain lyrics.</summary>
    public string? Plain { get; set; }

    /// <summary>Gets or sets time-synced lyrics in LRC format.</summary>
    public string? Synced { get; set; }

    /// <summary>Gets or sets the source attribution.</summary>
    public string? Source { get; set; }
}
