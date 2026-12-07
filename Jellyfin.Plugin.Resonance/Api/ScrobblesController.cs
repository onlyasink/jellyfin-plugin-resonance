using System.Text;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Matching;
using Jellyfin.Plugin.Resonance.Models;
using Jellyfin.Plugin.Resonance.Scrobbling;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Body for now playing.</summary>
public sealed class NowPlayingBody
{
    /// <summary>Gets or sets the track.</summary>
    public TrackInfo Track { get; set; } = new();
}

/// <summary>Scrobble settings as the web app sees them.</summary>
public sealed class ScrobbleSettingsBody
{
    /// <summary>Gets or sets a value indicating whether recording is paused.</summary>
    public bool Paused { get; set; }

    /// <summary>Gets or sets a value indicating whether plays in other Jellyfin apps are recorded.</summary>
    public bool RecordJellyfinClients { get; set; } = true;
}

/// <summary>Resonance's own scrobbler: listening history, charts and stats, imports and exports.</summary>
[Authorize]
public sealed class ScrobblesController : ResonanceControllerBase
{
    private const long MaxImport = 1024L * 1024 * 1024;

    private readonly ScrobbleStore _store;
    private readonly LocalLibraryService _local;
    private readonly ILibraryManager _libraryManager;

    /// <summary>Initializes a new instance of the <see cref="ScrobblesController"/> class.</summary>
    /// <param name="store">Scrobble store.</param>
    /// <param name="local">Local library.</param>
    /// <param name="libraryManager">Library manager.</param>
    public ScrobblesController(ScrobbleStore store, LocalLibraryService local, ILibraryManager libraryManager)
    {
        _store = store;
        _local = local;
        _libraryManager = libraryManager;
    }

    /// <summary>Converts a player track to a scrobble.</summary>
    /// <param name="t">Track.</param>
    /// <param name="source">Source label.</param>
    /// <returns>Scrobble.</returns>
    public static Scrobble FromTrack(TrackInfo t, string source) => new()
    {
        Title = t.Title,
        Artists = t.Artists.Select(a => a.Name).ToList(),
        Album = t.Album?.Name,
        Duration = t.Duration,
        ItemId = t.ItemId,
        VideoId = t.VideoId,
        Thumbnail = t.Thumbnail,
        Source = source,
    };

    /// <summary>Resolves an IANA or Windows time zone name, falling back to UTC.</summary>
    /// <param name="tz">Name.</param>
    /// <returns>Zone.</returns>
    public static TimeZoneInfo Zone(string? tz)
        => !string.IsNullOrWhiteSpace(tz) && tz.Length < 64 && TimeZoneInfo.TryFindSystemTimeZoneById(tz, out var z) ? z : TimeZoneInfo.Utc;

    /// <summary>Statistics and charts for a period.</summary>
    /// <param name="range">7d, 30d, 90d, 365d or all.</param>
    /// <param name="tz">The listener's time zone (IANA name).</param>
    /// <returns>Stats.</returns>
    [HttpGet("Scrobbles/Stats")]
    public IActionResult Stats([FromQuery] string? range = "30d", [FromQuery] string? tz = null)
    {
        var stats = _store.Stats(CurrentUserId, range, Zone(tz), 10);
        var user = CurrentUser;
        Enrich(user, "artists", stats.TopArtists);
        Enrich(user, "albums", stats.TopAlbums);
        Enrich(user, "tracks", stats.TopTracks);
        return Json(stats);
    }

    /// <summary>A full top artists, albums or tracks chart.</summary>
    /// <param name="kind">artists, albums or tracks.</param>
    /// <param name="range">Range.</param>
    /// <param name="limit">Limit.</param>
    /// <param name="offset">Offset.</param>
    /// <returns>Entries.</returns>
    [HttpGet("Scrobbles/Top/{kind}")]
    public IActionResult Top([FromRoute] string kind, [FromQuery] string? range = "30d", [FromQuery] int limit = 50, [FromQuery] int offset = 0)
    {
        if (kind is not ("artists" or "albums" or "tracks"))
        {
            return NotFound();
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var list = _store.Top(CurrentUserId, kind, ScrobbleStore.RangeStart(range, now), now + 1, Math.Clamp(limit, 1, 200), offset);
        Enrich(CurrentUser, kind, list);
        return Json(list);
    }

    /// <summary>Recent scrobbles and what is playing now.</summary>
    /// <param name="before">Paging cursor (Unix seconds).</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Scrobbles.</returns>
    [HttpGet("Scrobbles/Recent")]
    public IActionResult Recent([FromQuery] long? before = null, [FromQuery] int limit = 50)
    {
        var uid = CurrentUserId;
        return Json(new
        {
            nowPlaying = before is null ? _store.GetNowPlaying(uid) : null,
            scrobbles = _store.Recent(uid, before, limit),
        });
    }

    /// <summary>How many times the caller has scrobbled a track and its artist.</summary>
    /// <param name="artist">Main artist.</param>
    /// <param name="title">Title.</param>
    /// <returns>Counts.</returns>
    [HttpGet("Scrobbles/Count")]
    public IActionResult Count([FromQuery] string artist, [FromQuery] string title)
    {
        var (track, artistCount) = _store.Counts(CurrentUserId, artist ?? string.Empty, title ?? string.Empty);
        return Json(new { track, artist = artistCount });
    }

    /// <summary>Deletes one scrobble.</summary>
    /// <param name="id">Id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Scrobbles/{id:long}")]
    public IActionResult Delete([FromRoute] long id) => _store.Delete(CurrentUserId, id) ? NoContent() : NotFound();

    /// <summary>Deletes all of the caller's scrobbles.</summary>
    /// <param name="confirm">Must be "delete-all".</param>
    /// <returns>Count deleted.</returns>
    [HttpDelete("Scrobbles")]
    public IActionResult DeleteAll([FromQuery] string? confirm)
        => confirm == "delete-all" ? Json(new { deleted = _store.DeleteAll(CurrentUserId) }) : BadRequest(new { error = "Add ?confirm=delete-all" });

    /// <summary>Sets what the caller is listening to.</summary>
    /// <param name="body">Track.</param>
    /// <returns>No content.</returns>
    [HttpPost("Scrobbles/NowPlaying")]
    public IActionResult SetNowPlaying([FromBody] NowPlayingBody body)
    {
        if (body.Track.Artists.Count > 0 && !string.IsNullOrWhiteSpace(body.Track.Title))
        {
            _store.SetNowPlaying(CurrentUserId, FromTrack(body.Track, "resonance"));
        }

        return NoContent();
    }

    /// <summary>Clears now playing (playback paused or stopped).</summary>
    /// <returns>No content.</returns>
    [HttpDelete("Scrobbles/NowPlaying")]
    public IActionResult ClearNowPlaying()
    {
        _store.ClearNowPlaying(CurrentUserId);
        return NoContent();
    }

    /// <summary>The caller's scrobbling settings, token and ListenBrainz address.</summary>
    /// <returns>Settings.</returns>
    [HttpGet("Scrobbles/Settings")]
    public IActionResult GetSettings()
    {
        var s = _store.GetSettings(CurrentUserId);
        return Json(new { s.Paused, s.RecordJellyfinClients, token = _store.GetToken(CurrentUserId), listenBrainzPath = "Resonance/ListenBrainz" });
    }

    /// <summary>Saves the caller's scrobbling settings.</summary>
    /// <param name="body">Settings.</param>
    /// <returns>No content.</returns>
    [HttpPut("Scrobbles/Settings")]
    public IActionResult SaveSettings([FromBody] ScrobbleSettingsBody body)
    {
        _store.SaveSettings(CurrentUserId, new ScrobbleSettings { Paused = body.Paused, RecordJellyfinClients = body.RecordJellyfinClients });
        return NoContent();
    }

    /// <summary>Replaces the caller's scrobbling token (apps using the old one stop working).</summary>
    /// <returns>The new token.</returns>
    [HttpPost("Scrobbles/Token")]
    public IActionResult RenewToken() => Json(new { token = _store.GetToken(CurrentUserId, renew: true) });

    /// <summary>Imports listening history from an export file (Last.fm CSV, ListenBrainz, Spotify, Resonance).</summary>
    /// <param name="file">File (JSON, JSON Lines, CSV or ZIP).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Counts.</returns>
    [HttpPost("Scrobbles/Import")]
    [RequestSizeLimit(MaxImport)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxImport)]
    public async Task<IActionResult> Import(IFormFile file, CancellationToken ct)
    {
        var uid = CurrentUserId;
        var tmp = Path.Combine(Path.GetTempPath(), "resonance-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var dest = System.IO.File.Create(tmp))
            {
                await file.CopyToAsync(dest, ct).ConfigureAwait(false);
            }

            var total = new AddResult();
            var sources = new Dictionary<string, int>();
            var batch = new List<(Scrobble, int?)>(5000);
            void Flush()
            {
                var r = _store.AddMany(uid, batch);
                total.Added += r.Added;
                total.Duplicates += r.Duplicates;
                total.Invalid += r.Invalid;
                batch.Clear();
            }

            try
            {
                await foreach (var item in HistoryImport.ReadAsync(tmp, ct).ConfigureAwait(false))
                {
                    sources[item.Scrobble.Source] = sources.GetValueOrDefault(item.Scrobble.Source) + 1;
                    batch.Add((item.Scrobble, item.Listened));
                    if (batch.Count >= 5000)
                    {
                        Flush();
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or DecoderFallbackException)
            {
                Flush();
                return BadRequest(new { error = "That file couldn't be read: " + e.Message, total.Added, total.Duplicates });
            }

            Flush();
            if (sources.Count == 0)
            {
                return BadRequest(new { error = "No listens found. Use a Last.fm CSV, a ListenBrainz export or Spotify streaming history." });
            }

            return Json(new
            {
                total.Added,
                total.Duplicates,
                total.Invalid,
                format = sources.OrderByDescending(kv => kv.Value).First().Key.Replace("import:", string.Empty, StringComparison.Ordinal),
            });
        }
        finally
        {
            try
            {
                System.IO.File.Delete(tmp);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Downloads every scrobble as ListenBrainz-style JSON Lines (importable again).</summary>
    /// <returns>File.</returns>
    [HttpGet("Scrobbles/Export")]
    public IActionResult Export()
    {
        var uid = CurrentUserId;
        var name = "resonance-scrobbles-" + DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".jsonl";
        Response.Headers.ContentDisposition = "attachment; filename=\"" + name + "\"";
        return new FileCallbackResult("application/x-ndjson", async (stream, ct) =>
        {
            await using var w = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16);
            foreach (var s in _store.All(uid))
            {
                var additional = new Dictionary<string, object?>
                {
                    ["artist_names"] = s.Artists,
                    ["duration"] = s.Duration,
                    ["youtube_id"] = s.VideoId,
                    ["jellyfin_item_id"] = s.ItemId?.ToString("N"),
                    ["submission_client"] = s.Source,
                };
                var line = JsonSerializer.Serialize(new
                {
                    listened_at = s.PlayedAt,
                    track_metadata = new
                    {
                        artist_name = string.Join(", ", s.Artists),
                        track_name = s.Title,
                        release_name = s.Album,
                        additional_info = additional.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value),
                    },
                });
                await w.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            }
        });
    }

    // ============================================================ artwork

    private void Enrich(User user, string kind, List<TopEntry> list)
    {
        foreach (var e in list)
        {
            try
            {
                switch (kind)
                {
                    case "artists":
                        if (_local.FindArtist(user, e.Name) is { } artist)
                        {
                            e.ItemId = artist.Id;
                            e.Thumbnail = artist.HasImage(MediaBrowser.Model.Entities.ImageType.Primary) ? LocalLibraryService.ImageUrl(artist.Id) : null;
                        }

                        break;
                    case "albums":
                        if (FindAlbum(user, e.Name, e.Artist) is { } album)
                        {
                            e.ItemId = album.Id;
                            e.Thumbnail ??= album.HasImage(MediaBrowser.Model.Entities.ImageType.Primary) ? LocalLibraryService.ImageUrl(album.Id) : null;
                        }
                        else
                        {
                            e.ItemId = null; // the stored id is a track, not the album
                        }

                        break;
                    default:
                        if (e.Thumbnail is null || (e.ItemId is null && e.VideoId is null))
                        {
                            var artists = (e.Artist ?? string.Empty).Split(", ", StringSplitOptions.RemoveEmptyEntries);
                            if (_local.FindLocalMatch(e.Name, artists, null, user) is { Score: >= 80 } m)
                            {
                                var t = LocalLibraryService.ToTrack(m.Item);
                                e.ItemId ??= m.Item.Id;
                                e.Thumbnail ??= t.Thumbnail;
                            }
                        }

                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Artwork is a nicety; a library hiccup shouldn't fail the stats.
            }
        }
    }

    private MusicAlbum? FindAlbum(User user, string name, string? artist)
    {
        var candidates = _libraryManager.GetItemList(new InternalItemsQuery(user)
        {
            IncludeItemTypes = new[] { BaseItemKind.MusicAlbum },
            Name = name,
            Recursive = true,
            Limit = 10,
        }).OfType<MusicAlbum>().ToList();
        if (artist is null)
        {
            return candidates.FirstOrDefault();
        }

        var a = TextMatch.Normalize(artist);
        return candidates.FirstOrDefault(c => c.AlbumArtists.Concat(c.Artists).Any(x => TextMatch.Normalize(x) == a)) ?? (candidates.Count == 1 ? candidates[0] : null);
    }
}

/// <summary>Streams a response body from a callback.</summary>
internal sealed class FileCallbackResult : FileResult
{
    private readonly Func<Stream, CancellationToken, Task> _callback;

    public FileCallbackResult(string contentType, Func<Stream, CancellationToken, Task> callback)
        : base(contentType) => _callback = callback;

    public override async Task ExecuteResultAsync(ActionContext context)
    {
        var res = context.HttpContext.Response;
        res.ContentType = ContentType;
        await _callback(res.Body, context.HttpContext.RequestAborted).ConfigureAwait(false);
    }
}
