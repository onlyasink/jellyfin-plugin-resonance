using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Streaming;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.Resonance.Library;

/// <summary>
/// Manages a user's streaming library (saved tracks/albums/followed artists) and materialises
/// streaming tracks as Jellyfin channel items so they can be used in playlists and favourites.
/// </summary>
public sealed class StreamingLibraryService
{
    private readonly UserDataStore _store;
    private readonly IChannelManager _channelManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly LocalLibraryService _local;
    private readonly StreamUrlSigner _signer;
    private readonly IMemoryCache _cache;
    private readonly ILogger<StreamingLibraryService> _logger;
    private readonly SemaphoreSlim _ingestLock = new(1, 1);
    private Guid? _channelId;

    /// <summary>Initializes a new instance of the <see cref="StreamingLibraryService"/> class.</summary>
    /// <param name="store">Store.</param>
    /// <param name="channelManager">Channel manager.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="local">Local library.</param>
    /// <param name="signer">URL signer.</param>
    /// <param name="cache">Cache.</param>
    /// <param name="logger">Logger.</param>
    public StreamingLibraryService(
        UserDataStore store,
        IChannelManager channelManager,
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        LocalLibraryService local,
        StreamUrlSigner signer,
        IMemoryCache cache,
        ILogger<StreamingLibraryService> logger)
    {
        _store = store;
        _channelManager = channelManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _local = local;
        _signer = signer;
        _cache = cache;
        _logger = logger;
    }

    // ================================================================ channel plumbing

    /// <summary>Gets the internal id of the Resonance channel.</summary>
    /// <param name="user">User.</param>
    /// <returns>The id.</returns>
    public async Task<Guid> GetChannelIdAsync(User user)
    {
        if (_channelId is { } id)
        {
            return id;
        }

        var result = await _channelManager.GetChannelsInternalAsync(new ChannelQuery { UserId = user.Id }).ConfigureAwait(false);
        var ch = result.Items.FirstOrDefault(c => string.Equals(c.Name, Plugin.ChannelName, StringComparison.OrdinalIgnoreCase));
        _channelId = ch?.Id ?? _libraryManager.GetNewItemId("Channel " + Plugin.ChannelName, typeof(MediaBrowser.Controller.Channels.Channel));
        _local.ChannelId = _channelId;
        return _channelId.Value;
    }

    /// <summary>
    /// Ensures Jellyfin items exist for the given streaming tracks (which must already be in the
    /// user's store) and returns their item ids.
    /// </summary>
    /// <param name="user">User.</param>
    /// <param name="videoIds">Video ids.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Map of video id to item id.</returns>
    public async Task<Dictionary<string, Guid>> EnsureChannelItemsAsync(User user, IReadOnlyCollection<string> videoIds, CancellationToken ct)
    {
        var map = new Dictionary<string, Guid>();
        if (videoIds.Count == 0)
        {
            return map;
        }

        var channelId = await GetChannelIdAsync(user).ConfigureAwait(false);
        foreach (var (vid, item) in FindExisting(channelId, videoIds))
        {
            map[vid] = item;
        }

        var missing = videoIds.Where(v => !map.ContainsKey(v)).ToList();
        if (missing.Count == 0)
        {
            return map;
        }

        await _ingestLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Browse the channel root, then the "all" folder (newest first) so Jellyfin creates the items.
            var root = await _channelManager.GetChannelItemsInternal(
                new InternalItemsQuery(user) { ChannelIds = new[] { channelId } },
                new Progress<double>(),
                ct).ConfigureAwait(false);
            var allFolder = root.Items.FirstOrDefault(i => i.ExternalId == ResonanceChannel.AllFolder);
            if (allFolder is null)
            {
                _logger.LogWarning("Resonance channel folder not found; is the channel enabled?");
                return map;
            }

            var limit = missing.Count + 50;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var res = await _channelManager.GetChannelItemsInternal(
                    new InternalItemsQuery(user)
                    {
                        ChannelIds = new[] { channelId },
                        ParentId = allFolder.Id,
                        StartIndex = 0,
                        Limit = attempt == 0 ? limit : null,
                    },
                    new Progress<double>(),
                    ct).ConfigureAwait(false);

                foreach (var it in res.Items)
                {
                    if (it.ExternalId is { } ext && missing.Contains(ext))
                    {
                        map[ext] = it.Id;
                    }
                }

                foreach (var (vid, item) in FindExisting(channelId, missing.Where(m => !map.ContainsKey(m)).ToList()))
                {
                    map[vid] = item;
                }

                if (missing.All(map.ContainsKey))
                {
                    break;
                }
            }
        }
        finally
        {
            _ingestLock.Release();
        }

        return map;
    }

    private IEnumerable<(string VideoId, Guid ItemId)> FindExisting(Guid channelId, IReadOnlyCollection<string> videoIds)
    {
        foreach (var vid in videoIds)
        {
            var hit = _libraryManager.GetItemList(new InternalItemsQuery
            {
                ChannelIds = new[] { channelId },
                ExternalId = vid,
                IncludeItemTypes = new[] { BaseItemKind.Audio },
                Limit = 1,
            }).FirstOrDefault();
            if (hit is not null && hit.ExternalId == vid)
            {
                yield return (vid, hit.Id);
            }
        }
    }

    // ================================================================ save / unsave

    /// <summary>Adds streaming tracks to the user's store (and optionally "Your Library") and materialises them.</summary>
    /// <param name="user">User.</param>
    /// <param name="tracks">Tracks (YouTube).</param>
    /// <param name="inLibrary">Whether the tracks are explicitly saved (true) or just referenced (false).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Map video id → Jellyfin item id.</returns>
    public async Task<Dictionary<string, Guid>> SaveTracksAsync(User user, IReadOnlyCollection<TrackInfo> tracks, bool inLibrary, CancellationToken ct)
    {
        var yt = tracks.Where(t => YtDlpService.IsValidVideoId(t.VideoId)).GroupBy(t => t.VideoId!).Select(g => g.First()).ToList();
        if (yt.Count == 0)
        {
            return new Dictionary<string, Guid>();
        }

        await _store.UpdateAsync(user.Id, d =>
        {
            var changed = false;
            var now = DateTime.UtcNow;
            var i = 0;
            foreach (var t in yt)
            {
                // keep relative order for "newest first" listings
                var added = now.AddMilliseconds(-i++);
                if (d.Tracks.TryGetValue(t.VideoId!, out var existing))
                {
                    if (inLibrary && !existing.InLibrary)
                    {
                        existing.InLibrary = true;
                        existing.AddedAt = added;
                        changed = true;
                    }

                    // refresh metadata if we now know more
                    if (existing.Track.Album is null && t.Album is not null)
                    {
                        existing.Track = Sanitize(t);
                        changed = true;
                    }
                }
                else
                {
                    d.Tracks[t.VideoId!] = new SavedTrack { Track = Sanitize(t), AddedAt = added, InLibrary = inLibrary };
                    changed = true;
                }
            }

            return changed;
        }).ConfigureAwait(false);

        return await EnsureChannelItemsAsync(user, yt.Select(t => t.VideoId!).ToList(), ct).ConfigureAwait(false);
    }

    /// <summary>Removes a track from "Your Library" (it remains playable from playlists).</summary>
    /// <param name="user">User.</param>
    /// <param name="videoId">Video id.</param>
    /// <returns>A task.</returns>
    public Task UnsaveTrackAsync(User user, string videoId)
        => _store.UpdateAsync(user.Id, d =>
        {
            if (d.Tracks.TryGetValue(videoId, out var st) && st.InLibrary)
            {
                st.InLibrary = false;
                return true;
            }

            return false;
        });

    /// <summary>Saves an album (and its tracks) to the user's library.</summary>
    /// <param name="user">User.</param>
    /// <param name="album">Album with tracks.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task SaveAlbumAsync(User user, AlbumInfo album, CancellationToken ct)
    {
        if (album.Id is null)
        {
            throw new ArgumentException("Album has no id");
        }

        await SaveTracksAsync(user, album.Tracks, false, ct).ConfigureAwait(false);
        await _store.UpdateAsync(user.Id, d =>
        {
            d.Albums[album.Id] = new SavedAlbum
            {
                Id = album.Id,
                Title = album.Title,
                Artists = album.Artists,
                Year = album.Year,
                Thumbnail = album.Thumbnail,
                TrackIds = album.Tracks.Where(t => t.VideoId is not null).Select(t => t.VideoId!).ToList(),
            };
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>Removes a saved album.</summary>
    /// <param name="user">User.</param>
    /// <param name="albumId">Album id.</param>
    /// <returns>A task.</returns>
    public Task UnsaveAlbumAsync(User user, string albumId)
        => _store.UpdateAsync(user.Id, d => d.Albums.Remove(albumId));

    /// <summary>Follows an artist.</summary>
    /// <param name="user">User.</param>
    /// <param name="artist">Artist.</param>
    /// <returns>A task.</returns>
    public Task FollowArtistAsync(User user, FollowedArtist artist)
        => _store.UpdateAsync(user.Id, d =>
        {
            var key = artist.Id ?? ("jf:" + artist.ItemId?.ToString("N"));
            d.Artists[key] = artist;
            return true;
        });

    /// <summary>Unfollows an artist.</summary>
    /// <param name="user">User.</param>
    /// <param name="key">Artist key (browse id or jf:guid).</param>
    /// <returns>A task.</returns>
    public Task UnfollowArtistAsync(User user, string key)
        => _store.UpdateAsync(user.Id, d => d.Artists.Remove(key));

    /// <summary>Sets the favourite ("liked") flag of a Jellyfin item.</summary>
    /// <param name="user">User.</param>
    /// <param name="itemId">Item id.</param>
    /// <param name="liked">Liked.</param>
    public void SetLiked(User user, Guid itemId, bool liked)
    {
        var item = _libraryManager.GetItemById(itemId) ?? throw new KeyNotFoundException("Item not found");
        var data = _userDataManager.GetUserData(user, item) ?? throw new InvalidOperationException("No user data");
        data.IsFavorite = liked;
        _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.UpdateUserRating, CancellationToken.None);
        _cache.Remove("res:favs:" + user.Id);
    }

    /// <summary>
    /// Resolves the Jellyfin item to use for a track: the local item, a matched local copy (if preferred),
    /// or a streaming channel item.
    /// </summary>
    /// <param name="user">User.</param>
    /// <param name="tracks">Tracks.</param>
    /// <param name="preferLocal">Use a local copy when one matches.</param>
    /// <param name="inLibrary">Mark streaming tracks as saved to "Your Library".</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Item ids in input order (null where unresolvable).</returns>
    public async Task<List<Guid?>> ResolveItemIdsAsync(User user, IReadOnlyList<TrackInfo> tracks, bool preferLocal, bool inLibrary, CancellationToken ct)
    {
        var result = new Guid?[tracks.Count];
        var toSave = new List<(int Index, TrackInfo Track)>();
        for (var i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            if (t.Source == "local" && t.ItemId is { } id)
            {
                if (_local.GetPlayable(id) is not null)
                {
                    result[i] = id;
                    continue;
                }

                if (_local.FindLocalCopy(t, user) is { } moved)
                {
                    result[i] = moved.Id;
                    continue;
                }
            }

            if (preferLocal && _local.FindLocalCopy(t, user) is { } local)
            {
                result[i] = local.Id;
                continue;
            }

            if (t.ItemId is { } channelItem && _libraryManager.GetItemById(channelItem) is not null && !inLibrary)
            {
                result[i] = channelItem;
                continue;
            }

            if (YtDlpService.IsValidVideoId(t.VideoId))
            {
                toSave.Add((i, t));
            }
        }

        if (toSave.Count > 0)
        {
            var map = await SaveTracksAsync(user, toSave.Select(x => x.Track).ToList(), inLibrary, ct).ConfigureAwait(false);
            foreach (var (idx, t) in toSave)
            {
                if (map.TryGetValue(t.VideoId!, out var g))
                {
                    result[idx] = g;
                }
            }
        }

        return result.ToList();
    }

    // ================================================================ annotation

    /// <summary>Fills per-user flags (saved, liked, downloaded) and stream URLs on tracks.</summary>
    /// <param name="user">User.</param>
    /// <param name="tracks">Tracks.</param>
    /// <param name="checkLocalCopies">Whether to look for local copies of remote tracks.</param>
    public void Annotate(User user, IEnumerable<TrackInfo> tracks, bool checkLocalCopies = true)
    {
        var list = tracks.ToList();
        if (list.Count == 0)
        {
            return;
        }

        var data = _store.Get(user.Id);
        var favChannel = GetFavoriteChannelVideoIds(user);
        var localIds = list.Where(t => t.ItemId.HasValue && t.Source == "local").Select(t => t.ItemId!.Value).ToList();
        Dictionary<Guid, UserItemData>? localData = null;
        if (localIds.Count > 0)
        {
            var items = localIds.Select(id => _libraryManager.GetItemById(id)).Where(i => i is not null).Cast<BaseItem>().ToList();
            localData = _userDataManager.GetUserDataBatch(items, user);
        }

        foreach (var t in list)
        {
            if (t.Source == "local" && t.ItemId is { } id)
            {
                if (_local.GetPlayable(id) is not null)
                {
                    t.Liked = localData is not null && localData.TryGetValue(id, out var ud) && ud.IsFavorite;
                    t.Saved = true;
                    t.Downloaded = true;
                    t.StreamUrl = LocalStreamUrl(id);
                    continue;
                }

                // the file was moved, renamed, re-imported or deleted since this song was saved:
                // play the song as it is now in the library, or stream it, rather than a link to nothing
                if (_local.FindLocalCopy(t, user) is { } moved)
                {
                    t.Liked = localData is not null && localData.TryGetValue(id, out var ud) && ud.IsFavorite;
                    t.Saved = true;
                    t.Downloaded = true;
                    t.StreamUrl = LocalStreamUrl(moved.Id);
                    continue;
                }

                t.Downloaded = false;
                t.StreamUrl = YtDlpService.IsValidVideoId(t.VideoId) ? _signer.RelativeUrl(t.VideoId!, TimeSpan.FromHours(12)) : null;
                _logger.LogInformation("{Title} is no longer in the library ({Id}){Fallback}", t.Title, id, t.StreamUrl is null ? string.Empty : "; streaming it instead");
                continue;
            }

            if (t.VideoId is null)
            {
                continue;
            }

            lock (data)
            {
                t.Saved = data.Tracks.TryGetValue(t.VideoId, out var st) && st.InLibrary;
            }

            t.Liked = favChannel.Contains(t.VideoId);
            AudioItem? copy = checkLocalCopies ? _local.FindLocalCopy(t, user) : null;
            if (copy is not null)
            {
                t.Downloaded = true;
                t.StreamUrl = LocalStreamUrl(copy.Id);
            }
            else
            {
                t.Downloaded = false;
                t.StreamUrl = _signer.RelativeUrl(t.VideoId, TimeSpan.FromHours(12));
            }
        }
    }

    /// <summary>Returns the relative URL used by the web player for a local item.</summary>
    /// <param name="id">Item id.</param>
    /// <returns>URL (the client appends its token as ApiKey).</returns>
    public static string LocalStreamUrl(Guid id)
        => "Audio/" + id.ToString("N") + "/universal?Container=opus,webm|opus,mp3,aac,m4a|aac,m4b|aac,flac,webma,webm|webma,wav,ogg&TranscodingContainer=mp4&TranscodingProtocol=http&AudioCodec=aac&MaxStreamingBitrate=320000000";

    private HashSet<string> GetFavoriteChannelVideoIds(User user)
    {
        return _cache.GetOrCreate("res:favs:" + user.Id, e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            if (_channelId is not { } ch)
            {
                return new HashSet<string>();
            }

            return _libraryManager.GetItemList(new InternalItemsQuery(user)
            {
                ChannelIds = new[] { ch },
                IncludeItemTypes = new[] { BaseItemKind.Audio },
                IsFavorite = true,
                Recursive = true,
            }).Select(i => i.ExternalId).Where(x => x is not null).ToHashSet()!;
        }) ?? new HashSet<string>();
    }

    private static TrackInfo Sanitize(TrackInfo t)
    {
        var c = t.Clone();
        c.Saved = null;
        c.Liked = null;
        c.Downloaded = null;
        c.StreamUrl = null;
        c.Source = "youtube";
        c.ItemId = null;
        c.Genres = null;
        return c;
    }
}
