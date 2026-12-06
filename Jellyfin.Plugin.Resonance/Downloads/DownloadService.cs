using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Configuration;
using Jellyfin.Plugin.Resonance.Discovery;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Streaming;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.Resonance.Downloads;

/// <summary>A queued or finished download.</summary>
public sealed class DownloadTask
{
    /// <summary>Gets or sets the id.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Gets or sets the requesting user.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the track.</summary>
    public TrackInfo Track { get; set; } = new();

    /// <summary>Gets or sets the status: queued, downloading, processing, scanning, done, failed, skipped, cancelled.</summary>
    public string Status { get; set; } = "queued";

    /// <summary>Gets or sets progress 0-100.</summary>
    public double Progress { get; set; }

    /// <summary>Gets or sets the error message.</summary>
    public string? Error { get; set; }

    /// <summary>Gets or sets the final file path.</summary>
    public string? Path { get; set; }

    /// <summary>Gets or sets the resulting library item id.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets when created.</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Gets or sets when finished.</summary>
    public DateTime? FinishedAt { get; set; }
}

/// <summary>Downloads tracks from YouTube Music into the Jellyfin music library.</summary>
public sealed class DownloadService : IHostedService, IDisposable
{
    private readonly YtDlpService _ytDlp;
    private readonly YtMusicClient _yt;
    private readonly LocalLibraryService _local;
    private readonly LyricsService _lyrics;
    private readonly ILibraryManager _libraryManager;
    private readonly IPlaylistManager _playlistManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IFileSystem _fileSystem;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DownloadService> _logger;
    private readonly Channel<DownloadTask> _queue = Channel.CreateUnbounded<DownloadTask>();
    private readonly ConcurrentDictionary<string, DownloadTask> _tasks = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private readonly List<Task> _workers = new();
    private CancellationTokenSource? _cts;

    /// <summary>Initializes a new instance of the <see cref="DownloadService"/> class.</summary>
    /// <param name="ytDlp">yt-dlp.</param>
    /// <param name="yt">YouTube Music client.</param>
    /// <param name="local">Local library.</param>
    /// <param name="lyrics">Lyrics.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="playlistManager">Playlist manager.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public DownloadService(
        YtDlpService ytDlp,
        YtMusicClient yt,
        LocalLibraryService local,
        LyricsService lyrics,
        ILibraryManager libraryManager,
        IPlaylistManager playlistManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        IFileSystem fileSystem,
        IHttpClientFactory httpClientFactory,
        ILogger<DownloadService> logger)
    {
        _ytDlp = ytDlp;
        _yt = yt;
        _local = local;
        _lyrics = lyrics;
        _libraryManager = libraryManager;
        _playlistManager = playlistManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _fileSystem = fileSystem;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    private static string StateFile => System.IO.Path.Combine(Plugin.Instance!.DataFolderPath, "downloads.json");

    // ================================================================= public API

    /// <summary>Queues tracks for download.</summary>
    /// <param name="user">User.</param>
    /// <param name="tracks">Tracks (YouTube).</param>
    /// <param name="force">Download even if a local copy exists.</param>
    /// <returns>The tasks.</returns>
    public List<DownloadTask> Enqueue(User user, IEnumerable<TrackInfo> tracks, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(Config.DownloadPath))
        {
            throw new InvalidOperationException("No download folder configured. An administrator must set it in Dashboard › Plugins › Resonance.");
        }

        var result = new List<DownloadTask>();
        foreach (var t in tracks.Where(t => YtDlpService.IsValidVideoId(t.VideoId)).DistinctBy(t => t.VideoId))
        {
            var existing = _tasks.Values.FirstOrDefault(x => x.Track.VideoId == t.VideoId && x.Status is "queued" or "downloading" or "processing" or "scanning");
            if (existing is not null)
            {
                result.Add(existing);
                continue;
            }

            var task = new DownloadTask { UserId = user.Id, Track = t.Clone() };
            task.Track.StreamUrl = null;
            if (!force && _local.FindLocalCopy(t, null) is { } copy)
            {
                task.Status = "skipped";
                task.Error = "Already in your library";
                task.ItemId = copy.Id;
                task.FinishedAt = DateTime.UtcNow;
            }
            else
            {
                _queue.Writer.TryWrite(task);
            }

            _tasks[task.Id] = task;
            result.Add(task);
        }

        Persist();
        return result;
    }

    /// <summary>Lists tasks (newest first).</summary>
    /// <param name="userId">Restrict to a user (null = all).</param>
    /// <returns>Tasks.</returns>
    public List<DownloadTask> List(Guid? userId)
        => _tasks.Values.Where(t => userId is null || t.UserId == userId).OrderByDescending(t => t.CreatedAt).Take(500).ToList();

    /// <summary>Cancels a task.</summary>
    /// <param name="id">Task id.</param>
    /// <param name="userId">Owner (null = admin).</param>
    /// <returns>True when cancelled.</returns>
    public bool Cancel(string id, Guid? userId)
    {
        if (!_tasks.TryGetValue(id, out var t) || (userId is not null && t.UserId != userId))
        {
            return false;
        }

        if (t.Status == "queued")
        {
            t.Status = "cancelled";
        }
        else if (_running.TryGetValue(id, out var cts))
        {
            cts.Cancel();
        }

        return true;
    }

    /// <summary>Removes finished tasks from the list.</summary>
    /// <param name="userId">Owner (null = all).</param>
    public void ClearFinished(Guid? userId)
    {
        foreach (var t in _tasks.Values.Where(t => (userId is null || t.UserId == userId) && t.Status is "done" or "failed" or "skipped" or "cancelled").ToList())
        {
            _tasks.TryRemove(t.Id, out _);
        }

        Persist();
    }

    /// <summary>Retries a failed task.</summary>
    /// <param name="id">Task id.</param>
    /// <param name="userId">Owner (null = admin).</param>
    /// <returns>True when re-queued.</returns>
    public bool Retry(string id, Guid? userId)
    {
        if (!_tasks.TryGetValue(id, out var t) || (userId is not null && t.UserId != userId) || t.Status is not ("failed" or "cancelled"))
        {
            return false;
        }

        t.Status = "queued";
        t.Error = null;
        t.Progress = 0;
        _queue.Writer.TryWrite(t);
        return true;
    }

    // ================================================================= hosting

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = new CancellationTokenSource();
        Load();
        var n = Math.Clamp(Plugin.Instance?.Configuration.MaxConcurrentDownloads ?? 2, 1, 8);
        for (var i = 0; i < n; i++)
        {
            _workers.Add(Task.Run(() => WorkerAsync(_cts.Token)));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        Persist();
        try
        {
            await Task.WhenAll(_workers).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _cts?.Dispose();
        _scanLock.Dispose();
    }

    private async Task WorkerAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            DownloadTask task;
            try
            {
                task = await _queue.Reader.ReadAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (task.Status != "queued")
            {
                continue;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
            _running[task.Id] = cts;
            try
            {
                await ProcessAsync(task, cts.Token).ConfigureAwait(false);
                task.Status = "done";
                task.Progress = 100;
            }
            catch (OperationCanceledException)
            {
                task.Status = stop.IsCancellationRequested ? "queued" : "cancelled";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Download of {VideoId} failed", task.Track.VideoId);
                task.Status = "failed";
                task.Error = ex.Message;
            }
            finally
            {
                task.FinishedAt = DateTime.UtcNow;
                _running.TryRemove(task.Id, out _);
                Persist();
            }
        }
    }

    // ================================================================= processing

    private async Task ProcessAsync(DownloadTask task, CancellationToken ct)
    {
        var t = task.Track;
        task.Status = "downloading";

        // complete the metadata (album, track number, album artist, year, cover)
        var albumArtist = t.Artists.FirstOrDefault()?.Name;
        var cover = t.Thumbnail;
        try
        {
            if (t.Album?.Id is null)
            {
                var full = await _yt.GetTrackAsync(t.VideoId!, ct).ConfigureAwait(false);
                if (full is not null)
                {
                    t.Album ??= full.Album;
                    if (t.Album is not null && t.Album.Id is null && full.Album?.Id is not null)
                    {
                        t.Album.Id = full.Album.Id;
                    }

                    t.Year ??= full.Year;
                    t.Duration ??= full.Duration;
                    if (t.Artists.Count == 0)
                    {
                        t.Artists = full.Artists;
                    }
                }
            }

            if (t.Album?.Id is { } albumId)
            {
                var album = await _yt.GetAlbumAsync(albumId, ct).ConfigureAwait(false);
                var pos = album.Tracks.FindIndex(x => x.VideoId == t.VideoId);
                if (pos < 0)
                {
                    pos = album.Tracks.FindIndex(x => TextMatch.CoreTitle(x.Title) == TextMatch.CoreTitle(t.Title));
                }

                if (pos >= 0)
                {
                    t.TrackNumber = album.Tracks[pos].TrackNumber ?? pos + 1;
                }

                t.Album.Name = string.IsNullOrEmpty(album.Title) ? t.Album.Name : album.Title;
                albumArtist = album.Artists.FirstOrDefault()?.Name ?? albumArtist;
                t.Year ??= album.Year;
                cover = album.Thumbnail ?? cover;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not enrich metadata for {VideoId}", t.VideoId);
        }

        var tmpDir = System.IO.Path.Combine(Plugin.Instance!.DataFolderPath, "tmp", task.Id);
        Directory.CreateDirectory(tmpDir);
        try
        {
            var src = await _ytDlp.DownloadAudioAsync(t.VideoId!, tmpDir, p => task.Progress = p * 0.8, ct).ConfigureAwait(false);
            task.Status = "processing";

            string? coverFile = null;
            if (!string.IsNullOrEmpty(cover))
            {
                coverFile = System.IO.Path.Combine(tmpDir, "cover.jpg");
                try
                {
                    var client = _httpClientFactory.CreateClient(nameof(DownloadService));
                    var bytes = await client.GetByteArrayAsync(YtJson.UpscaleThumbnail(cover, 1200), ct).ConfigureAwait(false);
                    await File.WriteAllBytesAsync(coverFile, bytes, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Cover download failed");
                    coverFile = null;
                }
            }

            var srcExt = System.IO.Path.GetExtension(src).TrimStart('.').ToLowerInvariant();
            var (outExt, codecArgs) = ChooseOutput(srcExt);
            var relative = BuildRelativePath(t, albumArtist) + "." + outExt;
            var dest = System.IO.Path.Combine(Config.DownloadPath, relative);
            var destDir = System.IO.Path.GetDirectoryName(dest)!;
            Directory.CreateDirectory(destDir);
            if (File.Exists(dest))
            {
                dest = System.IO.Path.Combine(destDir, System.IO.Path.GetFileNameWithoutExtension(dest) + " [" + t.VideoId + "]." + outExt);
            }

            var tmpOut = System.IO.Path.Combine(tmpDir, "out." + outExt);
            await TranscodeAndTagAsync(src, tmpOut, outExt, codecArgs, coverFile, t, albumArtist, ct).ConfigureAwait(false);
            File.Move(tmpOut, dest, true);
            task.Path = dest;
            task.Progress = 90;

            if (coverFile is not null)
            {
                var folderCover = System.IO.Path.Combine(destDir, "cover.jpg");
                if (!File.Exists(folderCover) && !File.Exists(System.IO.Path.Combine(destDir, "folder.jpg")))
                {
                    File.Copy(coverFile, folderCover);
                }
            }

            if (Config.DownloadLyrics)
            {
                try
                {
                    var lyr = await _lyrics.GetAsync(t, ct).ConfigureAwait(false);
                    var basePath = System.IO.Path.Combine(destDir, System.IO.Path.GetFileNameWithoutExtension(dest));
                    if (lyr?.Synced is { Length: > 0 } synced)
                    {
                        await File.WriteAllTextAsync(basePath + ".lrc", synced, ct).ConfigureAwait(false);
                    }
                    else if (lyr?.Plain is { Length: > 0 } plain)
                    {
                        await File.WriteAllTextAsync(basePath + ".txt", plain, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Lyrics download failed");
                }
            }

            task.Status = "scanning";
            var item = await ScanAsync(dest, ct).ConfigureAwait(false);
            if (item is not null)
            {
                task.ItemId = item.Id;
                await AfterImportAsync(item, t.VideoId!, ct).ConfigureAwait(false);
            }

            _local.InvalidateIndex();
        }
        finally
        {
            try
            {
                Directory.Delete(tmpDir, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static (string Ext, string[] Args) ChooseOutput(string srcExt)
    {
        var fmt = Config.DownloadFormat;
        var isOpus = srcExt is "webm" or "opus" or "ogg";
        return fmt switch
        {
            DownloadFormat.M4a => srcExt == "m4a" ? ("m4a", new[] { "-c:a", "copy" }) : ("m4a", new[] { "-c:a", "aac", "-b:a", "256k" }),
            DownloadFormat.Opus => isOpus ? ("opus", new[] { "-c:a", "copy" }) : ("opus", new[] { "-c:a", "libopus", "-b:a", "160k" }),
            DownloadFormat.Mp3 => ("mp3", new[] { "-c:a", "libmp3lame", "-b:a", Math.Clamp(Config.Mp3Bitrate, 96, 320) + "k", "-id3v2_version", "3" }),
            DownloadFormat.Flac => ("flac", new[] { "-c:a", "flac" }),
            _ => isOpus ? ("opus", new[] { "-c:a", "copy" }) : (srcExt == "m4a" ? "m4a" : srcExt, new[] { "-c:a", "copy" }),
        };
    }

    private async Task TranscodeAndTagAsync(string src, string dest, string ext, string[] codecArgs, string? cover, TrackInfo t, string? albumArtist, CancellationToken ct)
    {
        var ffmpeg = _ytDlp.FfmpegPath ?? throw new InvalidOperationException("ffmpeg not found");
        var embedCover = cover is not null && ext is "m4a" or "mp3" or "flac";
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", src };
        if (embedCover)
        {
            args.AddRange(new[] { "-i", cover! });
        }

        args.AddRange(new[] { "-map", "0:a:0" });
        if (embedCover)
        {
            args.AddRange(new[] { "-map", "1:v:0", "-c:v", ext == "flac" ? "copy" : "mjpeg", "-disposition:v:0", "attached_pic" });
        }

        args.AddRange(codecArgs);
        args.AddRange(new[] { "-map_metadata", "-1" });
        void Meta(string k, string? v)
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                args.Add("-metadata");
                args.Add(k + "=" + v);
            }
        }

        Meta("title", t.Title);
        Meta("artist", string.Join("; ", t.Artists.Select(a => a.Name)));
        Meta("album_artist", albumArtist);
        Meta("album", t.Album?.Name ?? t.Title);
        Meta("track", t.TrackNumber?.ToString(CultureInfo.InvariantCulture));
        Meta("date", t.Year?.ToString(CultureInfo.InvariantCulture));
        Meta("comment", "https://music.youtube.com/watch?v=" + t.VideoId);
        Meta(ext == "mp3" ? "TXXX:YOUTUBE_MUSIC_ID" : "YOUTUBE_MUSIC_ID", t.VideoId);
        args.Add(dest);

        var (code, _, stderr) = await YtDlpService.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);
        if (code != 0 && embedCover)
        {
            // some containers/ffmpeg builds reject cover art: retry without it
            _logger.LogDebug("ffmpeg failed with cover art ({Err}); retrying without", stderr);
            await TranscodeAndTagAsync(src, dest, ext, codecArgs, null, t, albumArtist, ct).ConfigureAwait(false);
            return;
        }

        if (code != 0)
        {
            throw new InvalidOperationException("ffmpeg failed: " + stderr.Trim());
        }
    }

    private static string BuildRelativePath(TrackInfo t, string? albumArtist)
    {
        var template = string.IsNullOrWhiteSpace(Config.FileNameTemplate) ? "{albumartist}/{album}/{track} - {title}" : Config.FileNameTemplate;
        var album = t.Album?.Name is { Length: > 0 } a ? a : t.Title;
        var aa = albumArtist ?? t.Artists.FirstOrDefault()?.Name ?? "Unknown Artist";
        var parts = template.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(seg =>
        {
            var s = seg
                .Replace("{albumartist}", aa, StringComparison.OrdinalIgnoreCase)
                .Replace("{artist}", t.Artists.FirstOrDefault()?.Name ?? aa, StringComparison.OrdinalIgnoreCase)
                .Replace("{album}", album, StringComparison.OrdinalIgnoreCase)
                .Replace("{track}", (t.TrackNumber ?? 1).ToString("00", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("{title}", t.Title, StringComparison.OrdinalIgnoreCase)
                .Replace("{year}", t.Year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("{videoid}", t.VideoId, StringComparison.OrdinalIgnoreCase);
            return TextMatch.SafeFileName(s);
        });
        return System.IO.Path.Combine(parts.ToArray());
    }

    /// <summary>Makes Jellyfin pick up a new file and returns its item.</summary>
    private async Task<AudioItem?> ScanAsync(string path, CancellationToken ct)
    {
        await _scanLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // find the closest existing parent folder known to the library and refresh it
            var dir = System.IO.Path.GetDirectoryName(path);
            Folder? folder = null;
            while (!string.IsNullOrEmpty(dir))
            {
                if (_libraryManager.FindByPath(dir, true) is Folder f)
                {
                    folder = f;
                    break;
                }

                dir = System.IO.Path.GetDirectoryName(dir);
            }

            if (folder is null)
            {
                _logger.LogWarning("Download folder {Path} is not inside any Jellyfin library; add it to a music library so downloads appear.", Config.DownloadPath);
                return null;
            }

            var options = new MetadataRefreshOptions(new DirectoryService(_fileSystem))
            {
                MetadataRefreshMode = MetadataRefreshMode.Default,
                ImageRefreshMode = MetadataRefreshMode.Default,
            };
            await folder.ValidateChildren(new Progress<double>(), options, true, false, ct).ConfigureAwait(false);
            return _libraryManager.FindByPath(path, false) as AudioItem;
        }
        finally
        {
            _scanLock.Release();
        }
    }

    /// <summary>Copies favourites/plays from the streaming item and swaps it in playlists.</summary>
    private async Task AfterImportAsync(AudioItem localItem, string videoId, CancellationToken ct)
    {
        try
        {
            localItem.SetProviderId("YouTubeMusic", videoId);
            await _libraryManager.UpdateItemAsync(localItem, localItem.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not tag item with the YouTube Music id");
        }

        var streamItem = _libraryManager.GetItemList(new InternalItemsQuery
        {
            ExternalId = videoId,
            IncludeItemTypes = new[] { BaseItemKind.Audio },
            Recursive = true,
            SourceTypes = new[] { SourceType.Channel },
        }).FirstOrDefault(i => i.ExternalId == videoId);
        if (streamItem is null)
        {
            return;
        }

        // carry over likes and play counts
        foreach (var user in _userManager.GetUsers())
        {
            var from = _userDataManager.GetUserData(user, streamItem);
            if (from is null || (!from.IsFavorite && from.PlayCount == 0))
            {
                continue;
            }

            var to = _userDataManager.GetUserData(user, localItem);
            if (to is null)
            {
                continue;
            }

            to.IsFavorite |= from.IsFavorite;
            to.PlayCount += from.PlayCount;
            to.Played |= from.Played;
            to.LastPlayedDate = new[] { to.LastPlayedDate, from.LastPlayedDate }.Max();
            _userDataManager.SaveUserData(user, localItem, to, UserDataSaveReason.Import, ct);
        }

        if (!Config.ReplaceStreamsWithDownloads)
        {
            return;
        }

        var playlists = _libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.Playlist }, Recursive = true }).OfType<Playlist>();
        foreach (var p in playlists)
        {
            var children = p.LinkedChildren;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i].ItemId != streamItem.Id)
                {
                    continue;
                }

                try
                {
                    await _playlistManager.RemoveItemFromPlaylistAsync(p.Id.ToString("N"), new[] { streamItem.Id.ToString("N") }).ConfigureAwait(false);
                    await _playlistManager.AddItemToPlaylistAsync(p.Id, new[] { localItem.Id }, i, p.OwnerUserId).ConfigureAwait(false);
                    _logger.LogInformation("Replaced stream of {Title} with the downloaded file in playlist {Playlist}", localItem.Name, p.Name);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not update playlist {Playlist}", p.Name);
                }

                break;
            }
        }
    }

    // ================================================================= persistence

    private void Persist()
    {
        try
        {
            var list = _tasks.Values.OrderByDescending(t => t.CreatedAt).Take(1000).ToList();
            File.WriteAllText(StateFile, JsonSerializer.Serialize(list));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not persist download queue");
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StateFile))
            {
                return;
            }

            var list = JsonSerializer.Deserialize<List<DownloadTask>>(File.ReadAllText(StateFile)) ?? new List<DownloadTask>();
            foreach (var t in list)
            {
                if (t.Status is "downloading" or "processing" or "scanning")
                {
                    t.Status = "queued";
                }

                _tasks[t.Id] = t;
                if (t.Status == "queued")
                {
                    _queue.Writer.TryWrite(t);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger.LogWarning(ex, "Could not load the download queue");
        }
    }
}
