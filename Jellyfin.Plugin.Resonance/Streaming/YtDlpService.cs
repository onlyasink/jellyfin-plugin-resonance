using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Streaming;

/// <summary>A resolved, directly fetchable audio stream.</summary>
public sealed class ResolvedStream
{
    /// <summary>Gets or sets the upstream URL.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets the container extension (m4a, webm ...).</summary>
    public string Ext { get; set; } = "m4a";

    /// <summary>Gets or sets the audio codec (mp4a.40.2, opus ...).</summary>
    public string? Codec { get; set; }

    /// <summary>Gets or sets the bitrate in kbps.</summary>
    public double? Bitrate { get; set; }

    /// <summary>Gets or sets the sample rate.</summary>
    public int? SampleRate { get; set; }

    /// <summary>Gets or sets the size in bytes, if known.</summary>
    public long? Size { get; set; }

    /// <summary>Gets or sets the duration in seconds.</summary>
    public double? Duration { get; set; }

    /// <summary>Gets or sets headers required by the upstream.</summary>
    public Dictionary<string, string> Headers { get; set; } = new();

    /// <summary>Gets or sets when the entry expires.</summary>
    public DateTimeOffset Expires { get; set; }

    /// <summary>Gets the MIME type.</summary>
    public string MimeType => Ext switch
    {
        "m4a" or "mp4" => "audio/mp4",
        "webm" => "audio/webm",
        "mp3" => "audio/mpeg",
        "opus" or "ogg" => "audio/ogg",
        _ => "application/octet-stream",
    };

    /// <summary>Gets the normalised codec name Jellyfin understands.</summary>
    public string JellyfinCodec => Codec is null ? (Ext == "webm" ? "opus" : "aac")
        : Codec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase) ? "aac"
        : Codec.StartsWith("opus", StringComparison.OrdinalIgnoreCase) ? "opus"
        : Codec.StartsWith("vorbis", StringComparison.OrdinalIgnoreCase) ? "vorbis"
        : Codec;
}

/// <summary>Wraps the yt-dlp executable: discovery, installation, stream resolution and downloads.</summary>
public sealed class YtDlpService
{
    private readonly ILogger<YtDlpService> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly ConcurrentDictionary<string, ResolvedStream> _cache = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<ResolvedStream>>> _inflight = new();
    private readonly SemaphoreSlim _installLock = new(1, 1);
    private readonly SemaphoreSlim _resolveConcurrency = new(4, 4);
    private string? _resolvedPath;
    private string? _jsRuntimeArg;
    private bool _jsRuntimeChecked;
    private readonly ConcurrentQueue<StreamFailure> _failures = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _caching = new();
    private string? _warnedCookiesPath;

    /// <summary>Initializes a new instance of the <see cref="YtDlpService"/> class.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="mediaEncoder">Media encoder (for the ffmpeg path).</param>
    public YtDlpService(ILogger<YtDlpService> logger, IHttpClientFactory httpClientFactory, IMediaEncoder mediaEncoder)
    {
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _mediaEncoder = mediaEncoder;
    }

    private static string ToolsDir
    {
        get
        {
            var dir = Path.Combine(Plugin.Instance!.DataFolderPath, "bin");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Gets the ffmpeg path used by Jellyfin.</summary>
    public string? FfmpegPath => string.IsNullOrEmpty(_mediaEncoder.EncoderPath) ? FindOnPath("ffmpeg") : _mediaEncoder.EncoderPath;

    /// <summary>Returns status information for the settings page.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Status.</returns>
    public async Task<Dictionary<string, string?>> GetStatusAsync(CancellationToken ct)
    {
        var status = new Dictionary<string, string?>();
        try
        {
            var path = await GetExecutableAsync(ct).ConfigureAwait(false);
            status["ytDlpPath"] = path;
            var (code, stdout, _) = await RunAsync(path, new[] { "--version" }, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            status["ytDlpVersion"] = code == 0 ? stdout.Trim() : "error";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            status["ytDlpError"] = ex.Message;
        }

        status["jsRuntime"] = await GetJsRuntimeArgAsync(ct).ConfigureAwait(false) ?? "none found";
        status["ffmpeg"] = FfmpegPath;
        status["cachedStreams"] = _cache.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (level, text) = StreamDiagnostics.InspectCookies(Plugin.Instance!.Configuration.YtDlpCookiesPath, DateTimeOffset.UtcNow);
        status["cookies"] = text;
        status["cookiesLevel"] = level;
        return status;
    }

    // ================================================================ failures

    /// <summary>Gets the most recent songs that could not be streamed, newest first.</summary>
    public IReadOnlyList<StreamFailure> RecentFailures => _failures.Reverse().ToList();

    /// <summary>Forgets the recorded failures.</summary>
    public void ClearFailures() => _failures.Clear();

    /// <summary>Records a song that could not be streamed, and logs it with its likely cause.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="stage">"resolve", "stream" or "download".</param>
    /// <param name="error">The error.</param>
    public void RecordFailure(string videoId, string stage, string error)
    {
        var cookiesUsed = CookiesFileInUse();
        var hint = StreamDiagnostics.Classify(error, cookiesUsed);
        _logger.LogWarning(
            "Could not play {VideoId} ({Stage}, cookies {Cookies}): {Error}{Hint}",
            videoId,
            stage,
            cookiesUsed ? "on" : "off",
            error,
            hint.Length > 0 ? " -> " + hint : string.Empty);

        var now = DateTimeOffset.UtcNow;
        if (_failures.Any(f => f.VideoId == videoId && f.Stage == stage && now - f.Time < TimeSpan.FromSeconds(30)))
        {
            return; // the player retries once; keep one row per failure
        }

        _failures.Enqueue(new StreamFailure { Time = now, VideoId = videoId, Stage = stage, Error = error, Hint = hint, CookiesUsed = cookiesUsed });
        while (_failures.Count > 50 && _failures.TryDequeue(out _))
        {
        }
    }

    private static bool CookiesFileInUse()
    {
        var path = Plugin.Instance?.Configuration.YtDlpCookiesPath;
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
    }

    // ================================================================ resolve

    /// <summary>Resolves a playable audio URL for a YouTube video id (cached).</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The resolved stream.</returns>
    public async Task<ResolvedStream> ResolveAsync(string videoId, CancellationToken ct)
    {
        ValidateVideoId(videoId);
        if (_cache.TryGetValue(videoId, out var hit) && hit.Expires > DateTimeOffset.UtcNow)
        {
            return hit;
        }

        var lazy = _inflight.GetOrAdd(videoId, id => new Lazy<Task<ResolvedStream>>(() => ResolveUncachedAsync(id)));
        try
        {
            return await lazy.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompleted)
            {
                _inflight.TryRemove(videoId, out _);
            }
        }
    }

    /// <summary>Drops a cached resolution (e.g. after the upstream returned 403).</summary>
    /// <param name="videoId">Video id.</param>
    public void Invalidate(string videoId)
    {
        _cache.TryRemove(videoId, out _);
        _inflight.TryRemove(videoId, out _);
    }

    /// <summary>Resolves in the background so playback starts instantly later.</summary>
    /// <param name="videoId">Video id.</param>
    public void Prefetch(string videoId)
    {
        if (_cache.ContainsKey(videoId))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var rs = await ResolveAsync(videoId, CancellationToken.None).ConfigureAwait(false);
                if (GetCachedAudio(videoId) is not null)
                {
                    return;
                }

                // make sure YouTube will actually serve this URL, so the next song doesn't stall on a 403
                var client = _httpClientFactory.CreateClient(Upstream.HttpClientName);
                var (size, status) = await Upstream.ProbeAsync(client, rs, CancellationToken.None).ConfigureAwait(false);
                if (Upstream.IsRefusal(status))
                {
                    Invalidate(videoId);
                    rs = await ResolveAsync(videoId, CancellationToken.None).ConfigureAwait(false);
                    (size, status) = await Upstream.ProbeAsync(client, rs, CancellationToken.None).ConfigureAwait(false);
                }

                if (Upstream.IsRefusal(status))
                {
                    _logger.LogInformation(
                        "YouTube refused the stream for upcoming {VideoId} with HTTP {Status} ({Url}); downloading it with yt-dlp instead",
                        videoId,
                        (int)status,
                        Upstream.Describe(rs.Url));
                    await CacheAudioAsync(videoId, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    rs.Size ??= size;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Prefetch of {VideoId} failed", videoId);
            }
        });
    }

    private async Task<ResolvedStream> ResolveUncachedAsync(string videoId)
    {
        await _resolveConcurrency.WaitAsync().ConfigureAwait(false);
        try
        {
            var cfg = Plugin.Instance!.Configuration;
            var exe = await GetExecutableAsync(CancellationToken.None).ConfigureAwait(false);
            var args = new List<string>
            {
                "-J", "--no-playlist", "--no-progress",
                "-f", string.IsNullOrWhiteSpace(cfg.StreamFormat) ? "bestaudio[ext=m4a]/bestaudio" : cfg.StreamFormat,
            };
            await AddCommonArgsAsync(args, CancellationToken.None).ConfigureAwait(false);
            args.Add("https://music.youtube.com/watch?v=" + videoId);

            var sw = Stopwatch.StartNew();
            var (code, stdout, stderr) = await RunAsync(exe, args, TimeSpan.FromSeconds(90), CancellationToken.None).ConfigureAwait(false);
            if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                // fall back to the regular YouTube URL (some tracks are only reachable there)
                var musicError = StreamDiagnostics.Summarize(stderr);
                _logger.LogDebug("yt-dlp failed for {VideoId} on music.youtube.com, trying youtube.com: {Error}", videoId, musicError);
                args[^1] = "https://www.youtube.com/watch?v=" + videoId;
                (code, stdout, stderr) = await RunAsync(exe, args, TimeSpan.FromSeconds(90), CancellationToken.None).ConfigureAwait(false);
                if (code != 0 || string.IsNullOrWhiteSpace(stdout))
                {
                    var error = StreamDiagnostics.Summarize(stderr);
                    if (musicError.Length > 0 && musicError != error)
                    {
                        error = "music.youtube.com: " + musicError + " || youtube.com: " + error;
                    }

                    RecordFailure(videoId, "resolve", error);
                    throw new InvalidOperationException("yt-dlp could not resolve " + videoId + ": " + error);
                }
            }

            if (!string.IsNullOrWhiteSpace(stderr))
            {
                _logger.LogDebug("yt-dlp warnings for {VideoId}: {Warnings}", videoId, StreamDiagnostics.Summarize(stderr));
            }

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            var fmt = root;
            if (!root.TryGetProperty("url", out _) && root.TryGetProperty("requested_formats", out var rf) && rf.GetArrayLength() > 0)
            {
                fmt = rf[0];
            }

            var rs = new ResolvedStream
            {
                Url = fmt.GetProperty("url").GetString()!,
                Ext = fmt.TryGetProperty("ext", out var ext) ? ext.GetString() ?? "m4a" : "m4a",
                Codec = fmt.TryGetProperty("acodec", out var ac) ? ac.GetString() : null,
                Bitrate = fmt.TryGetProperty("abr", out var abr) && abr.ValueKind == JsonValueKind.Number ? abr.GetDouble() : null,
                SampleRate = fmt.TryGetProperty("asr", out var asr) && asr.ValueKind == JsonValueKind.Number ? asr.GetInt32() : null,
                Size = TryLong(fmt, "filesize") ?? TryLong(fmt, "filesize_approx"),
                Duration = root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : null,
            };
            if (fmt.TryGetProperty("http_headers", out var hh) && hh.ValueKind == JsonValueKind.Object)
            {
                foreach (var h in hh.EnumerateObject())
                {
                    if (h.Value.ValueKind == JsonValueKind.String)
                    {
                        rs.Headers[h.Name] = h.Value.GetString()!;
                    }
                }
            }

            var ttl = TimeSpan.FromMinutes(Math.Clamp(cfg.StreamUrlCacheMinutes, 5, 330));
            var expireParam = TryGetExpire(rs.Url);
            rs.Expires = expireParam is { } exp && exp - TimeSpan.FromMinutes(10) < DateTimeOffset.UtcNow + ttl
                ? exp - TimeSpan.FromMinutes(10)
                : DateTimeOffset.UtcNow + ttl;
            _cache[videoId] = rs;
            _logger.LogDebug("Resolved {VideoId} ({Ext}/{Codec}) in {Ms} ms", videoId, rs.Ext, rs.Codec, sw.ElapsedMilliseconds);

            // keep the cache from growing without bound
            if (_cache.Count > 2000)
            {
                foreach (var kv in _cache.Where(k => k.Value.Expires < DateTimeOffset.UtcNow).ToList())
                {
                    _cache.TryRemove(kv.Key, out _);
                }
            }

            return rs;
        }
        finally
        {
            _resolveConcurrency.Release();
        }
    }

    private static long? TryLong(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (long)v.GetDouble() : null;

    private static DateTimeOffset? TryGetExpire(string url)
    {
        var m = System.Text.RegularExpressions.Regex.Match(url, @"[?&]expire=(\d+)");
        return m.Success && long.TryParse(m.Groups[1].Value, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : null;
    }

    // ================================================================ playback copies

    private static string StreamCacheDir => Path.Combine(Plugin.Instance!.DataFolderPath, "stream-cache");

    /// <summary>Returns a copy of the song that yt-dlp downloaded for playback, if there is one.</summary>
    /// <param name="videoId">Video id.</param>
    /// <returns>The file path, or null.</returns>
    public string? GetCachedAudio(string videoId)
    {
        ValidateVideoId(videoId);
        var dir = StreamCacheDir;
        if (!Directory.Exists(dir))
        {
            return null;
        }

        var file = Directory.EnumerateFiles(dir, videoId + ".*").FirstOrDefault();
        if (file is not null)
        {
            try
            {
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // keeps recently played songs in the cache
            }
            catch (IOException)
            {
            }
        }

        return file;
    }

    /// <summary>
    /// Has yt-dlp download the song for playback. Used when YouTube refuses to serve the stream URL directly:
    /// yt-dlp's own downloader can often still fetch it.
    /// </summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ct">Cancellation token (the download itself carries on, so a retry can use it).</param>
    /// <returns>The file path.</returns>
    public async Task<string> CacheAudioAsync(string videoId, CancellationToken ct)
    {
        if (GetCachedAudio(videoId) is { } hit)
        {
            return hit;
        }

        var lazy = _caching.GetOrAdd(videoId, id => new Lazy<Task<string>>(() => DownloadToCacheAsync(id)));
        try
        {
            return await lazy.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompleted)
            {
                _caching.TryRemove(videoId, out _);
            }
        }
    }

    /// <summary>Starts <see cref="CacheAudioAsync"/> in the background.</summary>
    /// <param name="videoId">Video id.</param>
    public void CacheAudioInBackground(string videoId)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await CacheAudioAsync(videoId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Background download of {VideoId} failed", videoId);
            }
        });
    }

    private async Task<string> DownloadToCacheAsync(string videoId)
    {
        var dir = StreamCacheDir;
        var tmp = Path.Combine(dir, "tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sw = Stopwatch.StartNew();
            var file = await DownloadAudioAsync(videoId, tmp, null, CancellationToken.None).ConfigureAwait(false);
            var target = Path.Combine(dir, Path.GetFileName(file));
            File.Move(file, target, overwrite: true);
            _logger.LogInformation("yt-dlp downloaded {VideoId} for playback in {Ms} ms", videoId, sw.ElapsedMilliseconds);
            PruneStreamCache(target);
            return target;
        }
        finally
        {
            try
            {
                Directory.Delete(tmp, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Keeps the playback copies under 1 GB and no older than two days.</summary>
    private void PruneStreamCache(string keep)
    {
        try
        {
            var files = new DirectoryInfo(StreamCacheDir).GetFiles()
                .Where(f => f.FullName != keep)
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();
            var total = files.Sum(f => f.Length) + new FileInfo(keep).Length;
            foreach (var f in files)
            {
                if (total <= 1L << 30 && f.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-2))
                {
                    break;
                }

                total -= f.Length;
                f.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not prune the playback cache");
        }
    }

    // ================================================================ download

    /// <summary>Downloads the best audio of a video into <paramref name="directory"/>.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="directory">Target directory (temporary).</param>
    /// <param name="progress">Progress callback (0-100).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The downloaded file path.</returns>
    public async Task<string> DownloadAudioAsync(string videoId, string directory, Action<double>? progress, CancellationToken ct)
    {
        ValidateVideoId(videoId);
        Directory.CreateDirectory(directory);
        var exe = await GetExecutableAsync(ct).ConfigureAwait(false);
        var args = new List<string>
        {
            "--no-playlist", "--newline", "--no-part", "--no-mtime",
            "-f", "bestaudio[ext=m4a]/bestaudio[acodec=opus]/bestaudio",
            "-o", Path.Combine(directory, videoId + ".%(ext)s"),
            "--progress-template", "download:PROGRESS %(progress._percent_str)s",
        };
        var ffmpeg = FfmpegPath;
        if (!string.IsNullOrEmpty(ffmpeg))
        {
            args.Add("--ffmpeg-location");
            args.Add(ffmpeg);
        }

        await AddCommonArgsAsync(args, ct).ConfigureAwait(false);
        args.Add("https://music.youtube.com/watch?v=" + videoId);

        var (code, _, stderr) = await RunAsync(exe, args, TimeSpan.FromMinutes(20), ct, line =>
        {
            if (line.StartsWith("PROGRESS", StringComparison.Ordinal))
            {
                var pct = line[8..].Trim().TrimEnd('%');
                if (double.TryParse(pct, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p))
                {
                    progress?.Invoke(p);
                }
            }
        }).ConfigureAwait(false);

        var file = Directory.EnumerateFiles(directory, videoId + ".*").FirstOrDefault(f => !f.EndsWith(".part", StringComparison.Ordinal));
        if (code != 0 || file is null)
        {
            throw new InvalidOperationException("yt-dlp download failed: " + StreamDiagnostics.Summarize(stderr));
        }

        return file;
    }

    // ================================================================ installation

    /// <summary>Returns the yt-dlp executable path, installing it if allowed.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Path.</returns>
    public async Task<string> GetExecutableAsync(CancellationToken ct)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (!string.IsNullOrWhiteSpace(cfg.YtDlpPath))
        {
            if (File.Exists(cfg.YtDlpPath))
            {
                return cfg.YtDlpPath;
            }

            throw new FileNotFoundException("Configured yt-dlp path does not exist: " + cfg.YtDlpPath);
        }

        if (_resolvedPath is not null && File.Exists(_resolvedPath))
        {
            return _resolvedPath;
        }

        var local = Path.Combine(ToolsDir, LocalExeName);
        if (File.Exists(local))
        {
            return _resolvedPath = local;
        }

        var onPath = FindOnPath("yt-dlp");
        if (onPath is not null)
        {
            return _resolvedPath = onPath;
        }

        if (!cfg.AutoInstallYtDlp)
        {
            throw new FileNotFoundException("yt-dlp was not found. Install it, set its path in the plugin settings, or enable automatic installation.");
        }

        await InstallOrUpdateAsync(ct).ConfigureAwait(false);
        return _resolvedPath = local;
    }

    /// <summary>Downloads (or re-downloads) the latest yt-dlp release into the plugin data folder.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task InstallOrUpdateAsync(CancellationToken ct)
    {
        await _installLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var local = Path.Combine(ToolsDir, LocalExeName);
            var managed = _resolvedPath is null || _resolvedPath == local;
            if (File.Exists(local) || !managed)
            {
                // Let yt-dlp update itself when it is a standalone build we manage
                if (File.Exists(local))
                {
                    var (code, stdout, stderr) = await RunAsync(local, new[] { "-U" }, TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);
                    _logger.LogInformation("yt-dlp self-update exited with {Code}: {Out}", code, LastLines(stdout + stderr));
                    if (code == 0)
                    {
                        return;
                    }
                }
                else
                {
                    return;
                }
            }

            var asset = ReleaseAssetName;
            var url = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/" + asset;
            _logger.LogInformation("Downloading yt-dlp from {Url}", url);
            var client = _httpClientFactory.CreateClient(nameof(YtDlpService));
            client.Timeout = TimeSpan.FromMinutes(5);
            var tmp = local + ".download";
            await using (var src = await client.GetStreamAsync(url, ct).ConfigureAwait(false))
            await using (var dst = File.Create(tmp))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }

            File.Move(tmp, local, true);
            MakeExecutable(local);
            _resolvedPath = local;
            _logger.LogInformation("yt-dlp installed to {Path}", local);
        }
        finally
        {
            _installLock.Release();
        }
    }

    private static string LocalExeName => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "yt-dlp.exe" : "yt-dlp";

    private static string ReleaseAssetName
    {
        get
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return RuntimeInformation.OSArchitecture == Architecture.X86 ? "yt-dlp_x86.exe" : "yt-dlp.exe";
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return "yt-dlp_macos";
            }

            return RuntimeInformation.OSArchitecture switch
            {
                Architecture.Arm64 => "yt-dlp_linux_aarch64",
                Architecture.Arm => "yt-dlp_linux_armv7l",
                _ => IsMusl() ? "yt-dlp_musllinux" : "yt-dlp_linux",
            };
        }
    }

    private static bool IsMusl()
    {
        try
        {
            return Directory.Exists("/lib") && Directory.EnumerateFiles("/lib", "ld-musl-*").Any();
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task<string?> GetJsRuntimeArgAsync(CancellationToken ct)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (!string.IsNullOrWhiteSpace(cfg.YtDlpJsRuntime))
        {
            return cfg.YtDlpJsRuntime.Trim();
        }

        if (_jsRuntimeChecked)
        {
            return _jsRuntimeArg;
        }

        // yt-dlp needs an external JavaScript runtime to solve YouTube's challenges.
        var localDeno = Path.Combine(ToolsDir, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "deno.exe" : "deno");
        if (File.Exists(localDeno))
        {
            _jsRuntimeArg = "deno:" + localDeno;
        }
        else if (FindOnPath("deno") is { } deno)
        {
            _jsRuntimeArg = "deno:" + deno;
        }
        else if (FindOnPath("node") is { } node)
        {
            _jsRuntimeArg = "node:" + node;
        }
        else if (FindOnPath("bun") is { } bun)
        {
            _jsRuntimeArg = "bun:" + bun;
        }
        else if (cfg.AutoInstallYtDlp)
        {
            try
            {
                await InstallDenoAsync(localDeno, ct).ConfigureAwait(false);
                _jsRuntimeArg = "deno:" + localDeno;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not install Deno; yt-dlp may be unable to play some tracks. Install deno or node and restart.");
            }
        }

        _jsRuntimeChecked = true;
        return _jsRuntimeArg;
    }

    private async Task InstallDenoAsync(string target, CancellationToken ct)
    {
        string triple;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            triple = "x86_64-pc-windows-msvc";
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            triple = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64-apple-darwin" : "x86_64-apple-darwin";
        }
        else
        {
            if (IsMusl())
            {
                throw new PlatformNotSupportedException("Deno has no musl build; install node or deno manually.");
            }

            triple = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64-unknown-linux-gnu" : "x86_64-unknown-linux-gnu";
        }

        var url = $"https://github.com/denoland/deno/releases/latest/download/deno-{triple}.zip";
        _logger.LogInformation("Downloading Deno JavaScript runtime for yt-dlp from {Url}", url);
        var client = _httpClientFactory.CreateClient(nameof(YtDlpService));
        client.Timeout = TimeSpan.FromMinutes(5);
        var zipPath = target + ".zip";
        await using (var src = await client.GetStreamAsync(url, ct).ConfigureAwait(false))
        await using (var dst = File.Create(zipPath))
        {
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        }

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var entry = zip.Entries.First(e => e.Name.StartsWith("deno", StringComparison.OrdinalIgnoreCase));
            entry.ExtractToFile(target, true);
        }

        File.Delete(zipPath);
        MakeExecutable(target);
    }

    private async Task AddCommonArgsAsync(List<string> args, CancellationToken ct)
    {
        var cfg = Plugin.Instance!.Configuration;
        var js = await GetJsRuntimeArgAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(js))
        {
            args.Add("--js-runtimes");
            args.Add(js);
        }

        if (!string.IsNullOrWhiteSpace(cfg.YtDlpCookiesPath))
        {
            if (File.Exists(cfg.YtDlpCookiesPath))
            {
                args.Add("--cookies");
                args.Add(cfg.YtDlpCookiesPath);
            }
            else if (_warnedCookiesPath != cfg.YtDlpCookiesPath)
            {
                _warnedCookiesPath = cfg.YtDlpCookiesPath;
                _logger.LogWarning("The cookies file {Path} does not exist, so yt-dlp is running without cookies", cfg.YtDlpCookiesPath);
            }
        }

        if (!string.IsNullOrWhiteSpace(cfg.YtDlpExtraArgs))
        {
            args.AddRange(SplitArgs(cfg.YtDlpExtraArgs));
        }

        args.Add("--cache-dir");
        args.Add(Path.Combine(Plugin.Instance.DataFolderPath, "yt-dlp-cache"));
    }

    // ================================================================ helpers

    /// <summary>Validates a YouTube video id (prevents argument injection).</summary>
    /// <param name="videoId">Video id.</param>
    public static void ValidateVideoId(string videoId)
    {
        if (!IsValidVideoId(videoId))
        {
            throw new ArgumentException("Invalid video id", nameof(videoId));
        }
    }

    /// <summary>Returns whether a string looks like a YouTube video id.</summary>
    /// <param name="videoId">Candidate.</param>
    /// <returns>True when valid.</returns>
    public static bool IsValidVideoId(string? videoId)
        => videoId is { Length: 11 } && videoId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static IEnumerable<string> SplitArgs(string s)
    {
        var cur = new StringBuilder();
        var inQuote = false;
        foreach (var c in s)
        {
            if (c == '"')
            {
                inQuote = !inQuote;
            }
            else if (char.IsWhiteSpace(c) && !inQuote)
            {
                if (cur.Length > 0)
                {
                    yield return cur.ToString();
                    cur.Clear();
                }
            }
            else
            {
                cur.Append(c);
            }
        }

        if (cur.Length > 0)
        {
            yield return cur.ToString();
        }
    }

    private static string LastLines(string s, int n = 4)
        => string.Join(" | ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(n));

    /// <summary>Finds an executable on PATH.</summary>
    /// <param name="name">Executable name.</param>
    /// <returns>Path or null.</returns>
    public static string? FindOnPath(string name)
    {
        var exts = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? new[] { ".exe", ".cmd", string.Empty } : new[] { string.Empty };
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(new[] { "/usr/local/bin", "/usr/bin", "/opt/homebrew/bin" });
        foreach (var dir in dirs)
        {
            foreach (var ext in exts)
            {
                var p = Path.Combine(dir, name + ext);
                if (File.Exists(p))
                {
                    return p;
                }
            }
        }

        return null;
    }

    private static void MakeExecutable(string path)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    /// <summary>Runs a process and captures output.</summary>
    /// <param name="exe">Executable.</param>
    /// <param name="args">Arguments.</param>
    /// <param name="timeout">Timeout.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="onStdoutLine">Optional line callback.</param>
    /// <returns>Exit code and output.</returns>
    public static async Task<(int Code, string Stdout, string Stderr)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct, Action<string>? onStdoutLine = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            if (onStdoutLine is not null)
            {
                onStdoutLine(e.Data);
            }
            else
            {
                stdout.AppendLine(e.Data);
            }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stderr.AppendLine(e.Data);
            }
        };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                proc.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }

            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return (-1, stdout.ToString(), stderr + "\nTimed out");
        }

        return (proc.ExitCode, stdout.ToString(), stderr.ToString());
    }
}
