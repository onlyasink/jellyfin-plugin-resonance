using System.Globalization;

namespace Jellyfin.Plugin.Resonance.Streaming;

/// <summary>A song that could not be streamed, kept for the settings page.</summary>
public sealed class StreamFailure
{
    /// <summary>Gets or sets when it failed.</summary>
    public DateTimeOffset Time { get; set; }

    /// <summary>Gets or sets the YouTube video id.</summary>
    public string VideoId { get; set; } = string.Empty;

    /// <summary>Gets or sets what failed: "resolve" (yt-dlp) or "stream" (YouTube refused the audio).</summary>
    public string Stage { get; set; } = string.Empty;

    /// <summary>Gets or sets the error yt-dlp or YouTube gave.</summary>
    public string Error { get; set; } = string.Empty;

    /// <summary>Gets or sets the likely cause, in plain words.</summary>
    public string Hint { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a cookies file was passed to yt-dlp.</summary>
    public bool CookiesUsed { get; set; }
}

/// <summary>Turns yt-dlp errors and cookies files into something an admin can act on.</summary>
public static class StreamDiagnostics
{
    private static readonly string[] AuthCookieNames =
    {
        "SID", "SAPISID", "__Secure-1PSID", "__Secure-3PSID", "__Secure-1PAPISID", "__Secure-3PAPISID", "LOGIN_INFO",
    };

    /// <summary>Picks the useful lines out of yt-dlp's stderr: its errors, then its last warnings.</summary>
    /// <param name="stderr">yt-dlp's stderr.</param>
    /// <returns>A one-line summary.</returns>
    public static string Summarize(string? stderr)
    {
        var lines = (stderr ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var errors = lines.Where(l => l.StartsWith("ERROR:", StringComparison.Ordinal)).ToList();
        var warnings = lines.Where(l => l.StartsWith("WARNING:", StringComparison.Ordinal)).TakeLast(3).ToList();
        var picked = errors.Count > 0 || warnings.Count > 0 ? errors.Concat(warnings) : lines.TakeLast(4);
        var summary = string.Join(" | ", picked);
        return summary.Length > 1500 ? summary[..1500] + "…" : summary;
    }

    /// <summary>Explains the likely cause of a yt-dlp or YouTube error, and whether cookies would help.</summary>
    /// <param name="error">The error text.</param>
    /// <param name="cookiesUsed">Whether a cookies file was in use.</param>
    /// <returns>A hint, or an empty string when the error is not recognised.</returns>
    public static string Classify(string? error, bool cookiesUsed)
    {
        var e = (error ?? string.Empty).ToLowerInvariant().Replace('’', '\'');

        if (e.Contains("cookies are no longer valid", StringComparison.Ordinal)
            || (e.Contains("cookies", StringComparison.Ordinal) && e.Contains("rotated", StringComparison.Ordinal)))
        {
            return "Cookies problem: YouTube says the cookies have expired or been rotated. Export a fresh cookies.txt.";
        }

        if (e.Contains("not a bot", StringComparison.Ordinal))
        {
            return cookiesUsed
                ? "Cookies problem: YouTube is treating the server as a bot even with the cookies file, so they have most likely expired. Export a fresh cookies.txt."
                : "Cookies problem: YouTube is treating the server as a bot. Add a cookies.txt from a signed-in YouTube account.";
        }

        if (e.Contains("confirm your age", StringComparison.Ordinal)
            || e.Contains("age-restricted", StringComparison.Ordinal)
            || e.Contains("inappropriate for some users", StringComparison.Ordinal))
        {
            return cookiesUsed
                ? "Cookies problem: the song is age-restricted and the cookies did not get past it. They need to be from a signed-in, age-verified account, and not expired."
                : "Cookies problem: the song is age-restricted. Add a cookies.txt from a signed-in, age-verified account.";
        }

        if (e.Contains("members-only", StringComparison.Ordinal) || e.Contains("join this channel", StringComparison.Ordinal))
        {
            return "Members-only video. Only cookies from an account that is a member of the channel would work.";
        }

        if (e.Contains("private video", StringComparison.Ordinal))
        {
            return "Not cookies: the video is private.";
        }

        if (e.Contains("country", StringComparison.Ordinal) || e.Contains("geo restrict", StringComparison.Ordinal) || e.Contains("geo-restrict", StringComparison.Ordinal))
        {
            return "Not cookies: the song is blocked in the server's country.";
        }

        if (e.Contains("po token", StringComparison.Ordinal) || e.Contains("po_token", StringComparison.Ordinal))
        {
            return "YouTube wants a PO token for this request. Update yt-dlp first; cookies can help but may not be enough on their own.";
        }

        if (e.Contains("requested format is not available", StringComparison.Ordinal)
            || e.Contains("only images are available", StringComparison.Ordinal)
            || e.Contains("nsig", StringComparison.Ordinal)
            || e.Contains("n challenge", StringComparison.Ordinal)
            || e.Contains("signature", StringComparison.Ordinal)
            || e.Contains("javascript runtime", StringComparison.Ordinal)
            || e.Contains("js runtime", StringComparison.Ordinal))
        {
            return "Probably not cookies: yt-dlp could not decode YouTube's stream. Click \"Install / update yt-dlp\" and check that a JavaScript runtime is listed above.";
        }

        if (e.Contains("429", StringComparison.Ordinal) || e.Contains("too many requests", StringComparison.Ordinal))
        {
            return "YouTube is rate-limiting the server. It usually clears up on its own; cookies from a signed-in account can help.";
        }

        if (e.Contains("403", StringComparison.Ordinal) || e.Contains("forbidden", StringComparison.Ordinal))
        {
            return cookiesUsed
                ? "YouTube refused the audio (403). Update yt-dlp first; if that doesn't help, export fresh cookies."
                : "YouTube refused the audio (403). Update yt-dlp first; if that doesn't help, try adding a cookies.txt.";
        }

        if (e.Contains("video unavailable", StringComparison.Ordinal)
            || e.Contains("no longer available", StringComparison.Ordinal)
            || e.Contains("has been removed", StringComparison.Ordinal)
            || e.Contains("copyright", StringComparison.Ordinal)
            || e.Contains("terminated", StringComparison.Ordinal)
            || e.Contains("not available", StringComparison.Ordinal))
        {
            return "Not cookies: YouTube says the video is unavailable or removed. Try another version of the song.";
        }

        if (e.Contains("timed out", StringComparison.Ordinal) || e.Contains("timeout", StringComparison.Ordinal))
        {
            return "yt-dlp or YouTube took too long to answer. Check the server's network connection.";
        }

        return string.Empty;
    }

    /// <summary>Describes a Netscape cookies.txt for the settings page.</summary>
    /// <param name="path">The configured path (may be empty).</param>
    /// <param name="now">The current time.</param>
    /// <returns>A level ("ok", "warn", "error" or "none") and a description.</returns>
    public static (string Level, string Text) InspectCookies(string? path, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ("none", "not set");
        }

        if (!File.Exists(path))
        {
            return ("error", "file not found at " + path + ", so yt-dlp is running without cookies");
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ("error", "can't read the file: " + ex.Message);
        }

        return InspectCookieLines(lines, now);
    }

    /// <summary>Describes the contents of a Netscape cookies.txt.</summary>
    /// <param name="lines">The file's lines.</param>
    /// <param name="now">The current time.</param>
    /// <returns>A level and a description.</returns>
    public static (string Level, string Text) InspectCookieLines(IEnumerable<string> lines, DateTimeOffset now)
    {
        var youtube = new List<(string Name, long Expires)>();
        var any = 0;
        foreach (var raw in lines)
        {
            var line = raw.StartsWith("#HttpOnly_", StringComparison.Ordinal) ? raw["#HttpOnly_".Length..] : raw;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var f = line.Split('\t');
            if (f.Length < 7)
            {
                continue;
            }

            any++;
            var domain = f[0].TrimStart('.');
            if (domain.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
                || domain.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase))
            {
                long.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var exp);
                youtube.Add((f[5], exp));
            }
        }

        if (any == 0)
        {
            return ("error", "not a Netscape cookies.txt (no cookie lines found). Export it with a \"cookies.txt\" browser extension or yt-dlp --cookies-from-browser.");
        }

        if (youtube.Count == 0)
        {
            return ("error", "has no youtube.com cookies. Export the cookies while on music.youtube.com.");
        }

        var auth = youtube.Where(c => AuthCookieNames.Contains(c.Name, StringComparer.Ordinal)).ToList();
        if (auth.Count == 0)
        {
            return ("warn", youtube.Count + " youtube.com cookies, but none from a signed-in account. Sign in to YouTube before exporting.");
        }

        var nowSecs = now.ToUnixTimeSeconds();
        var expired = auth.Where(c => c.Expires > 0 && c.Expires < nowSecs).Select(c => c.Name).ToList();
        if (expired.Count > 0)
        {
            return ("error", "sign-in cookies have expired (" + string.Join(", ", expired) + "). Export a fresh cookies.txt.");
        }

        var soonest = auth.Where(c => c.Expires > 0).Select(c => c.Expires).DefaultIfEmpty(0).Min();
        var until = soonest > 0
            ? ", sign-in valid until " + DateTimeOffset.FromUnixTimeSeconds(soonest).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.Empty;
        return ("ok", youtube.Count + " youtube.com cookies, signed in" + until
            + ". YouTube can still rotate them early if the same session stays open in a browser, so export them from a private window and then close it.");
    }
}
