using Jellyfin.Plugin.Resonance.Downloads;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Streaming;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Administrative endpoints used by the settings page.</summary>
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class AdminController : ResonanceControllerBase
{
    private readonly YtDlpService _ytDlp;
    private readonly YtMusicClient _yt;
    private readonly StreamUrlSigner _signer;
    private readonly DownloadService _downloads;
    private readonly LocalLibraryService _local;

    /// <summary>Initializes a new instance of the <see cref="AdminController"/> class.</summary>
    /// <param name="ytDlp">yt-dlp.</param>
    /// <param name="yt">YT Music.</param>
    /// <param name="signer">Signer.</param>
    /// <param name="downloads">Downloads.</param>
    /// <param name="local">Local library.</param>
    public AdminController(YtDlpService ytDlp, YtMusicClient yt, StreamUrlSigner signer, DownloadService downloads, LocalLibraryService local)
    {
        _ytDlp = ytDlp;
        _yt = yt;
        _signer = signer;
        _downloads = downloads;
        _local = local;
    }

    /// <summary>Status of the external tools and services.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Status.</returns>
    [HttpGet("Admin/Status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var status = await _ytDlp.GetStatusAsync(ct).ConfigureAwait(false);
        var cfg = Plugin.Instance!.Configuration;
        string? downloadPathStatus = null;
        if (!string.IsNullOrWhiteSpace(cfg.DownloadPath))
        {
            downloadPathStatus = Directory.Exists(cfg.DownloadPath) ? "ok" : "missing";
        }

        return Json(new
        {
            tools = status,
            baseUrl = _signer.BaseUrl(),
            downloadPath = downloadPathStatus,
            activeDownloads = _downloads.List(null).Count(d => d.Status is "queued" or "downloading" or "processing" or "scanning"),
            channelId = _local.ChannelId,
            recentFailures = _ytDlp.RecentFailures,
        });
    }

    /// <summary>Clears the list of recent playback failures.</summary>
    /// <returns>No content.</returns>
    [HttpDelete("Admin/Failures")]
    public IActionResult ClearFailures()
    {
        _ytDlp.ClearFailures();
        return NoContent();
    }

    /// <summary>Installs or updates yt-dlp.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>New status.</returns>
    [HttpPost("Admin/YtDlp/Update")]
    public async Task<IActionResult> UpdateYtDlp(CancellationToken ct)
    {
        await _ytDlp.InstallOrUpdateAsync(ct).ConfigureAwait(false);
        return Json(await _ytDlp.GetStatusAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Tests YouTube Music search and stream resolution end to end.</summary>
    /// <param name="q">Search query.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Diagnostics.</returns>
    [HttpPost("Admin/Test")]
    public async Task<IActionResult> Test([FromQuery] string q = "Daft Punk Get Lucky", CancellationToken ct = default)
    {
        var result = new Dictionary<string, object?>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string? videoId = null;
        try
        {
            var shelves = await _yt.SearchAsync(q, YtSearchFilter.Songs, 5, ct).ConfigureAwait(false);
            var track = shelves.SelectMany(s => s.Items).Select(c => c.Track).FirstOrDefault(t => t?.VideoId is not null);
            videoId = track?.VideoId;
            result["search"] = track is null ? "no results" : $"ok: {track.ArtistNames} – {track.Title} ({videoId})";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result["search"] = "error: " + ex.Message;
        }

        result["searchMs"] = sw.ElapsedMilliseconds;
        if (videoId is not null)
        {
            sw.Restart();
            try
            {
                _ytDlp.Invalidate(videoId);
                var rs = await _ytDlp.ResolveAsync(videoId, ct).ConfigureAwait(false);
                result["stream"] = $"ok: {rs.Codec ?? rs.Ext} {rs.Bitrate}kbps";
                result["streamUrl"] = _signer.AbsoluteUrl(videoId, rs.Ext);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result["stream"] = "error: " + ex.Message;
            }

            result["streamMs"] = sw.ElapsedMilliseconds;
        }

        return Json(result);
    }
}
