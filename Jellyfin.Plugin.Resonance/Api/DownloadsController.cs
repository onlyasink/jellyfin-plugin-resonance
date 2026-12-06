using Jellyfin.Plugin.Resonance.Downloads;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Playlists;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Downloads streaming tracks into the music library.</summary>
[Authorize]
public sealed class DownloadsController : ResonanceControllerBase
{
    private readonly DownloadService _downloads;
    private readonly PlaylistService _playlists;
    private readonly YtMusicClient _yt;

    /// <summary>Initializes a new instance of the <see cref="DownloadsController"/> class.</summary>
    /// <param name="downloads">Downloads.</param>
    /// <param name="playlists">Playlists.</param>
    /// <param name="yt">YT Music.</param>
    public DownloadsController(DownloadService downloads, PlaylistService playlists, YtMusicClient yt)
    {
        _downloads = downloads;
        _playlists = playlists;
        _yt = yt;
    }

    /// <summary>Queues tracks for download.</summary>
    /// <param name="body">Tracks (Force = download even when a local copy exists).</param>
    /// <returns>Tasks.</returns>
    [HttpPost("Downloads")]
    public IActionResult Enqueue([FromBody] TracksBody body)
    {
        EnsureAllowed();
        return Json(_downloads.Enqueue(CurrentUser, body.Tracks, body.Force));
    }

    /// <summary>Queues every streaming track of a Jellyfin playlist.</summary>
    /// <param name="id">Playlist id.</param>
    /// <returns>Tasks.</returns>
    [HttpPost("Downloads/Playlist/{id:guid}")]
    public IActionResult EnqueuePlaylist([FromRoute] Guid id)
    {
        EnsureAllowed();
        var user = CurrentUser;
        var p = _playlists.Get(user, id);
        return Json(_downloads.Enqueue(user, p.Tracks.Where(t => t.Source == "youtube")));
    }

    /// <summary>Queues a YouTube Music album or playlist.</summary>
    /// <param name="id">Album browse id, OLAK id or playlist id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Tasks.</returns>
    [HttpPost("Downloads/Remote/{id}")]
    public async Task<IActionResult> EnqueueRemote([FromRoute] string id, CancellationToken ct)
    {
        EnsureAllowed();
        List<TrackInfo> tracks;
        if (id.StartsWith("MPRE", StringComparison.Ordinal) || id.StartsWith("OLAK", StringComparison.Ordinal))
        {
            tracks = (await _yt.GetAlbumAsync(id, ct).ConfigureAwait(false)).Tracks;
        }
        else
        {
            tracks = (await _yt.GetPlaylistAsync(id, 1000, ct).ConfigureAwait(false)).Tracks;
        }

        return Json(_downloads.Enqueue(CurrentUser, tracks));
    }

    /// <summary>Lists downloads (administrators see everyone's).</summary>
    /// <returns>Tasks.</returns>
    [HttpGet("Downloads")]
    public IActionResult List() => Json(_downloads.List(Scope));

    /// <summary>Cancels a download.</summary>
    /// <param name="id">Task id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Downloads/{id}")]
    public IActionResult Cancel([FromRoute] string id)
        => _downloads.Cancel(id, Scope) ? NoContent() : NotFound();

    /// <summary>Retries a failed download.</summary>
    /// <param name="id">Task id.</param>
    /// <returns>No content.</returns>
    [HttpPost("Downloads/{id}/Retry")]
    public IActionResult Retry([FromRoute] string id)
        => _downloads.Retry(id, Scope) ? NoContent() : NotFound();

    /// <summary>Removes finished downloads from the list.</summary>
    /// <returns>No content.</returns>
    [HttpDelete("Downloads")]
    public IActionResult Clear()
    {
        _downloads.ClearFinished(Scope);
        return NoContent();
    }

    private Guid? Scope => IsAdmin ? null : CurrentUserId;

    private void EnsureAllowed()
    {
        var cfg = Plugin.Instance!.Configuration;
        if (string.IsNullOrWhiteSpace(cfg.DownloadPath))
        {
            throw new InvalidOperationException("Downloads are not configured. An administrator must set a download folder in the Resonance settings.");
        }

        if (!cfg.AllowUserDownloads && !IsAdmin)
        {
            throw new UnauthorizedAccessException("Only administrators can download music.");
        }
    }
}
