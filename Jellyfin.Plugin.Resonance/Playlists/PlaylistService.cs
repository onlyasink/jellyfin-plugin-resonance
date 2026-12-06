using System.Text;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Discovery;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Playlists;
using Microsoft.Extensions.Logging;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.Resonance.Playlists;

/// <summary>Request to mix several sources into a new playlist.</summary>
public sealed class MixRequest
{
    /// <summary>Gets or sets the new playlist name.</summary>
    public string Name { get; set; } = "Mix";

    /// <summary>Gets or sets Jellyfin playlist ids to mix.</summary>
    public List<Guid> PlaylistIds { get; set; } = new();

    /// <summary>Gets or sets YouTube Music playlist ids to mix.</summary>
    public List<string> RemotePlaylistIds { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether to include the user's liked songs.</summary>
    public bool IncludeLiked { get; set; }

    /// <summary>Gets or sets the mode: interleave, shuffle, append, smart.</summary>
    public string Mode { get; set; } = "smart";

    /// <summary>Gets or sets the maximum number of tracks (0 = unlimited).</summary>
    public int MaxTracks { get; set; }

    /// <summary>Gets or sets the percentage (0-50) of recommended tracks to blend in.</summary>
    public int DiscoveryPercent { get; set; }

    /// <summary>Gets or sets a value indicating whether to remove duplicates.</summary>
    public bool Dedupe { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether to only preview (no playlist is created).</summary>
    public bool PreviewOnly { get; set; }

    /// <summary>Gets or sets a value indicating whether the result is public on this server.</summary>
    public bool Public { get; set; }
}

/// <summary>Request to create a blend between users.</summary>
public sealed class BlendRequest
{
    /// <summary>Gets or sets the other participants.</summary>
    public List<Guid> UserIds { get; set; } = new();

    /// <summary>Gets or sets the name (default "Blend: A + B").</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets the number of tracks.</summary>
    public int Size { get; set; } = 50;
}

/// <summary>Jellyfin playlist management: CRUD, sharing, mixing, blending and export.</summary>
public sealed class PlaylistService
{
    private readonly IPlaylistManager _playlistManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly LocalLibraryService _local;
    private readonly StreamingLibraryService _streaming;
    private readonly RadioService _radio;
    private readonly ILogger<PlaylistService> _logger;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly IHttpClientFactory _httpClientFactory;

    /// <summary>Initializes a new instance of the <see cref="PlaylistService"/> class.</summary>
    /// <param name="playlistManager">Playlist manager.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="local">Local library.</param>
    /// <param name="streaming">Streaming library.</param>
    /// <param name="radio">Radio service (for "discovery" tracks in mixes).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="providerManager">Provider manager (saves cover images).</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="httpClientFactory">HTTP clients (fetches YouTube Music artwork for covers).</param>
    public PlaylistService(IPlaylistManager playlistManager, ILibraryManager libraryManager, IUserManager userManager, LocalLibraryService local, StreamingLibraryService streaming, RadioService radio, ILogger<PlaylistService> logger, IProviderManager providerManager, IFileSystem fileSystem, IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _playlistManager = playlistManager;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _local = local;
        _streaming = streaming;
        _radio = radio;
        _logger = logger;
    }

    // ===================================================================== read

    /// <summary>Lists audio playlists visible to the user.</summary>
    /// <param name="user">User.</param>
    /// <returns>Playlists (without tracks).</returns>
    public List<PlaylistInfo> List(User user)
    {
        // the playlist manager applies Jellyfin's own rule: yours, public, or shared with you
        var items = _playlistManager.GetPlaylists(user.Id)
        .Where(p => p.MediaType is MediaType.Audio or MediaType.Unknown)
        .OrderByDescending(p => p.DateModified)
        .ToList();
        return items.Select(p => Summary(p, user)).ToList();
    }

    /// <summary>Gets a playlist with its tracks.</summary>
    /// <param name="user">User.</param>
    /// <param name="id">Playlist id.</param>
    /// <returns>Playlist.</returns>
    public PlaylistInfo Get(User user, Guid id)
    {
        var p = GetVisible(user, id);
        var info = Summary(p, user);
        var entries = p.GetManageableItems();
        info.Tracks = _local.ToTracks(entries.Select(e => e.Item2), user);
        info.TrackCount = info.Tracks.Count;
        info.Duration = info.Tracks.Sum(t => t.Duration ?? 0);
        info.Shares = p.Shares.Select(s => new ShareInfo
        {
            UserId = s.UserId,
            CanEdit = s.CanEdit,
            UserName = _userManager.GetUserById(s.UserId)?.Username,
        }).ToList();
        return info;
    }

    private PlaylistInfo Summary(Playlist p, User user) => new()
    {
        Id = p.Id.ToString("N"),
        Source = "local",
        Title = p.Name,
        Description = p.Overview,
        Thumbnail = LocalLibraryService.VersionedImageUrl(p),
        CustomImage = HasCustomImage(p),
        TrackCount = p.LinkedChildren.Length,
        OwnerId = p.OwnerUserId,
        Author = _userManager.GetUserById(p.OwnerUserId)?.Username,
        IsPublic = p.OpenAccess,
        CanEdit = CanEdit(p, user),
    };

    private Playlist GetVisible(User user, Guid id)
    {
        var p = _libraryManager.GetItemById(id) as Playlist ?? throw new KeyNotFoundException("Playlist not found");
        if (!p.IsVisible(user))
        {
            throw new UnauthorizedAccessException("You don't have access to this playlist");
        }

        return p;
    }

    private static bool CanEdit(Playlist p, User user)
        => p.OwnerUserId == user.Id || p.Shares.Any(s => s.UserId == user.Id && s.CanEdit);

    private Playlist GetEditable(User user, Guid id)
    {
        var p = GetVisible(user, id);
        if (!CanEdit(p, user))
        {
            throw new UnauthorizedAccessException("You can't edit this playlist");
        }

        return p;
    }

    // ===================================================================== write

    /// <summary>Creates a playlist from tracks (local and/or streaming).</summary>
    /// <param name="user">User.</param>
    /// <param name="name">Name.</param>
    /// <param name="tracks">Tracks.</param>
    /// <param name="isPublic">Public on this server.</param>
    /// <param name="description">Description.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Playlist id.</returns>
    public async Task<Guid> CreateAsync(User user, string name, IReadOnlyList<TrackInfo> tracks, bool isPublic, string? description, CancellationToken ct)
    {
        var ids = (await _streaming.ResolveItemIdsAsync(user, tracks, Plugin.Instance!.Configuration.ImportPreferLocal, false, ct).ConfigureAwait(false))
            .Where(g => g.HasValue).Select(g => g!.Value).ToList();
        var res = await _playlistManager.CreatePlaylist(new PlaylistCreationRequest
        {
            Name = string.IsNullOrWhiteSpace(name) ? "New playlist" : name.Trim(),
            UserId = user.Id,
            MediaType = MediaType.Audio,
            ItemIdList = ids,
            Public = isPublic,
        }).ConfigureAwait(false);
        var id = Guid.Parse(res.Id);
        if (!string.IsNullOrWhiteSpace(description) && _libraryManager.GetItemById(id) is Playlist p)
        {
            p.Overview = description;
            await _libraryManager.UpdateItemAsync(p, p.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
        }

        return id;
    }

    /// <summary>Adds tracks to a playlist.</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="tracks">Tracks.</param>
    /// <param name="skipDuplicates">Skip tracks already in the playlist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number of tracks added.</returns>
    public async Task<int> AddAsync(User user, Guid playlistId, IReadOnlyList<TrackInfo> tracks, bool skipDuplicates, CancellationToken ct)
    {
        var p = GetEditable(user, playlistId);
        var ids = (await _streaming.ResolveItemIdsAsync(user, tracks, Plugin.Instance!.Configuration.ImportPreferLocal, false, ct).ConfigureAwait(false))
            .Where(g => g.HasValue).Select(g => g!.Value).ToList();
        if (skipDuplicates)
        {
            var existing = p.LinkedChildren.Where(l => l.ItemId.HasValue).Select(l => l.ItemId!.Value).ToHashSet();
            ids = ids.Where(existing.Add).ToList();
        }

        if (ids.Count == 0)
        {
            return 0;
        }

        await _playlistManager.AddItemToPlaylistAsync(playlistId, ids, null, p.OwnerUserId).ConfigureAwait(false);
        return ids.Count;
    }

    /// <summary>Removes entries (by item id) from a playlist.</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="itemIds">Item ids.</param>
    /// <returns>A task.</returns>
    public Task RemoveAsync(User user, Guid playlistId, IEnumerable<Guid> itemIds)
    {
        GetEditable(user, playlistId);
        return _playlistManager.RemoveItemFromPlaylistAsync(playlistId.ToString("N"), itemIds.Select(i => i.ToString("N")));
    }

    /// <summary>Moves an entry.</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="itemId">Entry item id.</param>
    /// <param name="newIndex">New index.</param>
    /// <returns>A task.</returns>
    public Task MoveAsync(User user, Guid playlistId, Guid itemId, int newIndex)
    {
        var p = GetEditable(user, playlistId);
        return _playlistManager.MoveItemAsync(playlistId.ToString("N"), itemId.ToString("N"), newIndex, p.OwnerUserId);
    }

    /// <summary>Renames / re-describes a playlist.</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="name">Name.</param>
    /// <param name="description">Description.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task UpdateAsync(User user, Guid playlistId, string? name, string? description, CancellationToken ct)
    {
        var p = GetEditable(user, playlistId);
        if (!string.IsNullOrWhiteSpace(name))
        {
            await _playlistManager.UpdatePlaylist(new PlaylistUpdateRequest { Id = playlistId, UserId = p.OwnerUserId, Name = name.Trim() }).ConfigureAwait(false);
        }

        if (description is not null)
        {
            p = (Playlist)_libraryManager.GetItemById(playlistId)!;
            p.Overview = description;
            await _libraryManager.UpdateItemAsync(p, p.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether the playlist's cover was set by someone, as opposed to the collage Jellyfin generates from its songs.
    /// Generated covers live in the item's internal metadata folder; chosen ones are saved next to the playlist.
    /// </summary>
    private bool HasCustomImage(Playlist p)
    {
        var img = p.GetImageInfo(ImageType.Primary, 0);
        return img is { IsLocalFile: true } && !string.IsNullOrEmpty(img.Path) && !_fileSystem.ContainsSubPath(p.GetInternalMetadataPath(), img.Path);
    }

    /// <summary>Sets a playlist's cover picture.</summary>
    /// <param name="user">User (must be able to edit the playlist).</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="image">Image data.</param>
    /// <param name="mimeType">image/jpeg, image/png or image/webp.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task SetImageAsync(User user, Guid playlistId, Stream image, string mimeType, CancellationToken ct)
    {
        var p = GetEditable(user, playlistId);

        // A generated collage sits in the internal metadata folder; drop it so the chosen picture replaces it
        // instead of the two competing.
        if (p.HasImage(ImageType.Primary) && !HasCustomImage(p))
        {
            await p.DeleteImageAsync(ImageType.Primary, 0).ConfigureAwait(false);
        }

        // Jellyfin saves playlist images next to the playlist file, where its collage generator leaves them alone
        await _providerManager.SaveImage(p, image, mimeType, ImageType.Primary, null, ct).ConfigureAwait(false);
        await p.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
        _logger.LogInformation("{User} set a new cover for playlist {Playlist}", user.Username, p.Name);
    }

    /// <summary>
    /// Sets a playlist's cover to a song's artwork: either a Jellyfin item image ("Items/{id}/Images/Primary…",
    /// as the app's thumbnails are written) or a YouTube Music artwork URL. Nothing else is fetched.
    /// </summary>
    /// <param name="user">User (must be able to edit the playlist).</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="url">Artwork URL as the app received it.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task SetImageFromArtworkAsync(User user, Guid playlistId, string url, CancellationToken ct)
    {
        GetEditable(user, playlistId);
        var local = System.Text.RegularExpressions.Regex.Match(url ?? string.Empty, @"^/?Items/([0-9a-fA-F-]{32,36})/Images/Primary", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (local.Success)
        {
            var item = _libraryManager.GetItemById(Guid.Parse(local.Groups[1].Value));
            var img = item?.GetImageInfo(ImageType.Primary, 0);
            if (item is null || !item.IsVisible(user) || img is not { IsLocalFile: true } || !File.Exists(img.Path))
            {
                throw new KeyNotFoundException("That song's artwork wasn't found");
            }

            var mime = Path.GetExtension(img.Path).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                _ => "image/jpeg",
            };
            using var copy = new MemoryStream(await File.ReadAllBytesAsync(img.Path, ct).ConfigureAwait(false));
            await SetImageAsync(user, playlistId, copy, mime, ct).ConfigureAwait(false);
            return;
        }

        if (!IsArtworkHost(url))
        {
            throw new ArgumentException("Only song artwork can be used as a cover");
        }

        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(20);
        using var res = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var type = res.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (!res.IsSuccessStatusCode || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Couldn't download that artwork (HTTP {(int)res.StatusCode})");
        }

        using var data = new MemoryStream();
        await res.Content.CopyToAsync(data, ct).ConfigureAwait(false);
        if (data.Length is 0 or > 10 * 1024 * 1024)
        {
            throw new InvalidOperationException("That artwork couldn't be used");
        }

        data.Position = 0;
        await SetImageAsync(user, playlistId, data, type, ct).ConfigureAwait(false);
    }

    /// <summary>Whether a URL is YouTube Music artwork (the only remote images used as covers).</summary>
    /// <param name="url">URL.</param>
    /// <returns>True for https URLs on Google's image hosts.</returns>
    public static bool IsArtworkHost(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = u.Host.ToLowerInvariant();
        return host.EndsWith(".googleusercontent.com", StringComparison.Ordinal) || host.EndsWith(".ggpht.com", StringComparison.Ordinal)
            || host == "i.ytimg.com" || host.EndsWith(".ytimg.com", StringComparison.Ordinal);
    }

    /// <summary>Removes a chosen cover, so the playlist goes back to a collage of its songs.</summary>
    /// <param name="user">User (must be able to edit the playlist).</param>
    /// <param name="playlistId">Playlist.</param>
    /// <returns>A task.</returns>
    public async Task RemoveImageAsync(User user, Guid playlistId)
    {
        var p = GetEditable(user, playlistId);
        if (!HasCustomImage(p))
        {
            return;
        }

        await p.DeleteImageAsync(ImageType.Primary, 0).ConfigureAwait(false);
        _providerManager.QueueRefresh(
            p.Id,
            new MetadataRefreshOptions(new DirectoryService(_fileSystem)) { ImageRefreshMode = MetadataRefreshMode.FullRefresh },
            RefreshPriority.High);
    }

    /// <summary>Deletes a playlist (owner only).</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Playlist.</param>
    public void Delete(User user, Guid playlistId)
    {
        var p = GetVisible(user, playlistId);
        if (p.OwnerUserId != user.Id)
        {
            throw new UnauthorizedAccessException("Only the owner can delete a playlist");
        }

        _libraryManager.DeleteItem(p, new DeleteOptions { DeleteFileLocation = true }, true);
    }

    /// <summary>Updates sharing: public flag and per-user shares.</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="isPublic">Public flag (null = unchanged).</param>
    /// <param name="shares">Full share list (null = unchanged).</param>
    /// <returns>A task.</returns>
    public async Task ShareAsync(User user, Guid playlistId, bool? isPublic, IReadOnlyList<ShareInfo>? shares)
    {
        var p = GetVisible(user, playlistId);
        if (p.OwnerUserId != user.Id)
        {
            throw new UnauthorizedAccessException("Only the owner can change sharing");
        }

        await _playlistManager.UpdatePlaylist(new PlaylistUpdateRequest
        {
            Id = playlistId,
            UserId = user.Id,
            Public = isPublic,
            Users = shares?.Where(s => s.UserId != user.Id && _userManager.GetUserById(s.UserId) is not null)
                .Select(s => new PlaylistUserPermissions(s.UserId, s.CanEdit)).ToList(),
        }).ConfigureAwait(false);
    }

    /// <summary>Copies a playlist (e.g. one shared with you) into your own library.</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Source playlist.</param>
    /// <param name="name">New name.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>New playlist id.</returns>
    public async Task<Guid> DuplicateAsync(User user, Guid playlistId, string? name, CancellationToken ct)
    {
        var src = Get(user, playlistId);
        return await CreateAsync(user, name ?? src.Title + " (copy)", src.Tracks, false, src.Description, ct).ConfigureAwait(false);
    }

    // ===================================================================== mix & blend

    /// <summary>Mixes several playlists into a new one.</summary>
    /// <param name="user">User.</param>
    /// <param name="req">Request.</param>
    /// <param name="remoteLoader">Loader for YouTube Music playlists.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The resulting tracks and (unless preview) the new playlist id.</returns>
    public async Task<(List<TrackInfo> Tracks, Guid? PlaylistId)> MixAsync(User user, MixRequest req, Func<string, Task<PlaylistInfo>> remoteLoader, CancellationToken ct)
    {
        var sources = new List<List<TrackInfo>>();
        foreach (var pid in req.PlaylistIds)
        {
            sources.Add(Get(user, pid).Tracks);
        }

        foreach (var rid in req.RemotePlaylistIds)
        {
            sources.Add((await remoteLoader(rid).ConfigureAwait(false)).Tracks);
        }

        if (req.IncludeLiked)
        {
            sources.Add(_local.ToTracks(_local.GetFavorites(user), user));
        }

        sources = sources.Where(s => s.Count > 0).ToList();
        if (sources.Count == 0)
        {
            throw new ArgumentException("Choose at least one non-empty playlist to mix.");
        }

        var rng = new Random();
        List<TrackInfo> mixed = req.Mode switch
        {
            "append" => sources.SelectMany(s => s).ToList(),
            "shuffle" => sources.SelectMany(s => s).OrderBy(_ => rng.Next()).ToList(),
            "interleave" => Interleave(sources),
            _ => SmartShuffle(Interleave(sources.Select(s => s.OrderBy(_ => rng.Next()).ToList()).ToList()), rng),
        };

        if (req.Dedupe)
        {
            mixed = Dedupe(mixed);
        }

        if (req.MaxTracks > 0 && mixed.Count > req.MaxTracks)
        {
            // keep a fair share of every source when truncating
            mixed = Interleave(sources.Select(s => mixed.Where(m => s.Any(x => x.Key == m.Key)).ToList()).ToList()).Take(req.MaxTracks).ToList();
            if (req.Mode is "shuffle" or "smart")
            {
                mixed = SmartShuffle(mixed, rng);
            }
        }

        if (req.DiscoveryPercent > 0)
        {
            var want = (int)Math.Round(mixed.Count * Math.Clamp(req.DiscoveryPercent, 0, 50) / 100.0);
            if (want > 0)
            {
                var recs = await _radio.RecommendFromSeedsAsync(user, mixed, want, ct).ConfigureAwait(false);
                var keys = mixed.Select(Signature).ToHashSet();
                recs = recs.Where(r => keys.Add(Signature(r))).Take(want).ToList();
                var step = Math.Max(2, mixed.Count / Math.Max(1, recs.Count));
                for (var i = 0; i < recs.Count; i++)
                {
                    mixed.Insert(Math.Min(mixed.Count, ((i + 1) * step) + i), recs[i]);
                }
            }
        }

        if (req.PreviewOnly)
        {
            return (mixed, null);
        }

        var desc = "Mixed by Resonance from " + sources.Count + " sources";
        var id = await CreateAsync(user, req.Name, mixed, req.Public, desc, ct).ConfigureAwait(false);
        return (mixed, id);
    }

    /// <summary>Creates a "Blend" playlist from the listening of several users and shares it with all of them.</summary>
    /// <param name="user">Creator.</param>
    /// <param name="req">Request.</param>
    /// <param name="store">User data store (for streaming history).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>New playlist id and tracks.</returns>
    public async Task<(Guid Id, List<TrackInfo> Tracks)> BlendAsync(User user, BlendRequest req, UserDataStore store, CancellationToken ct)
    {
        var participants = new List<User> { user };
        participants.AddRange(req.UserIds.Distinct().Where(id => id != user.Id).Select(id => _userManager.GetUserById(id)).Where(u => u is not null).Cast<User>());
        if (participants.Count < 2)
        {
            throw new ArgumentException("Pick at least one other user to blend with.");
        }

        var size = Math.Clamp(req.Size, 10, 200);
        var perUser = new List<List<(TrackInfo Track, double Weight)>>();
        foreach (var u in participants)
        {
            var weights = new Dictionary<string, (TrackInfo Track, double Weight)>();
            void Add(TrackInfo t, double w)
            {
                var k = Signature(t);
                weights[k] = weights.TryGetValue(k, out var e) ? (e.Track, e.Weight + w) : (t, w);
            }

            foreach (var a in _local.GetTopPlayed(u, 150))
            {
                Add(LocalLibraryService.ToTrack(a), 2);
            }

            foreach (var a in _local.GetFavorites(u).Take(150))
            {
                Add(LocalLibraryService.ToTrack(a), 3);
            }

            var data = store.Get(u.Id);
            lock (data)
            {
                foreach (var h in data.History.Where(h => !h.Skipped).TakeLast(500))
                {
                    if (h.VideoId is null)
                    {
                        continue;
                    }

                    Add(new TrackInfo { VideoId = h.VideoId, Title = h.Title, Artists = h.Artists, Thumbnail = h.Thumbnail, Album = h.Album is null ? null : new AlbumRef { Name = h.Album } }, 1);
                }
            }

            perUser.Add(weights.Values.OrderByDescending(x => x.Weight).ToList());
        }

        // shared favourites first (tracks/artists loved by more than one participant), then fair interleave
        var allKeys = perUser.SelectMany((l, i) => l.Select(x => (Key: Signature(x.Track), User: i))).GroupBy(x => x.Key)
            .Where(g => g.Select(x => x.User).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        var common = perUser.SelectMany(l => l).Where(x => allKeys.Contains(Signature(x.Track))).GroupBy(x => Signature(x.Track)).Select(g => g.First().Track).ToList();
        var artistCounts = perUser.Select(l => l.SelectMany(x => x.Track.Artists.Select(a => TextMatch.Normalize(a.Name))).ToHashSet()).ToList();
        var sharedArtists = artistCounts.SelectMany(s => s).GroupBy(a => a).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

        var lists = perUser.Select(l => l
            .OrderByDescending(x => x.Weight + (x.Track.Artists.Any(a => sharedArtists.Contains(TextMatch.Normalize(a.Name))) ? 5 : 0))
            .Select(x => x.Track).ToList()).ToList();

        var result = Dedupe(common.Concat(Interleave(lists)).ToList()).Take(size).ToList();
        result = SmartShuffle(result, new Random());

        var name = req.Name ?? "Blend: " + string.Join(" + ", participants.Select(p => p.Username));
        var id = await CreateAsync(user, name, result, false, "A Resonance Blend of " + string.Join(", ", participants.Select(p => p.Username)), ct).ConfigureAwait(false);
        await ShareAsync(user, id, null, participants.Skip(1).Select(p => new ShareInfo { UserId = p.Id, CanEdit = true }).ToList()).ConfigureAwait(false);
        return (id, result);
    }

    // ===================================================================== export

    /// <summary>Exports a playlist.</summary>
    /// <param name="user">User.</param>
    /// <param name="playlistId">Playlist.</param>
    /// <param name="format">m3u, txt, csv or json.</param>
    /// <param name="baseUrl">Server base URL (for m3u stream links).</param>
    /// <returns>File name, MIME type and content.</returns>
    public (string FileName, string Mime, string Content) Export(User user, Guid playlistId, string format, string baseUrl)
    {
        var p = Get(user, playlistId);
        var safe = TextMatch.SafeFileName(p.Title, "playlist");
        var sb = new StringBuilder();
        switch (format.ToLowerInvariant())
        {
            case "m3u":
            case "m3u8":
                sb.AppendLine("#EXTM3U");
                sb.AppendLine("#PLAYLIST:" + p.Title);
                foreach (var t in p.Tracks)
                {
                    sb.Append("#EXTINF:").Append(t.Duration ?? -1).Append(',').Append(t.ArtistNames).Append(" - ").AppendLine(t.Title);
                    var item = t.ItemId.HasValue ? _libraryManager.GetItemById(t.ItemId.Value) : null;
                    if (t.Source == "local" && item?.Path is { Length: > 0 } path)
                    {
                        sb.AppendLine(path);
                    }
                    else if (t.VideoId is not null)
                    {
                        sb.AppendLine("https://music.youtube.com/watch?v=" + t.VideoId);
                    }
                    else
                    {
                        sb.AppendLine(baseUrl.TrimEnd('/') + "/Items/" + t.ItemId?.ToString("N") + "/Download");
                    }
                }

                return (safe + ".m3u8", "audio/x-mpegurl", sb.ToString());
            case "csv":
                sb.AppendLine("Title,Artist,Album,Duration,Source,YouTube");
                foreach (var t in p.Tracks)
                {
                    sb.AppendLine(string.Join(',', Csv(t.Title), Csv(t.ArtistNames), Csv(t.Album?.Name), t.Duration?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, t.Source, t.VideoId ?? string.Empty));
                }

                return (safe + ".csv", "text/csv", sb.ToString());
            case "json":
                return (safe + ".json", "application/json", JsonSerializer.Serialize(new
                {
                    name = p.Title,
                    description = p.Description,
                    tracks = p.Tracks.Select(t => new { title = t.Title, artists = t.Artists.Select(a => a.Name), album = t.Album?.Name, duration = t.Duration, videoId = t.VideoId }),
                }, new JsonSerializerOptions { WriteIndented = true }));
            default:
                foreach (var t in p.Tracks)
                {
                    sb.Append(t.ArtistNames).Append(" - ").AppendLine(t.Title);
                }

                return (safe + ".txt", "text/plain", sb.ToString());
        }

        static string Csv(string? s) => s is null ? string.Empty : "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    // ===================================================================== helpers

    /// <summary>Round-robin interleave of several lists.</summary>
    /// <param name="lists">Lists.</param>
    /// <returns>Interleaved list.</returns>
    public static List<TrackInfo> Interleave(IReadOnlyList<List<TrackInfo>> lists)
    {
        var result = new List<TrackInfo>();
        var max = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
        for (var i = 0; i < max; i++)
        {
            foreach (var l in lists)
            {
                if (i < l.Count)
                {
                    result.Add(l[i]);
                }
            }
        }

        return result;
    }

    /// <summary>Shuffles while avoiding the same artist twice in a row (Spotify-style "smart shuffle").</summary>
    /// <param name="tracks">Tracks.</param>
    /// <param name="rng">Random.</param>
    /// <returns>Shuffled list.</returns>
    public static List<TrackInfo> SmartShuffle(List<TrackInfo> tracks, Random rng)
    {
        var groups = tracks.GroupBy(t => TextMatch.Normalize(t.Artists.FirstOrDefault()?.Name))
            .Select(g => new Queue<TrackInfo>(g.OrderBy(_ => rng.Next())))
            .ToList();
        var result = new List<TrackInfo>(tracks.Count);
        string? lastArtist = null;
        while (groups.Count > 0)
        {
            // pick weighted by remaining count, but never the previous artist when avoidable
            var choices = groups.Where(g => TextMatch.Normalize(g.Peek().Artists.FirstOrDefault()?.Name) != lastArtist).ToList();
            if (choices.Count == 0)
            {
                choices = groups;
            }

            var total = choices.Sum(g => g.Count);
            var pick = rng.Next(total);
            var chosen = choices.First();
            foreach (var g in choices)
            {
                if (pick < g.Count)
                {
                    chosen = g;
                    break;
                }

                pick -= g.Count;
            }

            var t = chosen.Dequeue();
            result.Add(t);
            lastArtist = TextMatch.Normalize(t.Artists.FirstOrDefault()?.Name);
            if (chosen.Count == 0)
            {
                groups.Remove(chosen);
            }
        }

        return result;
    }

    /// <summary>Removes duplicates by artist+title signature.</summary>
    /// <param name="tracks">Tracks.</param>
    /// <returns>Unique tracks.</returns>
    public static List<TrackInfo> Dedupe(IEnumerable<TrackInfo> tracks)
    {
        var seen = new HashSet<string>();
        return tracks.Where(t => seen.Add(Signature(t))).ToList();
    }

    /// <summary>Identity used for de-duplication across sources.</summary>
    /// <param name="t">Track.</param>
    /// <returns>Signature.</returns>
    public static string Signature(TrackInfo t)
        => TextMatch.Key(t.Artists.FirstOrDefault()?.Name, t.Title);
}
