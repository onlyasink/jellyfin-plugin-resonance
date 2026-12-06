using System.Text;
using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Discovery;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Playlists;
using Jellyfin.Plugin.Resonance.Streaming;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Body for creating a playlist.</summary>
public sealed class CreatePlaylistBody
{
    /// <summary>Gets or sets the name.</summary>
    public string Name { get; set; } = "New playlist";

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }

    /// <summary>Gets or sets a value indicating whether the playlist is visible to everyone on the server.</summary>
    public bool Public { get; set; }

    /// <summary>Gets or sets the initial tracks.</summary>
    public List<TrackInfo> Tracks { get; set; } = new();

    /// <summary>Gets or sets a remote (YouTube Music) playlist / album / mix to copy instead of <see cref="Tracks"/>.</summary>
    public string? FromRemote { get; set; }

    /// <summary>Gets or sets a generated mix id to copy instead of <see cref="Tracks"/>.</summary>
    public string? FromMix { get; set; }
}

/// <summary>Body for updating a playlist.</summary>
public sealed class UpdatePlaylistBody
{
    /// <summary>Gets or sets the name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets the description.</summary>
    public string? Description { get; set; }
}

/// <summary>Body for removing entries.</summary>
public sealed class RemoveEntriesBody
{
    /// <summary>Gets or sets item ids to remove.</summary>
    public List<Guid> ItemIds { get; set; } = new();
}

/// <summary>Body for moving an entry.</summary>
public sealed class MoveEntryBody
{
    /// <summary>Gets or sets the item id.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets the new index.</summary>
    public int Index { get; set; }
}

/// <summary>Body for sharing.</summary>
public sealed class ShareBody
{
    /// <summary>Gets or sets whether everyone on the server can see it.</summary>
    public bool? Public { get; set; }

    /// <summary>Gets or sets the explicit shares (replaces existing shares when set).</summary>
    public List<ShareInfo>? Shares { get; set; }
}

/// <summary>Body naming a song's artwork.</summary>
public sealed class ArtworkBody
{
    /// <summary>Gets or sets the artwork URL, as the app received it in a track's thumbnail.</summary>
    public string Url { get; set; } = string.Empty;
}

/// <summary>Body for duplicating.</summary>
public sealed class DuplicateBody
{
    /// <summary>Gets or sets the new name.</summary>
    public string? Name { get; set; }
}

/// <summary>Playlist management, mixing, blends and export.</summary>
[Authorize]
public sealed class PlaylistsController : ResonanceControllerBase
{
    private const int MaxImageBytes = 10 * 1024 * 1024;

    private readonly PlaylistService _playlists;
    private readonly StreamingLibraryService _streaming;
    private readonly RecommendationService _recs;
    private readonly YtMusicClient _yt;
    private readonly UserDataStore _store;
    private readonly StreamUrlSigner _signer;

    /// <summary>Initializes a new instance of the <see cref="PlaylistsController"/> class.</summary>
    /// <param name="playlists">Playlists.</param>
    /// <param name="streaming">Streaming library.</param>
    /// <param name="recs">Recommendations.</param>
    /// <param name="yt">YT Music.</param>
    /// <param name="store">Store.</param>
    /// <param name="signer">Signer.</param>
    public PlaylistsController(PlaylistService playlists, StreamingLibraryService streaming, RecommendationService recs, YtMusicClient yt, UserDataStore store, StreamUrlSigner signer)
    {
        _playlists = playlists;
        _streaming = streaming;
        _recs = recs;
        _yt = yt;
        _store = store;
        _signer = signer;
    }

    /// <summary>Playlists visible to the user.</summary>
    /// <returns>Playlists.</returns>
    [HttpGet("Playlists")]
    public IActionResult List() => Json(_playlists.List(CurrentUser));

    /// <summary>A playlist with its tracks.</summary>
    /// <param name="id">Playlist id.</param>
    /// <returns>Playlist.</returns>
    [HttpGet("Playlists/{id:guid}")]
    public IActionResult Get([FromRoute] Guid id)
    {
        var user = CurrentUser;
        var p = _playlists.Get(user, id);
        _streaming.Annotate(user, p.Tracks);
        return Json(p);
    }

    /// <summary>Creates a playlist.</summary>
    /// <param name="body">Body.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The new playlist.</returns>
    [HttpPost("Playlists")]
    public async Task<IActionResult> Create([FromBody] CreatePlaylistBody body, CancellationToken ct)
    {
        var user = CurrentUser;
        var tracks = body.Tracks;
        var name = body.Name;
        var description = body.Description;
        if (!string.IsNullOrEmpty(body.FromMix))
        {
            var mix = await _recs.GetMixAsync(user, body.FromMix, ct).ConfigureAwait(false);
            tracks = mix.Tracks;
            name = string.IsNullOrWhiteSpace(name) || name == "New playlist" ? mix.Title : name;
            description ??= mix.Description;
        }
        else if (!string.IsNullOrEmpty(body.FromRemote))
        {
            var remote = await LoadRemoteAsync(body.FromRemote, ct).ConfigureAwait(false);
            tracks = remote.Tracks;
            name = string.IsNullOrWhiteSpace(name) || name == "New playlist" ? remote.Title : name;
            description ??= remote.Description;
        }

        var id = await _playlists.CreateAsync(user, string.IsNullOrWhiteSpace(name) ? "New playlist" : name.Trim(), tracks, body.Public, description, ct).ConfigureAwait(false);
        var p = _playlists.Get(user, id);
        _streaming.Annotate(user, p.Tracks);
        return Json(p);
    }

    /// <summary>Adds tracks to a playlist.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="body">Tracks (Force = allow duplicates).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Number added.</returns>
    [HttpPost("Playlists/{id:guid}/Tracks")]
    public async Task<IActionResult> Add([FromRoute] Guid id, [FromBody] TracksBody body, CancellationToken ct)
    {
        var added = await _playlists.AddAsync(CurrentUser, id, body.Tracks, !body.Force, ct).ConfigureAwait(false);
        return Json(new { added });
    }

    /// <summary>Removes entries from a playlist.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="body">Item ids.</param>
    /// <returns>No content.</returns>
    [HttpPost("Playlists/{id:guid}/Remove")]
    public async Task<IActionResult> Remove([FromRoute] Guid id, [FromBody] RemoveEntriesBody body)
    {
        await _playlists.RemoveAsync(CurrentUser, id, body.ItemIds).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Moves an entry.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="body">Body.</param>
    /// <returns>No content.</returns>
    [HttpPost("Playlists/{id:guid}/Move")]
    public async Task<IActionResult> Move([FromRoute] Guid id, [FromBody] MoveEntryBody body)
    {
        await _playlists.MoveAsync(CurrentUser, id, body.ItemId, body.Index).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Renames / re-describes a playlist.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="body">Body.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>No content.</returns>
    [HttpPost("Playlists/{id:guid}")]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdatePlaylistBody body, CancellationToken ct)
    {
        await _playlists.UpdateAsync(CurrentUser, id, body.Name, body.Description, ct).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Sets the playlist's cover. The body is the picture itself (JPEG, PNG or WebP, up to 10 MB).</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated playlist summary.</returns>
    [HttpPost("Playlists/{id:guid}/Image")]
    [RequestSizeLimit(MaxImageBytes + 1024)]
    public async Task<IActionResult> SetImage([FromRoute] Guid id, CancellationToken ct)
    {
        var type = (Request.ContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (type is not ("image/jpeg" or "image/png" or "image/webp"))
        {
            return BadRequest(new { error = "Choose a JPEG, PNG or WebP picture" });
        }

        using var data = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await Request.Body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (data.Length + read > MaxImageBytes)
            {
                return BadRequest(new { error = "That picture is too large (10 MB at most)" });
            }

            data.Write(buffer, 0, read);
        }

        if (data.Length == 0)
        {
            return BadRequest(new { error = "No picture was sent" });
        }

        data.Position = 0;
        await _playlists.SetImageAsync(CurrentUser, id, data, type, ct).ConfigureAwait(false);
        return Ok(_playlists.List(CurrentUser).FirstOrDefault(p => p.Id == id.ToString("N")));
    }

    /// <summary>Sets the playlist's cover to one of its songs' artwork.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="body">Body with the artwork URL.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>No content.</returns>
    [HttpPost("Playlists/{id:guid}/Image/FromArtwork")]
    public async Task<IActionResult> SetImageFromArtwork([FromRoute] Guid id, [FromBody] ArtworkBody body, CancellationToken ct)
    {
        await _playlists.SetImageFromArtworkAsync(CurrentUser, id, body.Url, ct).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Removes the playlist's chosen cover (it goes back to a collage of its songs).</summary>
    /// <param name="id">Playlist id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Playlists/{id:guid}/Image")]
    public async Task<IActionResult> RemoveImage([FromRoute] Guid id)
    {
        await _playlists.RemoveImageAsync(CurrentUser, id).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Deletes a playlist (owner only).</summary>
    /// <param name="id">Playlist id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Playlists/{id:guid}")]
    public IActionResult Delete([FromRoute] Guid id)
    {
        _playlists.Delete(CurrentUser, id);
        return NoContent();
    }

    /// <summary>Shares a playlist with other users on this server.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="body">Body.</param>
    /// <returns>Playlist.</returns>
    [HttpPost("Playlists/{id:guid}/Share")]
    public async Task<IActionResult> Share([FromRoute] Guid id, [FromBody] ShareBody body)
    {
        var user = CurrentUser;
        await _playlists.ShareAsync(user, id, body.Public, body.Shares).ConfigureAwait(false);
        return Json(_playlists.Get(user, id));
    }

    /// <summary>Copies a playlist into a new one owned by the caller.</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="body">Body.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>New playlist id.</returns>
    [HttpPost("Playlists/{id:guid}/Duplicate")]
    public async Task<IActionResult> Duplicate([FromRoute] Guid id, [FromBody] DuplicateBody? body, CancellationToken ct)
    {
        var newId = await _playlists.DuplicateAsync(CurrentUser, id, body?.Name, ct).ConfigureAwait(false);
        return Json(new { id = newId.ToString("N") });
    }

    /// <summary>Mixes several playlists into a new one (or previews the mix).</summary>
    /// <param name="req">Mix request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Tracks and playlist id.</returns>
    [HttpPost("Playlists/Mix")]
    public async Task<IActionResult> Mix([FromBody] MixRequest req, CancellationToken ct)
    {
        var user = CurrentUser;
        var (tracks, id) = await _playlists.MixAsync(user, req, rid => LoadRemoteAsync(rid, ct), ct).ConfigureAwait(false);
        _streaming.Annotate(user, tracks);
        return Json(new { playlistId = id?.ToString("N"), tracks });
    }

    /// <summary>Creates a "Blend" playlist from the tastes of several users on this server.</summary>
    /// <param name="req">Request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Playlist id and tracks.</returns>
    [HttpPost("Playlists/Blend")]
    public async Task<IActionResult> Blend([FromBody] BlendRequest req, CancellationToken ct)
    {
        var user = CurrentUser;
        var (id, tracks) = await _playlists.BlendAsync(user, req, _store, ct).ConfigureAwait(false);
        _streaming.Annotate(user, tracks);
        return Json(new { playlistId = id.ToString("N"), tracks });
    }

    /// <summary>Exports a playlist (m3u, csv, json or txt).</summary>
    /// <param name="id">Playlist id.</param>
    /// <param name="format">Format.</param>
    /// <returns>File.</returns>
    [HttpGet("Playlists/{id:guid}/Export")]
    public IActionResult Export([FromRoute] Guid id, [FromQuery] string format = "m3u")
    {
        var (fileName, mime, content) = _playlists.Export(CurrentUser, id, format, _signer.BaseUrl());
        return File(Encoding.UTF8.GetBytes(content), mime, fileName);
    }

    private async Task<PlaylistInfo> LoadRemoteAsync(string id, CancellationToken ct)
    {
        if (id.StartsWith("MPRE", StringComparison.Ordinal) || id.StartsWith("OLAK", StringComparison.Ordinal))
        {
            var album = await _yt.GetAlbumAsync(id, ct).ConfigureAwait(false);
            return new PlaylistInfo
            {
                Id = id,
                Source = "youtube",
                Title = album.Title,
                Description = album.Description,
                Thumbnail = album.Thumbnail,
                Author = string.Join(", ", album.Artists.Select(a => a.Name)),
                Tracks = album.Tracks,
            };
        }

        if (Guid.TryParse(id, out var g))
        {
            return _playlists.Get(CurrentUser, g);
        }

        if (id.StartsWith("mix:", StringComparison.Ordinal))
        {
            return await _recs.GetMixAsync(CurrentUser, id[4..], ct).ConfigureAwait(false);
        }

        return await _yt.GetPlaylistAsync(id, 1000, ct).ConfigureAwait(false);
    }
}
