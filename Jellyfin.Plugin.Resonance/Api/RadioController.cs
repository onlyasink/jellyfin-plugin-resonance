using Jellyfin.Plugin.Resonance.Discovery;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Body for continuing a station.</summary>
public sealed class RadioNextBody
{
    /// <summary>Gets or sets recently played tracks (used to steer the station).</summary>
    public List<TrackInfo>? Recent { get; set; }
}

/// <summary>Radio stations seeded from a track, artist, album, playlist, genre or your likes.</summary>
[Authorize]
public sealed class RadioController : ResonanceControllerBase
{
    private readonly RadioService _radio;
    private readonly StreamingLibraryService _streaming;

    /// <summary>Initializes a new instance of the <see cref="RadioController"/> class.</summary>
    /// <param name="radio">Radio.</param>
    /// <param name="streaming">Streaming library.</param>
    public RadioController(RadioService radio, StreamingLibraryService streaming)
    {
        _radio = radio;
        _streaming = streaming;
    }

    /// <summary>Starts a station.</summary>
    /// <param name="seed">Seed.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Station with its first batch of tracks.</returns>
    [HttpPost("Radio")]
    public async Task<IActionResult> Start([FromBody] RadioSeed seed, CancellationToken ct)
    {
        var user = CurrentUser;
        var station = await _radio.StartAsync(user, seed, ct).ConfigureAwait(false);
        _streaming.Annotate(user, station.Tracks);
        return Json(station);
    }

    /// <summary>Gets more tracks for a station.</summary>
    /// <param name="id">Station id.</param>
    /// <param name="body">Body.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Tracks.</returns>
    [HttpPost("Radio/{id}/Next")]
    public async Task<IActionResult> Next([FromRoute] string id, [FromBody] RadioNextBody? body, CancellationToken ct)
    {
        var user = CurrentUser;
        var tracks = await _radio.NextAsync(user, id, body?.Recent, ct).ConfigureAwait(false);
        _streaming.Annotate(user, tracks);
        return Json(tracks);
    }
}
