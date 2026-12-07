using System.Text.Json;
using Jellyfin.Plugin.Resonance.Scrobbling;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>
/// A ListenBrainz-compatible scrobbling endpoint, so other music players can scrobble into Resonance. Point a
/// player's ListenBrainz URL at <c>https://your-server/Resonance/ListenBrainz</c> and use the token from
/// Resonance's Stats page. Listens are stored on this server only.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("Resonance/ListenBrainz")]
public sealed class ListenBrainzController : ControllerBase
{
    private const int MaxListensPerRequest = 1000;

    private readonly ScrobbleStore _store;
    private readonly IUserManager _users;

    /// <summary>Initializes a new instance of the <see cref="ListenBrainzController"/> class.</summary>
    /// <param name="store">Scrobble store.</param>
    /// <param name="users">User manager.</param>
    public ListenBrainzController(ScrobbleStore store, IUserManager users)
    {
        _store = store;
        _users = users;
    }

    private string? RequestToken()
    {
        var header = Request.Headers.Authorization.ToString();
        if (header.StartsWith("Token ", StringComparison.OrdinalIgnoreCase))
        {
            return header[6..].Trim();
        }

        return Request.Query["token"].FirstOrDefault();
    }

    private static JsonResult Error(int code, string message) => new(new { code, error = message }) { StatusCode = code };

    /// <summary>Checks a token (ListenBrainz <c>GET /1/validate-token</c>).</summary>
    /// <returns>Validity and user name.</returns>
    [HttpGet("1/validate-token")]
    public IActionResult ValidateToken()
    {
        var uid = _store.UserForToken(RequestToken());
        var user = uid is { } id ? _users.GetUserById(id) : null;
        if (user is null)
        {
            return new JsonResult(new { code = 200, message = "Token invalid.", valid = false });
        }

        return new JsonResult(new { code = 200, message = "Token valid.", valid = true, user_name = user.Username });
    }

    /// <summary>Submits listens (ListenBrainz <c>POST /1/submit-listens</c>).</summary>
    /// <param name="body">Submission: listen_type and payload.</param>
    /// <returns>Status.</returns>
    [HttpPost("1/submit-listens")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public IActionResult SubmitListens([FromBody] JsonElement body)
    {
        var uid = _store.UserForToken(RequestToken());
        if (uid is not { } userId || _users.GetUserById(userId) is null)
        {
            return Error(StatusCodes.Status401Unauthorized, "Invalid authorization token.");
        }

        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("listen_type", out var lt) || lt.GetString() is not ("single" or "playing_now" or "import") || lt.GetString() is not { } type
            || !body.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Array)
        {
            return Error(StatusCodes.Status400BadRequest, "Invalid JSON document submitted: needs listen_type and a payload list.");
        }

        var count = payload.GetArrayLength();
        if (count == 0 || count > MaxListensPerRequest || (type != "import" && count != 1))
        {
            return Error(StatusCodes.Status400BadRequest, type == "import" ? "Payload must hold 1 to 1000 listens." : "This listen_type takes exactly one listen.");
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var listens = new List<(Scrobble, int?)>();
        foreach (var el in payload.EnumerateArray())
        {
            var s = HistoryImport.FromListenBrainz(el, now, "listenbrainz");
            if (s is null)
            {
                return Error(StatusCodes.Status400BadRequest, "Each listen needs track_metadata with artist_name and track_name.");
            }

            if (type != "playing_now" && (!el.TryGetProperty("listened_at", out _) || s.PlayedAt <= 0 || s.PlayedAt > now + 600))
            {
                return Error(StatusCodes.Status400BadRequest, "Each listen needs a valid listened_at.");
            }

            s.Source = "listenbrainz:" + Client(el);
            listens.Add((s, null));
        }

        if (type == "playing_now")
        {
            _store.SetNowPlaying(userId, listens[0].Item1);
        }
        else if (!_store.GetSettings(userId).Paused)
        {
            _store.AddMany(userId, listens, type == "single" ? Math.Max(60, (listens[0].Item1.Duration ?? 0) / 2) : 30);
            if (type == "single")
            {
                _store.ClearNowPlaying(userId, listens[0].Item1.Title);
            }
        }

        return new JsonResult(new { status = "ok" });
    }

    private static string Client(JsonElement listen)
    {
        if (listen.TryGetProperty("track_metadata", out var tm) && tm.TryGetProperty("additional_info", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "submission_client", "media_player", "music_service_name" })
            {
                if (info.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 64 } s)
                {
                    return s;
                }
            }
        }

        return "client";
    }
}
