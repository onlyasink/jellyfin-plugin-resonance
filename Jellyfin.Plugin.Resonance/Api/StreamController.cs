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

        var client = _httpClientFactory.CreateClient("ResonanceStream");
        client.Timeout = Timeout.InfiniteTimeSpan;

        // Determine the total size (needed for range responses and seeking)
        if (rs.Size is null)
        {
            rs.Size = await ProbeSizeAsync(client, rs, ct).ConfigureAwait(false);
            if (rs.Size is null)
            {
                // URL may have expired: re-resolve once
                _ytDlp.Invalidate(videoId);
                rs = await _ytDlp.ResolveAsync(videoId, ct).ConfigureAwait(false);
                rs.Size ??= await ProbeSizeAsync(client, rs, ct).ConfigureAwait(false);
            }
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

            using var req = NewRequest(rs, null, null);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _ytDlp.RecordFailure(
                    videoId,
                    "stream",
                    string.Create(CultureInfo.InvariantCulture, $"YouTube answered HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}, after fetching a fresh stream URL"));
                Response.StatusCode = StatusCodes.Status502BadGateway;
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
            using var req = NewRequest(rs, pos, chunkEnd);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.NotFound && !retried)
            {
                retried = true;
                _ytDlp.Invalidate(videoId);
                rs = await _ytDlp.ResolveAsync(videoId, ct).ConfigureAwait(false);
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                _ytDlp.RecordFailure(
                    videoId,
                    "stream",
                    string.Create(CultureInfo.InvariantCulture, $"YouTube answered HTTP {(int)resp.StatusCode} {resp.ReasonPhrase} at byte {pos}{(retried ? ", after fetching a fresh stream URL" : string.Empty)}"));
                if (pos == start && !Response.HasStarted)
                {
                    Response.StatusCode = StatusCodes.Status502BadGateway;
                }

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

    private static HttpRequestMessage NewRequest(ResolvedStream rs, long? from, long? to)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, rs.Url);
        foreach (var (k, v) in rs.Headers)
        {
            if (!k.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.TryAddWithoutValidation(k, v);
            }
        }

        if (from is not null)
        {
            req.Headers.Range = new RangeHeaderValue(from, to);
        }

        return req;
    }

    private static async Task<long?> ProbeSizeAsync(HttpClient client, ResolvedStream rs, CancellationToken ct)
    {
        using var req = NewRequest(rs, 0, 0);
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        return resp.Content.Headers.ContentRange?.Length ?? (resp.StatusCode == HttpStatusCode.OK ? resp.Content.Headers.ContentLength : null);
    }
}
