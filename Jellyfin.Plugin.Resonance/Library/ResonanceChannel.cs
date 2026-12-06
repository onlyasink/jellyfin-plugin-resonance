using System.Globalization;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Streaming;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Library;

/// <summary>
/// Jellyfin channel that exposes each user's saved (streaming, not downloaded) music.
/// Channel items are real Jellyfin items: they can be favourited, added to playlists and
/// played from any Jellyfin client. Stream URLs are resolved at playback time.
/// </summary>
public sealed class ResonanceChannel : IChannel, IRequiresMediaInfoCallback, IHasCacheKey, ISupportsDelete, ISupportsLatestMedia
{
    /// <summary>Folder id for explicitly saved songs.</summary>
    public const string SongsFolder = "songs";

    /// <summary>Folder id for saved albums.</summary>
    public const string AlbumsFolder = "albums";

    /// <summary>Folder id containing every streaming track the user references (used for ingestion).</summary>
    public const string AllFolder = "all";

    private readonly UserDataStore _store;
    private readonly YtDlpService _ytDlp;
    private readonly StreamUrlSigner _signer;
    private readonly ILogger<ResonanceChannel> _logger;

    /// <summary>Initializes a new instance of the <see cref="ResonanceChannel"/> class.</summary>
    /// <param name="store">User data store.</param>
    /// <param name="ytDlp">yt-dlp service.</param>
    /// <param name="signer">URL signer.</param>
    /// <param name="logger">Logger.</param>
    public ResonanceChannel(UserDataStore store, YtDlpService ytDlp, StreamUrlSigner signer, ILogger<ResonanceChannel> logger)
    {
        _store = store;
        _ytDlp = ytDlp;
        _signer = signer;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => Plugin.ChannelName;

    /// <inheritdoc />
    public string Description => "Music saved from YouTube Music via Resonance. Streams on demand; nothing is downloaded.";

    /// <inheritdoc />
    public string DataVersion => "3";

    /// <inheritdoc />
    public string HomePageUrl => "https://music.youtube.com";

    /// <inheritdoc />
    public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

    /// <inheritdoc />
    public InternalChannelFeatures GetChannelFeatures() => new()
    {
        MediaTypes = new List<ChannelMediaType> { ChannelMediaType.Audio },
        ContentTypes = new List<ChannelMediaContentType> { ChannelMediaContentType.Song },
        DefaultSortFields = new List<ChannelItemSortField> { ChannelItemSortField.DateCreated, ChannelItemSortField.Name },
        SupportsSortOrderToggle = true,
    };

    /// <inheritdoc />
    public bool IsEnabledFor(string userId) => true;

    /// <inheritdoc />
    public string? GetCacheKey(string? userId)
    {
        if (Guid.TryParse(userId, out var uid))
        {
            return uid.ToString("N") + "-" + _store.Get(uid).Version.ToString(CultureInfo.InvariantCulture);
        }

        return "0";
    }

    /// <inheritdoc />
    public Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
    {
        var data = _store.Get(query.UserId);
        List<ChannelItemInfo> items;
        lock (data)
        {
            switch (query.FolderId)
            {
                case null or "":
                    items = new List<ChannelItemInfo>
                    {
                        Folder(SongsFolder, "Saved songs", ChannelFolderType.Container, data.Tracks.Values.FirstOrDefault()?.Track.Thumbnail),
                        Folder(AlbumsFolder, "Saved albums", ChannelFolderType.Container, data.Albums.Values.FirstOrDefault()?.Thumbnail),
                        Folder(AllFolder, "All streaming tracks", ChannelFolderType.Container, null),
                    };
                    break;
                case SongsFolder:
                    items = Sort(data.Tracks.Values.Where(t => t.InLibrary), query).Select(t => ToItem(t.Track, t.AddedAt)).ToList();
                    break;
                case AllFolder:
                    items = Sort(data.Tracks.Values, query).Select(t => ToItem(t.Track, t.AddedAt)).ToList();
                    break;
                case AlbumsFolder:
                    items = data.Albums.Values.OrderByDescending(a => a.AddedAt).Select(a =>
                    {
                        var f = Folder("album:" + a.Id, a.Title, ChannelFolderType.MusicAlbum, a.Thumbnail);
                        f.Artists = a.Artists.Select(x => x.Name).ToList();
                        f.AlbumArtists = f.Artists;
                        f.ProductionYear = a.Year;
                        f.DateCreated = a.AddedAt;
                        return f;
                    }).ToList();
                    break;
                default:
                    if (query.FolderId.StartsWith("album:", StringComparison.Ordinal) && data.Albums.TryGetValue(query.FolderId[6..], out var album))
                    {
                        items = album.TrackIds
                            .Select(id => data.Tracks.TryGetValue(id, out var st) ? st : null)
                            .Where(st => st is not null)
                            .Select(st => ToItem(st!.Track, st.AddedAt))
                            .ToList();
                    }
                    else
                    {
                        items = new List<ChannelItemInfo>();
                    }

                    break;
            }
        }

        var total = items.Count;
        if (query.StartIndex is > 0)
        {
            items = items.Skip(query.StartIndex.Value).ToList();
        }

        if (query.Limit is > 0)
        {
            items = items.Take(query.Limit.Value).ToList();
        }

        return Task.FromResult(new ChannelItemResult { Items = items, TotalRecordCount = total });
    }

    private static IEnumerable<SavedTrack> Sort(IEnumerable<SavedTrack> tracks, InternalChannelItemQuery query)
    {
        var sorted = query.SortBy switch
        {
            ChannelItemSortField.Name => tracks.OrderBy(t => t.Track.Title, StringComparer.OrdinalIgnoreCase),
            ChannelItemSortField.Runtime => tracks.OrderBy(t => t.Track.Duration ?? 0),
            _ => tracks.OrderByDescending(t => t.AddedAt),
        };
        return query.SortDescending && query.SortBy is ChannelItemSortField.Name or ChannelItemSortField.Runtime ? sorted.Reverse() : sorted;
    }

    /// <summary>Builds the channel item for a track.</summary>
    /// <param name="t">Track.</param>
    /// <param name="added">Date added.</param>
    /// <returns>Item.</returns>
    public static ChannelItemInfo ToItem(TrackInfo t, DateTime added)
    {
        var artists = t.Artists.Select(a => a.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var info = new ChannelItemInfo
        {
            Id = t.VideoId!,
            Name = t.Title,
            Type = ChannelItemType.Media,
            MediaType = ChannelMediaType.Audio,
            ContentType = ChannelMediaContentType.Song,
            Artists = artists,
            AlbumArtists = artists.Take(1).ToList(),
            ImageUrl = t.Thumbnail,
            RunTimeTicks = t.Duration.HasValue ? TimeSpan.FromSeconds(t.Duration.Value).Ticks : null,
            ProductionYear = t.Year,
            IndexNumber = t.TrackNumber,
            DateCreated = added,
            DateModified = added,
            Overview = t.Album?.Name is { Length: > 0 } album ? "From " + album : null,
            ProviderIds = new Dictionary<string, string> { ["YouTubeMusic"] = t.VideoId! },
            HomePageUrl = "https://music.youtube.com/watch?v=" + t.VideoId,
            SeriesName = t.Album?.Name,
        };
        if (t.Album?.Id is { } albumId)
        {
            info.ProviderIds["YouTubeMusicAlbum"] = albumId;
        }

        return info;
    }

    private static ChannelItemInfo Folder(string id, string name, ChannelFolderType type, string? image) => new()
    {
        Id = id,
        Name = name,
        Type = ChannelItemType.Folder,
        FolderType = type,
        MediaType = ChannelMediaType.Audio,
        ImageUrl = image,
    };

    /// <inheritdoc />
    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        if (!YtDlpService.IsValidVideoId(id))
        {
            return Array.Empty<MediaSourceInfo>();
        }

        ResolvedStream? rs = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            rs = await _ytDlp.ResolveAsync(id, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not pre-resolve {VideoId}; returning a best-guess media source", id);
        }

        var ext = rs?.Ext ?? "m4a";
        var container = ext == "webm" ? "webm" : ext == "m4a" ? "m4a" : ext;
        var codec = rs?.JellyfinCodec ?? "aac";
        var source = new MediaSourceInfo
        {
            Id = "resonance_" + id,
            Name = "YouTube Music",
            Path = _signer.AbsoluteUrl(id, ext),
            Protocol = MediaProtocol.Http,
            Container = container,
            IsRemote = true,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            SupportsProbing = false,
            RequiresOpening = false,
            RequiresClosing = false,
            IsInfiniteStream = false,
            Type = MediaSourceType.Default,
            RunTimeTicks = rs?.Duration is { } d ? TimeSpan.FromSeconds(d).Ticks : null,
            Size = rs?.Size,
            Bitrate = rs?.Bitrate is { } br ? (int)(br * 1000) : null,
            MediaStreams = new List<MediaStream>
            {
                new()
                {
                    Type = MediaStreamType.Audio,
                    Index = 0,
                    Codec = codec,
                    IsDefault = true,
                    Channels = 2,
                    ChannelLayout = "stereo",
                    SampleRate = rs?.SampleRate ?? (codec == "opus" ? 48000 : 44100),
                    BitRate = rs?.Bitrate is { } b ? (int)(b * 1000) : null,
                },
            },
            DefaultAudioStreamIndex = 0,
        };
        return new[] { source };
    }

    /// <inheritdoc />
    public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
    {
        var asm = typeof(ResonanceChannel).Assembly;
        var stream = asm.GetManifestResourceStream("Jellyfin.Plugin.Resonance.Web.icon.png");
        return Task.FromResult(new DynamicImageResponse
        {
            HasImage = stream is not null,
            Stream = stream,
            Format = ImageFormat.Png,
        });
    }

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedChannelImages() => new[] { ImageType.Primary, ImageType.Thumb };

    /// <inheritdoc />
    public bool CanDelete(BaseItem item) => item is MediaBrowser.Controller.Entities.Audio.Audio;

    /// <inheritdoc />
    public Task DeleteItem(string id, CancellationToken cancellationToken)
    {
        // Deleting from a client removes the track from every user's saved songs (channel items are shared).
        var tasks = _store.KnownUsers().Select(u => _store.UpdateAsync(u, d =>
        {
            if (d.Tracks.TryGetValue(id, out var st) && st.InLibrary)
            {
                st.InLibrary = false;
                return true;
            }

            return false;
        }));
        return Task.WhenAll(tasks);
    }

    /// <inheritdoc />
    public Task<IEnumerable<ChannelItemInfo>> GetLatestMedia(ChannelLatestMediaSearch request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.UserId, out var uid))
        {
            return Task.FromResult(Enumerable.Empty<ChannelItemInfo>());
        }

        var data = _store.Get(uid);
        lock (data)
        {
            var items = data.Tracks.Values.Where(t => t.InLibrary).OrderByDescending(t => t.AddedAt).Take(20).Select(t => ToItem(t.Track, t.AddedAt)).ToList();
            return Task.FromResult<IEnumerable<ChannelItemInfo>>(items);
        }
    }
}
