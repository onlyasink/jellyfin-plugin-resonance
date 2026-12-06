using System.Collections.Concurrent;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Configuration;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Import;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Playlists;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Entities.Audio;
using Microsoft.Extensions.Logging;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.Resonance.Discovery;

/// <summary>What a radio station is seeded from.</summary>
public sealed class RadioSeed
{
    /// <summary>Gets or sets the type: track, artist, album, playlist, genre, liked, mix.</summary>
    public string Type { get; set; } = "track";

    /// <summary>Gets or sets the id (video id, Jellyfin guid, browse id, genre name ...).</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets an optional track (for track seeds; avoids a lookup).</summary>
    public TrackInfo? Track { get; set; }

    /// <summary>Gets or sets an optional display name.</summary>
    public string? Name { get; set; }
}

/// <summary>A running radio station.</summary>
public sealed class RadioStation
{
    /// <summary>Gets or sets the station id.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Gets or sets the title.</summary>
    public string Title { get; set; } = "Radio";

    /// <summary>Gets or sets the image.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets the next batch of tracks.</summary>
    public List<TrackInfo> Tracks { get; set; } = new();

    /// <summary>Gets or sets the seed.</summary>
    public RadioSeed Seed { get; set; } = new();

    internal HashSet<string> Played { get; } = new();

    internal List<TrackInfo> Seeds { get; } = new();

    internal Guid UserId { get; set; }

    internal DateTime Touched { get; set; } = DateTime.UtcNow;
}

/// <summary>Builds endless radio stations from local and YouTube Music sources.</summary>
public sealed class RadioService
{
    private readonly YtMusicClient _yt;
    private readonly LocalLibraryService _local;
    private readonly UserDataStore _store;
    private readonly TrackMatcher _matcher;
    private readonly ILogger<RadioService> _logger;
    private readonly ConcurrentDictionary<string, RadioStation> _stations = new();

    /// <summary>Initializes a new instance of the <see cref="RadioService"/> class.</summary>
    /// <param name="yt">YouTube Music client.</param>
    /// <param name="local">Local library.</param>
    /// <param name="store">User data store.</param>
    /// <param name="matcher">Track matcher.</param>
    /// <param name="logger">Logger.</param>
    public RadioService(YtMusicClient yt, LocalLibraryService local, UserDataStore store, TrackMatcher matcher, ILogger<RadioService> logger)
    {
        _yt = yt;
        _local = local;
        _store = store;
        _matcher = matcher;
        _logger = logger;
    }

    private static RadioSourceMode Mode => Plugin.Instance?.Configuration.RadioMode ?? RadioSourceMode.Hybrid;

    /// <summary>Starts a station.</summary>
    /// <param name="user">User.</param>
    /// <param name="seed">Seed.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The station with its first batch.</returns>
    public async Task<RadioStation> StartAsync(User user, RadioSeed seed, CancellationToken ct)
    {
        Cleanup();
        var st = new RadioStation { Seed = seed, UserId = user.Id };
        List<TrackInfo> tracks;
        switch (seed.Type)
        {
            case "artist":
                tracks = await ArtistRadioAsync(user, seed, st, ct).ConfigureAwait(false);
                break;
            case "album":
            case "playlist":
                tracks = await CollectionRadioAsync(user, seed, st, ct).ConfigureAwait(false);
                break;
            case "genre":
                tracks = await GenreRadioAsync(user, seed.Id ?? seed.Name ?? string.Empty, st, ct).ConfigureAwait(false);
                break;
            case "liked":
                var liked = _local.ToTracks(_local.GetFavorites(user), user);
                st.Title = "Liked Songs Radio";
                tracks = await FromSeedsAsync(user, liked.OrderBy(_ => Random.Shared.Next()).Take(5).ToList(), st, 60, ct).ConfigureAwait(false);
                break;
            default:
                var seedTrack = seed.Track ?? await ResolveTrackSeedAsync(user, seed.Id, ct).ConfigureAwait(false)
                                ?? throw new KeyNotFoundException("Seed track not found");
                st.Title = seedTrack.Title + " Radio";
                st.Thumbnail = seedTrack.Thumbnail;
                st.Seeds.Add(seedTrack);
                tracks = await TrackRadioAsync(user, seedTrack, ct).ConfigureAwait(false);
                tracks.Insert(0, seedTrack);
                break;
        }

        st.Tracks = Finalize(user, st, tracks);
        _stations[st.Id] = st;
        return st;
    }

    /// <summary>Gets the next batch for a station.</summary>
    /// <param name="user">User.</param>
    /// <param name="stationId">Station id.</param>
    /// <param name="recentlyPlayed">Keys of tracks the client played since the last call (used as new seeds).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>More tracks.</returns>
    public async Task<List<TrackInfo>> NextAsync(User user, string stationId, IReadOnlyList<TrackInfo>? recentlyPlayed, CancellationToken ct)
    {
        if (!_stations.TryGetValue(stationId, out var st) || st.UserId != user.Id)
        {
            throw new KeyNotFoundException("Radio station expired; start a new one.");
        }

        st.Touched = DateTime.UtcNow;
        var data = _store.Get(user.Id);
        var seeds = new List<TrackInfo>();
        if (recentlyPlayed is { Count: > 0 })
        {
            // prefer tracks that were not skipped (client sends only fully played ones)
            seeds.AddRange(recentlyPlayed.TakeLast(3));
        }

        if (seeds.Count == 0)
        {
            seeds.AddRange(st.Seeds.OrderBy(_ => Random.Shared.Next()).Take(2));
        }

        var tracks = await FromSeedsAsync(user, seeds, st, 40, ct).ConfigureAwait(false);
        return Finalize(user, st, tracks);
    }

    /// <summary>Generates up to <paramref name="count"/> recommendations similar to the seed tracks.</summary>
    /// <param name="user">User.</param>
    /// <param name="seeds">Seeds.</param>
    /// <param name="count">Count.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Tracks (not including seeds).</returns>
    public async Task<List<TrackInfo>> RecommendFromSeedsAsync(User user, IReadOnlyList<TrackInfo> seeds, int count, CancellationToken ct)
    {
        var st = new RadioStation { UserId = user.Id };
        foreach (var s in seeds)
        {
            st.Played.Add(PlaylistService.Signature(s));
        }

        var picked = seeds.OrderBy(_ => Random.Shared.Next()).Take(Math.Clamp(count / 8, 2, 6)).ToList();
        var tracks = await FromSeedsAsync(user, picked, st, count * 2, ct).ConfigureAwait(false);
        return Finalize(user, st, tracks).Take(count).ToList();
    }

    // ================================================================== builders

    private async Task<List<TrackInfo>> FromSeedsAsync(User user, IReadOnlyList<TrackInfo> seeds, RadioStation st, int want, CancellationToken ct)
    {
        var lists = new List<List<TrackInfo>>();
        var tasks = seeds.Select(s => TrackRadioAsync(user, s, ct)).ToList();
        foreach (var t in tasks)
        {
            try
            {
                lists.Add(await t.ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Seed radio failed");
            }
        }

        st.Seeds.AddRange(seeds.Where(s => st.Seeds.All(x => x.Key != s.Key)));
        return PlaylistService.Interleave(lists).Take(want).ToList();
    }

    /// <summary>Radio for a single track (YouTube Music "up next" radio + local similarity).</summary>
    private async Task<List<TrackInfo>> TrackRadioAsync(User user, TrackInfo seed, CancellationToken ct)
    {
        var result = new List<TrackInfo>();
        var mode = Mode;
        // Even in local-only mode the YouTube Music radio (when the seed has a video id) is used to
        // discover which of the user's own tracks fit; only local copies are kept below.
        {
            var videoId = seed.VideoId;
            if (videoId is null && mode != RadioSourceMode.LocalOnly)
            {
                videoId = await FindVideoIdAsync(seed, ct).ConfigureAwait(false);
            }

            if (videoId is not null)
            {
                try
                {
                    var wp = await _yt.GetWatchPlaylistAsync(videoId, null, true, 50, ct).ConfigureAwait(false);
                    result.AddRange(wp.Tracks.Where(t => t.VideoId != videoId));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "YouTube Music radio failed for {VideoId}", videoId);
                }
            }
        }

        // local similarity: same artist and genre neighbours
        var localExtra = LocalSimilar(user, seed, 15);
        if (mode == RadioSourceMode.LocalOnly)
        {
            // keep only remote suggestions we can play locally
            var localized = result.Select(t => _local.FindLocalCopy(t, user)).Where(a => a is not null).Select(a => LocalLibraryService.ToTrack(a!)).ToList();
            return PlaylistService.Interleave(new List<List<TrackInfo>> { localized, LocalSimilar(user, seed, 40) });
        }

        if (mode == RadioSourceMode.Hybrid && localExtra.Count > 0)
        {
            // weave ~1 local pick every 4 tracks
            var woven = new List<TrackInfo>();
            var li = 0;
            for (var i = 0; i < result.Count; i++)
            {
                woven.Add(result[i]);
                if (i % 4 == 3 && li < localExtra.Count)
                {
                    woven.Add(localExtra[li++]);
                }
            }

            woven.AddRange(localExtra.Skip(li));
            result = woven;
        }
        else if (result.Count == 0)
        {
            result = localExtra;
        }

        return result;
    }

    private List<TrackInfo> LocalSimilar(User user, TrackInfo seed, int count)
    {
        var artist = seed.Artists.FirstOrDefault()?.Name;
        var pool = new List<AudioItem>();
        List<string> genres = seed.Genres ?? new List<string>();
        if (seed.ItemId is { } id && _local.GetItem(id) is AudioItem a)
        {
            genres = a.Genres.ToList();
        }
        else if (artist is not null && _local.FindArtist(user, artist) is { } la)
        {
            genres = _local.GetTracksByArtist(user, la.Name, 30).SelectMany(t => t.Genres).GroupBy(g => g).OrderByDescending(g => g.Count()).Take(2).Select(g => g.Key).ToList();
        }

        if (artist is not null)
        {
            pool.AddRange(_local.GetTracksByArtist(user, artist, 40).OrderBy(_ => Random.Shared.Next()).Take(Math.Max(2, count / 4)));
        }

        if (genres.Count > 0)
        {
            pool.AddRange(_local.GetTracksByGenres(user, genres, count * 2));
        }

        return pool.DistinctBy(p => p.Id).Where(p => p.Id != seed.ItemId).Take(count).Select(t => LocalLibraryService.ToTrack(t)).OrderBy(_ => Random.Shared.Next()).ToList();
    }

    private async Task<List<TrackInfo>> ArtistRadioAsync(User user, RadioSeed seed, RadioStation st, CancellationToken ct)
    {
        var result = new List<TrackInfo>();
        var name = seed.Name;
        string? browseId = seed.Id is not null && (seed.Id.StartsWith("UC", StringComparison.Ordinal) || seed.Id.StartsWith("MPLA", StringComparison.Ordinal)) ? seed.Id : null;

        if (seed.Id is not null && Guid.TryParse(seed.Id, out var gid) && _local.GetItem(gid) is MusicArtist la)
        {
            name = la.Name;
        }

        if (browseId is null && name is not null && Mode != RadioSourceMode.LocalOnly)
        {
            try
            {
                var res = await _yt.SearchAsync(name, YtSearchFilter.Artists, 3, ct).ConfigureAwait(false);
                browseId = res.SelectMany(s => s.Items).FirstOrDefault(i => i.Type == "artist" && TextMatch.Similarity(TextMatch.Normalize(i.Title), TextMatch.Normalize(name)) > 0.85)?.Id;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Artist search failed");
            }
        }

        if (browseId is not null && Mode != RadioSourceMode.LocalOnly)
        {
            try
            {
                var artist = await _yt.GetArtistAsync(browseId, ct).ConfigureAwait(false);
                name ??= artist.Name;
                st.Thumbnail = artist.Thumbnail;
                if (artist.RadioId is not null)
                {
                    var wp = await _yt.GetWatchPlaylistAsync(null, artist.RadioId, false, 60, ct).ConfigureAwait(false);
                    result.AddRange(wp.Tracks);
                }
                else if (artist.TopSongs.FirstOrDefault() is { } top)
                {
                    result.AddRange(await TrackRadioAsync(user, top, ct).ConfigureAwait(false));
                }

                st.Seeds.AddRange(artist.TopSongs.Take(5));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Artist radio failed for {Id}", browseId);
            }
        }

        if (name is not null)
        {
            var local = _local.GetTracksByArtist(user, name, 50).Select(t => LocalLibraryService.ToTrack(t)).OrderBy(_ => Random.Shared.Next()).ToList();
            st.Seeds.AddRange(local.Take(3));
            if (result.Count == 0 && local.Count > 0)
            {
                result.AddRange(await FromSeedsAsync(user, local.Take(3).ToList(), st, 50, ct).ConfigureAwait(false));
            }

            result = PlaylistService.Interleave(new List<List<TrackInfo>> { result, local.Take(Math.Max(3, result.Count / 5)).ToList() });
        }

        st.Title = (name ?? "Artist") + " Radio";
        return result;
    }

    private async Task<List<TrackInfo>> CollectionRadioAsync(User user, RadioSeed seed, RadioStation st, CancellationToken ct)
    {
        List<TrackInfo> tracks = new();
        if (seed.Id is not null && Guid.TryParse(seed.Id, out var gid) && _local.GetItem(gid) is { } item)
        {
            st.Title = item.Name + " Radio";
            if (item is MusicAlbum album)
            {
                tracks = _local.ToTracks(album.Tracks, user);
            }
            else if (item is MediaBrowser.Controller.Playlists.Playlist pl)
            {
                tracks = _local.ToTracks(pl.GetManageableItems().Select(x => x.Item2), user);
            }
        }
        else if (seed.Id is not null && Mode != RadioSourceMode.LocalOnly)
        {
            // YouTube album/playlist: the playlist radio endpoint gives great results
            var pid = seed.Id;
            if (pid.StartsWith("MPRE", StringComparison.Ordinal))
            {
                var album = await _yt.GetAlbumAsync(pid, ct).ConfigureAwait(false);
                st.Title = album.Title + " Radio";
                st.Thumbnail = album.Thumbnail;
                pid = album.PlaylistId;
                tracks = album.Tracks;
            }

            if (pid is not null)
            {
                try
                {
                    var wp = await _yt.GetWatchPlaylistAsync(null, pid, true, 60, ct).ConfigureAwait(false);
                    st.Seeds.AddRange(tracks.Take(5));
                    if (st.Title == "Radio")
                    {
                        st.Title = (seed.Name ?? "Playlist") + " Radio";
                    }

                    return wp.Tracks;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Playlist radio failed for {Id}", pid);
                }
            }
        }

        if (tracks.Count == 0)
        {
            throw new KeyNotFoundException("Nothing to base the radio on.");
        }

        foreach (var t in tracks)
        {
            st.Played.Add(PlaylistService.Signature(t));
        }

        return await FromSeedsAsync(user, tracks.OrderBy(_ => Random.Shared.Next()).Take(4).ToList(), st, 60, ct).ConfigureAwait(false);
    }

    private async Task<List<TrackInfo>> GenreRadioAsync(User user, string genre, RadioStation st, CancellationToken ct)
    {
        st.Title = genre + " Radio";
        var local = _local.GetTracksByGenres(user, new[] { genre }, 60).Select(t => LocalLibraryService.ToTrack(t)).ToList();
        var remote = new List<TrackInfo>();
        if (Mode != RadioSourceMode.LocalOnly)
        {
            try
            {
                var res = await _yt.SearchAsync(genre + " mix", YtSearchFilter.Songs, 20, ct).ConfigureAwait(false);
                var seeds = res.SelectMany(s => s.Items).Where(i => i.Track is not null).Select(i => i.Track!).Take(3).ToList();
                remote = await FromSeedsAsync(user, seeds, st, 50, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Genre radio search failed");
            }
        }

        st.Seeds.AddRange(local.Take(3));
        return PlaylistService.Interleave(new List<List<TrackInfo>> { local.OrderBy(_ => Random.Shared.Next()).ToList(), remote });
    }

    private async Task<TrackInfo?> ResolveTrackSeedAsync(User user, string? id, CancellationToken ct)
    {
        if (id is null)
        {
            return null;
        }

        if (Guid.TryParse(id, out var gid) && _local.GetItem(gid) is AudioItem a)
        {
            return LocalLibraryService.ToTrack(a);
        }

        return await _yt.GetTrackAsync(id, ct).ConfigureAwait(false);
    }

    private async Task<string?> FindVideoIdAsync(TrackInfo t, CancellationToken ct)
    {
        try
        {
            var m = await _matcher.MatchAsync(
                new SourceTrack { Title = t.Title, Artists = t.Artists.Select(a => a.Name).ToList(), Duration = t.Duration, Album = t.Album?.Name },
                null,
                false,
                55,
                ct).ConfigureAwait(false);
            return m.Status == "stream" ? m.Track?.VideoId : m.Candidates.FirstOrDefault()?.VideoId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not find a YouTube Music equivalent for {Title}", t.Title);
            return null;
        }
    }

    /// <summary>Removes duplicates/disliked/already played and substitutes local copies.</summary>
    private List<TrackInfo> Finalize(User user, RadioStation st, List<TrackInfo> tracks)
    {
        var disliked = _store.Get(user.Id).Disliked;
        var result = new List<TrackInfo>();
        foreach (var t in tracks)
        {
            var sig = PlaylistService.Signature(t);
            if (!st.Played.Add(sig) || disliked.Contains(t.Key) || (t.VideoId is not null && disliked.Contains("yt:" + t.VideoId)))
            {
                continue;
            }

            result.Add(Localize(user, t));
        }

        return result;
    }

    /// <summary>Replaces a streaming track with the local library copy if one exists (and the mode allows).</summary>
    /// <param name="user">User.</param>
    /// <param name="t">Track.</param>
    /// <returns>Local or original track.</returns>
    public TrackInfo Localize(User user, TrackInfo t)
    {
        if (t.Source == "local")
        {
            return t;
        }

        var copy = _local.FindLocalCopy(t, user);
        if (copy is null)
        {
            return t;
        }

        var lt = LocalLibraryService.ToTrack(copy);
        lt.VideoId ??= t.VideoId;
        return lt;
    }

    private void Cleanup()
    {
        foreach (var kv in _stations.Where(k => DateTime.UtcNow - k.Value.Touched > TimeSpan.FromHours(6)).ToList())
        {
            _stations.TryRemove(kv.Key, out _);
        }
    }
}
