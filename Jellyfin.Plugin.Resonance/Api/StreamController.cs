using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Jellyfin.Plugin.Resonance.Streaming;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Proxies YouTube audio streams with HTTP range support.</summary>
public sealed class StreamController : ResonanceControllerBase
{
    private const long ChunkSize = 4 * 1024 * 1024;

    private readonly YtDlpService _ytDlp;
    private readonly StreamUrlSigner _signer;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<StreamController> _logger;

    /// <summary>Initializes a new instance of the <see cref="StreamController"/> class.</summary>
    /// <param name="ytDlp">yt-dlp.</param>
    /// <param name="signer">Signer.</param>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public StreamController(YtDlpService ytDlp, StreamUrlSigner signer, IHttpClientFactory httpClientFactory, ILogger<StreamController> logger)
    {
        _ytDlp = ytDlp;
        _signer = signer;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>Streams the audio of a YouTube video. Anonymous, but requires a valid signature.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="exp">Expiry.</param>
    /// <param name="sig">Signature.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task.</returns>
    [HttpGet("Stream/{videoId}")]
    [HttpHead("Stream/{videoId}")]
    [AllowAnonymous]
    public async Task StreamAsync([FromRoute] string videoId, [FromQuery] long exp, [FromQuery] string? sig, CancellationToken ct)
    {
        if (!YtDlpService.IsValidVideoId(videoId) || !_signer.Validate(videoId, exp, sig))
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        // a copy yt-dlp downloaded earlier because YouTube refused the direct stream
        if (_ytDlp.GetCachedAudio(videoId) is { } cached)
        {
            await ServeFileAsync(cached).ConfigureAwait(false);
            return;
        }

        ResolvedStream rs;
        try
        {
            rs = await _ytDlp.ResolveAsync(videoId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // YtDlpService has already logged and recorded the yt-dlp error
            _logger.LogDebug(ex, "Stream resolution failed for {VideoId}", videoId);
            Response.StatusCode = StatusCodes.Status502BadGateway;
            await Response.WriteAsync("Could not resolve stream: " + ex.Message, ct).ConfigureAwait(false);
            return;
        }

        var client = _httpClientFactory.CreateClient(Upstream.HttpClientName);
        client.Timeout = Timeout.InfiniteTimeSpan;

        // Determine the total size (needed for range responses and seeking)
        if (rs.Size is null)
        {
            var (size, status) = await Upstream.ProbeAsync(client, rs, ct).ConfigureAwait(false);
            if (size is null)
            {
                // URL may have expired: re-resolve once
                _ytDlp.Invalidate(videoId);
                rs = await _ytDlp.ResolveAsync(videoId, ct).ConfigureAwait(false);
                (size, status) = await Upstream.ProbeAsync(client, rs, ct).ConfigureAwait(false);
            }

            if (size is null && Upstream.IsRefusal(status))
            {
                await FallBackToYtDlpAsync(videoId, rs, Http(status) + " for the first byte, also with a fresh stream URL", ct).ConfigureAwait(false);
                return;
            }

            rs.Size ??= size;
        }

        Response.Headers.AcceptRanges = "bytes";
        Response.ContentType = rs.MimeType;
        Response.Headers.CacheControl = "private, max-age=3600";

        if (rs.Size is not { } total)
        {
            // unknown length: plain pass-through
            if (HttpMethods.IsHead(Request.Method))
            {
                return;
            }

            using var req = Upstream.NewRequest(rs, null, null);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                await FallBackToYtDlpAsync(videoId, rs, Http(resp.StatusCode) + ", also with a fresh stream URL", ct).ConfigureAwait(false);
                return;
            }

            Response.StatusCode = (int)resp.StatusCode;
            await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await s.CopyToAsync(Response.Body, ct).ConfigureAwait(false);
            return;
        }

        long start = 0, end = total - 1;
        var hasRange = false;
        if (RangeHeaderValue.TryParse(Request.Headers.Range.ToString(), out var range) && range.Ranges.Count == 1)
        {
            var r = range.Ranges.First();
            if (r.From is { } f)
            {
                start = f;
                end = r.To is { } to ? Math.Min(to, total - 1) : total - 1;
            }
            else if (r.To is { } suffix)
            {
                start = Math.Max(0, total - suffix);
            }

            hasRange = true;
            if (start > end || start >= total)
            {
                Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                Response.Headers.ContentRange = "bytes */" + total.ToString(CultureInfo.InvariantCulture);
                return;
            }
        }

        Response.StatusCode = hasRange ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
        Response.ContentLength = end - start + 1;
        if (hasRange)
        {
            Response.Headers.ContentRange = string.Create(CultureInfo.InvariantCulture, $"bytes {start}-{end}/{total}");
        }

        if (HttpMethods.IsHead(Request.Method))
        {
            return;
        }

        var pos = start;
        var retried = false;
        while (pos <= end && !ct.IsCancellationRequested)
        {
            var chunkEnd = Math.Min(end, pos + ChunkSize - 1);
            using var req = Upstream.NewRequest(rs, pos, chunkEnd);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (Upstream.IsRefusal(resp.StatusCode) && !retried)
            {
                retried = true;
                _ytDlp.Invalidate(videoId);
                rs = await _ytDlp.ResolveAsync(videoId, ct).ConfigureAwait(false);
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                var why = string.Create(CultureInfo.InvariantCulture, $"{Http(resp.StatusCode)} at byte {pos}{(retried ? ", also with a fresh stream URL" : string.Empty)}");
                if (!Response.HasStarted)
                {
                    await FallBackToYtDlpAsync(videoId, rs, why, ct).ConfigureAwait(false);
                    return;
                }

                // part of the song has already been sent: fetch a copy now, so the player's retry can use it
                _logger.LogWarning("YouTube stopped serving {VideoId} part-way: {Why} ({Url}); downloading it with yt-dlp for the retry", videoId, why, Upstream.Describe(rs.Url));
                _ytDlp.CacheAudioInBackground(videoId);
                return;
            }

            await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[81920];
            int read;
            while ((read = await s.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await Response.Body.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                pos += read;
            }

            if (pos <= chunkEnd)
            {
                // short read: continue from where we are
                continue;
            }
        }
    }

    /// <summary>Resolves a track in the background so playback starts instantly.</summary>
    /// <param name="videoId">Video id.</param>
    /// <returns>No content.</returns>
    [HttpPost("Stream/{videoId}/Prefetch")]
    [Authorize]
    public IActionResult Prefetch([FromRoute] string videoId)
    {
        if (YtDlpService.IsValidVideoId(videoId))
        {
            _ytDlp.Prefetch(videoId);
        }

        return NoContent();
    }

    /// <summary>
    /// When YouTube refuses to serve the stream URL, has yt-dlp download the song and plays that copy.
    /// yt-dlp's own downloader can often fetch songs whose stream URL is refused when fetched directly.
    /// </summary>
    private async Task FallBackToYtDlpAsync(string videoId, ResolvedStream rs, string why, CancellationToken ct)
    {
        var detail = why + " (" + Upstream.Describe(rs.Url) + ")";
        _logger.LogInformation("YouTube refused the stream for {VideoId}: {Detail}. Downloading it with yt-dlp instead", videoId, detail);
        string file;
        try
        {
            file = await _ytDlp.CacheAudioAsync(videoId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ytDlp.RecordFailure(videoId, "download", "YouTube refused the stream: " + detail + ". yt-dlp could not download it either: " + ex.Message);
            if (!Response.HasStarted)
            {
                Response.Clear();
                Response.StatusCode = StatusCodes.Status502BadGateway;
            }

            return;
        }

        if (!Response.HasStarted)
        {
            Response.Clear(); // drop the headers set up for the direct stream
        }

        await ServeFileAsync(file).ConfigureAwait(false);
    }

    private Task ServeFileAsync(string path)
    {
        var mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".m4a" or ".mp4" => "audio/mp4",
            ".webm" => "audio/webm",
            ".opus" or ".ogg" => "audio/ogg",
            ".mp3" => "audio/mpeg",
            _ => "application/octet-stream",
        };
        Response.Headers.CacheControl = "private, max-age=3600";
        return new PhysicalFileResult(path, mime) { EnableRangeProcessing = true }.ExecuteResultAsync(ControllerContext);
    }

    private static string Http(HttpStatusCode status)
        => string.Create(CultureInfo.InvariantCulture, $"YouTube answered HTTP {(int)status} {status}");
}
