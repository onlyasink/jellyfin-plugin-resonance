using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.Resonance.Library;

/// <summary>Access to the Jellyfin music library: conversion, matching, search and listening stats.</summary>
public sealed class LocalLibraryService : IDisposable
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<LocalLibraryService> _logger;
    private readonly object _indexLock = new();
    private Dictionary<string, List<IndexEntry>>? _index;
    private Dictionary<string, List<IndexEntry>>? _titleIndex;
    private DateTime _indexBuilt = DateTime.MinValue;
    private bool _indexDirty;

    /// <summary>Initializes a new instance of the <see cref="LocalLibraryService"/> class.</summary>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="logger">Logger.</param>
    public LocalLibraryService(ILibraryManager libraryManager, IUserManager userManager, IUserDataManager userDataManager, ILogger<LocalLibraryService> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _logger = logger;
        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemRemoved += OnLibraryChanged;
    }

    private sealed record IndexEntry(Guid Id, string Title, List<string> Artists, int? Duration, string? Album);

    /// <summary>Gets a user by id.</summary>
    /// <param name="userId">User id.</param>
    /// <returns>The user.</returns>
    public User GetUser(Guid userId) => _userManager.GetUserById(userId) ?? throw new KeyNotFoundException("User not found");

    /// <summary>Gets an item by id.</summary>
    /// <param name="id">Item id.</param>
    /// <returns>Item or null.</returns>
    public BaseItem? GetItem(Guid id) => _libraryManager.GetItemById(id);

    // ============================================================ conversion

    /// <summary>Converts a Jellyfin audio item (library file or Resonance channel item) to a track.</summary>
    /// <param name="a">Audio item.</param>
    /// <param name="userData">Optional user data for liked state.</param>
    /// <returns>Track.</returns>
    public static TrackInfo ToTrack(AudioItem a, UserItemData? userData = null)
    {
        var isChannel = a.SourceType == SourceType.Channel;
        var albumEntity = isChannel ? null : a.AlbumEntity;
        var t = new TrackInfo
        {
            Source = isChannel ? "youtube" : "local",
            ItemId = a.Id,
            VideoId = isChannel ? a.ExternalId : a.GetProviderId("YouTubeMusic"),
            Title = a.Name ?? string.Empty,
            Artists = (a.Artists.Count > 0 ? a.Artists : a.AlbumArtists).Select(n => new ArtistRef { Name = n }).ToList(),
            Album = string.IsNullOrEmpty(a.Album) ? null : new AlbumRef { Name = a.Album, ItemId = albumEntity?.Id, Id = a.GetProviderId("YouTubeMusicAlbum") },
            Duration = a.RunTimeTicks.HasValue ? (int)TimeSpan.FromTicks(a.RunTimeTicks.Value).TotalSeconds : null,
            Year = a.ProductionYear,
            TrackNumber = a.IndexNumber,
            Genres = a.Genres?.ToList(),
            Liked = userData?.IsFavorite,
            Downloaded = !isChannel,
        };

        if (isChannel)
        {
            t.Thumbnail = a.GetImageInfo(MediaBrowser.Model.Entities.ImageType.Primary, 0)?.Path;
            if (t.Thumbnail is not null && !t.Thumbnail.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                t.Thumbnail = ImageUrl(a.Id);
            }
        }
        else if (a.HasImage(MediaBrowser.Model.Entities.ImageType.Primary))
        {
            t.Thumbnail = ImageUrl(a.Id);
        }
        else if (albumEntity is not null && albumEntity.HasImage(MediaBrowser.Model.Entities.ImageType.Primary))
        {
            t.Thumbnail = ImageUrl(albumEntity.Id);
        }

        return t;
    }

    /// <summary>Relative URL of an item's primary image.</summary>
    /// <param name="id">Item id.</param>
    /// <returns>URL relative to the server root.</returns>
    public static string ImageUrl(Guid id) => "Items/" + id.ToString("N") + "/Images/Primary?maxHeight=544&quality=90";

    /// <summary>Image URL that changes whenever the item's primary image changes, so browsers don't keep a stale copy.</summary>
    /// <param name="item">Item.</param>
    /// <returns>Relative URL, or null when the item has no primary image.</returns>
    public static string? VersionedImageUrl(BaseItem item)
    {
        var info = item.GetImageInfo(MediaBrowser.Model.Entities.ImageType.Primary, 0);
        return info is null ? null : ImageUrl(item.Id) + "&tag=" + info.DateModified.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Converts many audio items, attaching per-user favourite state.</summary>
    /// <param name="items">Items.</param>
    /// <param name="user">User (optional).</param>
    /// <returns>Tracks.</returns>
    public List<TrackInfo> ToTracks(IEnumerable<BaseItem> items, User? user)
    {
        var list = items.OfType<AudioItem>().ToList();
        Dictionary<Guid, UserItemData>? data = null;
        if (user is not null && list.Count > 0)
        {
            data = _userDataManager.GetUserDataBatch(list, user);
        }

        return list.Select(a => ToTrack(a, data is not null && data.TryGetValue(a.Id, out var d) ? d : null)).ToList();
    }

    /// <summary>Converts a local album to a card.</summary>
    /// <param name="album">Album.</param>
    /// <returns>Card.</returns>
    public static CardItem ToCard(MusicAlbum album) => new()
    {
        Type = "album",
        Source = "local",
        Id = album.Id.ToString("N"),
        Title = album.Name,
        Subtitle = string.Join(", ", album.AlbumArtists) + (album.ProductionYear.HasValue ? " • " + album.ProductionYear : string.Empty),
        Thumbnail = album.HasImage(MediaBrowser.Model.Entities.ImageType.Primary) ? ImageUrl(album.Id) : null,
    };

    /// <summary>Converts a local artist to a card.</summary>
    /// <param name="artist">Artist.</param>
    /// <returns>Card.</returns>
    public static CardItem ToCard(MusicArtist artist) => new()
    {
        Type = "artist",
        Source = "local",
        Id = artist.Id.ToString("N"),
        Title = artist.Name,
        Subtitle = "Artist",
        Thumbnail = artist.HasImage(MediaBrowser.Model.Entities.ImageType.Primary) ? ImageUrl(artist.Id) : null,
    };

    /// <summary>Converts a playlist to a card.</summary>
    /// <param name="p">Playlist.</param>
    /// <returns>Card.</returns>
    public static CardItem ToCard(Playlist p) => new()
    {
        Type = "playlist",
        Source = "local",
        Id = p.Id.ToString("N"),
        Title = p.Name,
        Subtitle = "Playlist",
        Thumbnail = VersionedImageUrl(p),
    };

    // ============================================================ queries

    /// <summary>Returns library audio items (files only, not channel items).</summary>
    /// <param name="user">User for access filtering (null = all).</param>
    /// <param name="configure">Additional query configuration.</param>
    /// <returns>Items.</returns>
    public IReadOnlyList<AudioItem> QueryAudio(User? user, Action<InternalItemsQuery>? configure = null)
    {
        var q = new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
            IsVirtualItem = false,
            SourceTypes = new[] { SourceType.Library },
        };
        configure?.Invoke(q);
        return _libraryManager.GetItemList(q).OfType<AudioItem>().ToList();
    }

    /// <summary>Searches the local library.</summary>
    /// <param name="user">User.</param>
    /// <param name="term">Search term.</param>
    /// <param name="results">Results to fill.</param>
    public void Search(User user, string term, SearchResults results)
    {
        results.LocalTracks = ToTracks(QueryAudio(user, q =>
        {
            q.SearchTerm = term;
            q.Limit = 20;
        }), user);

        results.LocalAlbums = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true,
            SearchTerm = term,
            Limit = 12,
        }).OfType<MusicAlbum>().Select(ToCard).ToList();

        results.LocalArtists = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicArtist },
            Recursive = true,
            SearchTerm = term,
            Limit = 8,
        }).OfType<MusicArtist>().Select(ToCard).ToList();

        results.LocalPlaylists = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Playlist },
            Recursive = true,
            SearchTerm = term,
            Limit = 100,
        }).OfType<Playlist>()
        .Where(p => (p.MediaType == MediaType.Audio || p.MediaType == MediaType.Unknown) && p.IsVisible(user)) // yours, public, or shared with you
        .Take(8)
        .Select(ToCard)
        .ToList();
    }

    /// <summary>Gets a user's most played tracks.</summary>
    /// <param name="user">User.</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Tracks.</returns>
    public IReadOnlyList<AudioItem> GetTopPlayed(User user, int limit = 200)
        => QueryAudioIncludingChannel(user, q =>
        {
            q.IsPlayed = true;
            q.OrderBy = new[] { (ItemSortBy.PlayCount, SortOrder.Descending), (ItemSortBy.DatePlayed, SortOrder.Descending) };
            q.Limit = limit;
        });

    /// <summary>Gets a user's recently played tracks.</summary>
    /// <param name="user">User.</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Tracks.</returns>
    public IReadOnlyList<AudioItem> GetRecentlyPlayed(User user, int limit = 100)
        => QueryAudioIncludingChannel(user, q =>
        {
            q.IsPlayed = true;
            q.OrderBy = new[] { (ItemSortBy.DatePlayed, SortOrder.Descending) };
            q.Limit = limit;
        });

    /// <summary>Gets a user's favourite (liked) tracks.</summary>
    /// <param name="user">User.</param>
    /// <returns>Tracks.</returns>
    public IReadOnlyList<AudioItem> GetFavorites(User user)
        => QueryAudioIncludingChannel(user, q =>
        {
            q.IsFavorite = true;
            q.OrderBy = new[] { (ItemSortBy.DateCreated, SortOrder.Descending) };
        });

    /// <summary>Gets recently added library tracks.</summary>
    /// <param name="user">User.</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Albums.</returns>
    public IReadOnlyList<MusicAlbum> GetRecentlyAddedAlbums(User user, int limit = 20)
        => _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Recursive = true,
            OrderBy = new[] { (ItemSortBy.DateCreated, SortOrder.Descending) },
            Limit = limit,
        }).OfType<MusicAlbum>().ToList();

    /// <summary>Queries audio including Resonance channel items.</summary>
    /// <param name="user">User.</param>
    /// <param name="configure">Configuration.</param>
    /// <returns>Items.</returns>
    public IReadOnlyList<AudioItem> QueryAudioIncludingChannel(User user, Action<InternalItemsQuery> configure)
    {
        var q = new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
            IsVirtualItem = false,
        };
        configure(q);
        var lib = _libraryManager.GetItemList(q).OfType<AudioItem>().ToList();

        // channel items are not part of the user's library views; query them explicitly
        if (ChannelId is { } ch)
        {
            var cq = new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { BaseItemKind.Audio },
                Recursive = true,
                ChannelIds = new[] { ch },
            };
            configure(cq);
            cq.ChannelIds = new[] { ch };
            try
            {
                var chItems = _libraryManager.GetItemList(cq).OfType<AudioItem>().ToList();
                var seen = lib.Select(i => i.Id).ToHashSet();
                lib.AddRange(chItems.Where(i => seen.Add(i.Id)));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Channel item query failed");
            }

            if (q.OrderBy.Count > 0 && q.User is not null)
            {
                var data = _userDataManager.GetUserDataBatch(lib, q.User);
                var first = q.OrderBy[0];
                Func<AudioItem, object?> key = first.OrderBy switch
                {
                    ItemSortBy.PlayCount => i => data.TryGetValue(i.Id, out var d) ? d.PlayCount : 0,
                    ItemSortBy.DatePlayed => i => data.TryGetValue(i.Id, out var d) ? d.LastPlayedDate : null,
                    ItemSortBy.DateCreated => i => i.DateCreated,
                    _ => i => i.SortName,
                };
                lib = (first.SortOrder == SortOrder.Descending ? lib.OrderByDescending(key) : lib.OrderBy(key)).ToList();
            }

            if (q.Limit is { } lim && lib.Count > lim)
            {
                lib = lib.Take(lim).ToList();
            }
        }

        return lib;
    }

    /// <summary>Gets or sets the Resonance channel's internal id (set by the channel service).</summary>
    public Guid? ChannelId { get; set; }

    /// <summary>Returns local tracks by an artist name.</summary>
    /// <param name="user">User.</param>
    /// <param name="artistName">Artist.</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Tracks.</returns>
    public IReadOnlyList<AudioItem> GetTracksByArtist(User user, string artistName, int limit = 200)
    {
        var artist = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicArtist },
            Name = artistName,
            Recursive = true,
            Limit = 1,
        }).FirstOrDefault();
        if (artist is null)
        {
            return Array.Empty<AudioItem>();
        }

        return QueryAudio(user, q =>
        {
            q.ArtistIds = new[] { artist.Id };
            q.Limit = limit;
        });
    }

    /// <summary>Finds a local artist by name.</summary>
    /// <param name="user">User.</param>
    /// <param name="name">Name.</param>
    /// <returns>Artist or null.</returns>
    public MusicArtist? FindArtist(User user, string name)
    {
        var exact = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicArtist },
            Name = name,
            Recursive = true,
            Limit = 1,
        }).OfType<MusicArtist>().FirstOrDefault();
        if (exact is not null)
        {
            return exact;
        }

        var norm = TextMatch.Normalize(name);
        return _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicArtist },
            SearchTerm = name,
            Recursive = true,
            Limit = 5,
        }).OfType<MusicArtist>().FirstOrDefault(a => TextMatch.Normalize(a.Name) == norm);
    }

    /// <summary>Returns tracks with any of the given genres.</summary>
    /// <param name="user">User.</param>
    /// <param name="genres">Genres.</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Tracks.</returns>
    public IReadOnlyList<AudioItem> GetTracksByGenres(User user, IReadOnlyList<string> genres, int limit = 300)
        => genres.Count == 0 ? Array.Empty<AudioItem>() : QueryAudio(user, q =>
        {
            q.Genres = genres;
            q.Limit = limit;
            q.OrderBy = new[] { (ItemSortBy.Random, SortOrder.Ascending) };
        });

    // ============================================================ matching

    /// <summary>Finds the best local library match for a track.</summary>
    /// <param name="title">Title.</param>
    /// <param name="artists">Artist names.</param>
    /// <param name="durationSeconds">Duration (optional).</param>
    /// <param name="user">User for access checks (optional).</param>
    /// <param name="album">Album name (optional; tie-breaker).</param>
    /// <returns>Match and score (0-100) or null.</returns>
    public (AudioItem Item, int Score)? FindLocalMatch(string title, IReadOnlyList<string> artists, int? durationSeconds, User? user, string? album = null)
    {
        var index = GetIndex();
        var core = TextMatch.CoreTitle(title);
        if (core.Length == 0)
        {
            return null;
        }

        var normArtists = artists.SelectMany(TextMatch.SplitArtists).Distinct().ToList();
        var candidates = new List<IndexEntry>();
        foreach (var a in normArtists)
        {
            if (index.TryGetValue(a + "|" + core, out var list))
            {
                candidates.AddRange(list);
            }
        }

        if (_titleIndex!.TryGetValue(core, out var byTitle))
        {
            candidates.AddRange(byTitle);
        }

        var scored = new List<(IndexEntry Entry, int Score)>();
        var srcVersion = TextMatch.VersionTags(title);
        foreach (var c in candidates.DistinctBy(c => c.Id))
        {
            var titleSim = TextMatch.Similarity(core, TextMatch.CoreTitle(c.Title));
            var artistSim = TextMatch.ArtistSimilarity(normArtists, c.Artists);
            double score = (titleSim * 55) + (artistSim * 35);
            if (durationSeconds is { } d && c.Duration is { } cd)
            {
                var diff = Math.Abs(d - cd);
                score += diff <= 3 ? 10 : diff <= 10 ? 6 : diff <= 30 ? 0 : -15;
            }
            else
            {
                score += 5;
            }

            if (!srcVersion.SetEquals(TextMatch.VersionTags(c.Title)))
            {
                score -= 12;
            }

            if (album is not null && c.Album is not null && TextMatch.Normalize(album) == TextMatch.Normalize(c.Album))
            {
                score += 4;
            }

            if (artistSim < 0.5)
            {
                score -= 25;
            }

            var rounded = (int)Math.Round(Math.Clamp(score, 0, 100));
            if (rounded >= 70)
            {
                scored.Add((c, rounded));
            }
        }

        // the best match whose file is still there: the index can trail behind deletions and moves
        foreach (var (entry, score) in scored.OrderByDescending(x => x.Score))
        {
            if (_libraryManager.GetItemById(entry.Id) is not AudioItem item || !HasFile(item))
            {
                continue;
            }

            if (user is not null && !item.IsVisible(user))
            {
                continue;
            }

            return (item, score);
        }

        return null;
    }

    /// <summary>Whether a library song's file is still on disk (Jellyfin keeps an item until the next scan).</summary>
    /// <param name="item">Item.</param>
    /// <returns>True when the file exists, or the item isn't a file.</returns>
    public static bool HasFile(BaseItem item)
    {
        if (item.SourceType != SourceType.Library || string.IsNullOrEmpty(item.Path) || item.IsShortcut)
        {
            return true;
        }

        try
        {
            return item.Path.Contains("://", StringComparison.Ordinal) || File.Exists(item.Path);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The library song saved as <paramref name="id"/>, if it and its file still exist.</summary>
    /// <param name="id">Item id.</param>
    /// <returns>The item, or null.</returns>
    public AudioItem? GetPlayable(Guid id)
        => _libraryManager.GetItemById(id) is AudioItem a && HasFile(a) ? a : null;

    /// <summary>Finds a local copy of a remote track.</summary>
    /// <param name="t">Track.</param>
    /// <param name="user">User.</param>
    /// <returns>Local item or null.</returns>
    public AudioItem? FindLocalCopy(TrackInfo t, User? user)
        => FindLocalMatch(t.Title, t.Artists.Select(a => a.Name).ToList(), t.Duration, user, t.Album?.Name)?.Item;

    private Dictionary<string, List<IndexEntry>> GetIndex()
    {
        lock (_indexLock)
        {
            var age = DateTime.UtcNow - _indexBuilt;
            if (_index is not null && age < TimeSpan.FromMinutes(30) && !(_indexDirty && age > TimeSpan.FromSeconds(20)))
            {
                return _index;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var idx = new Dictionary<string, List<IndexEntry>>();
            var tidx = new Dictionary<string, List<IndexEntry>>();
            foreach (var a in QueryAudio(null))
            {
                var artists = a.Artists.Concat(a.AlbumArtists).SelectMany(TextMatch.SplitArtists).Distinct().ToList();
                var core = TextMatch.CoreTitle(a.Name);
                var e = new IndexEntry(a.Id, a.Name ?? string.Empty, artists, a.RunTimeTicks.HasValue ? (int)TimeSpan.FromTicks(a.RunTimeTicks.Value).TotalSeconds : null, a.Album);
                foreach (var ar in artists)
                {
                    Add(idx, ar + "|" + core, e);
                }

                Add(tidx, core, e);
            }

            _index = idx;
            _titleIndex = tidx;
            _indexBuilt = DateTime.UtcNow;
            _indexDirty = false;
            _logger.LogDebug("Built local match index with {Count} keys in {Ms} ms", idx.Count, sw.ElapsedMilliseconds);
            return idx;
        }

        static void Add(Dictionary<string, List<IndexEntry>> d, string k, IndexEntry e)
        {
            if (!d.TryGetValue(k, out var l))
            {
                d[k] = l = new List<IndexEntry>(1);
            }

            l.Add(e);
        }
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is AudioItem && e.Item.SourceType == SourceType.Library)
        {
            lock (_indexLock)
            {
                // rebuilt on next use, but not more often than every 20 seconds while a scan adds songs
                _indexDirty = true;
            }
        }
    }

    /// <summary>Forces the matching index to be rebuilt on next use.</summary>
    public void InvalidateIndex()
    {
        lock (_indexLock)
        {
            _index = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;
    }
}
