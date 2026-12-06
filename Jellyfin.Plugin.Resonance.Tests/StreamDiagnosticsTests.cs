using Jellyfin.Plugin.Resonance.Streaming;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

public class StreamDiagnosticsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("ERROR: [youtube] abcdefghijk: Sign in to confirm you’re not a bot. Use --cookies-from-browser or --cookies for the authentication.", "Cookies problem")]
    [InlineData("ERROR: [youtube] abcdefghijk: Sign in to confirm your age. This video may be inappropriate for some users.", "age-restricted")]
    [InlineData("WARNING: [youtube] The provided YouTube account cookies are no longer valid. They have likely been rotated in the browser as a security measure.", "expired or been rotated")]
    [InlineData("ERROR: [youtube] abcdefghijk: Video unavailable. This video is no longer available because the YouTube account associated with this video has been terminated.", "Not cookies")]
    [InlineData("ERROR: [youtube] abcdefghijk: The uploader has not made this video available in your country", "country")]
    [InlineData("ERROR: [youtube] abcdefghijk: Requested format is not available. Use --list-formats for a list of available formats", "update yt-dlp")]
    [InlineData("WARNING: [youtube] abcdefghijk: n challenge solving failed: Some formats may be missing.", "update yt-dlp")]
    [InlineData("YouTube answered HTTP 403 Forbidden at byte 0, after fetching a fresh stream URL", "403")]
    [InlineData("ERROR: [youtube] abcdefghijk: Private video. Sign in if you've been granted access to this video", "private")]
    public void Classify_RecognisesCommonErrors(string error, string expected)
    {
        Assert.Contains(expected, StreamDiagnostics.Classify(error, cookiesUsed: false), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Classify_BotCheckWithCookies_SaysTheyExpired()
    {
        var hint = StreamDiagnostics.Classify("ERROR: [youtube] x: Sign in to confirm you're not a bot.", cookiesUsed: true);
        Assert.Contains("expired", hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Classify_Unknown_IsEmpty()
    {
        Assert.Equal(string.Empty, StreamDiagnostics.Classify("something odd happened", cookiesUsed: false));
    }

    [Fact]
    public void Summarize_PrefersErrorsAndWarnings()
    {
        var stderr = "[youtube] Extracting URL\n[youtube] abc: Downloading webpage\nWARNING: [youtube] cookies rotated\nERROR: [youtube] abc: Sign in to confirm you're not a bot\n";
        Assert.Equal("ERROR: [youtube] abc: Sign in to confirm you're not a bot | WARNING: [youtube] cookies rotated", StreamDiagnostics.Summarize(stderr));
    }

    [Fact]
    public void Summarize_FallsBackToLastLines()
    {
        Assert.Equal("b | c", StreamDiagnostics.Summarize("b\nc\n"));
    }

    private static string Cookie(string domain, string name, long expires)
        => string.Join('\t', domain, "TRUE", "/", "TRUE", expires.ToString(System.Globalization.CultureInfo.InvariantCulture), name, "value");

    [Fact]
    public void InspectCookies_SignedIn_IsOk()
    {
        var exp = Now.AddDays(300).ToUnixTimeSeconds();
        var (level, text) = StreamDiagnostics.InspectCookieLines(
            new[] { "# Netscape HTTP Cookie File", Cookie(".youtube.com", "VISITOR_INFO1_LIVE", exp), "#HttpOnly_" + Cookie(".youtube.com", "__Secure-3PSID", exp) },
            Now);
        Assert.Equal("ok", level);
        Assert.Contains("signed in", text, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectCookies_ExpiredSignIn_IsError()
    {
        var (level, text) = StreamDiagnostics.InspectCookieLines(new[] { Cookie(".youtube.com", "SAPISID", Now.AddDays(-1).ToUnixTimeSeconds()) }, Now);
        Assert.Equal("error", level);
        Assert.Contains("expired", text, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectCookies_NotSignedIn_Warns()
    {
        var (level, _) = StreamDiagnostics.InspectCookieLines(new[] { Cookie(".youtube.com", "YSC", 0) }, Now);
        Assert.Equal("warn", level);
    }

    [Fact]
    public void InspectCookies_OtherSiteOnly_IsError()
    {
        var (level, text) = StreamDiagnostics.InspectCookieLines(new[] { Cookie(".google.com", "SID", 0) }, Now);
        Assert.Equal("error", level);
        Assert.Contains("no youtube.com cookies", text, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectCookies_JsonExport_IsRejected()
    {
        var (level, text) = StreamDiagnostics.InspectCookieLines(new[] { "[{\"domain\": \".youtube.com\"}]" }, Now);
        Assert.Equal("error", level);
        Assert.Contains("Netscape", text, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectCookies_MissingFile_IsError()
    {
        var (level, _) = StreamDiagnostics.InspectCookies("/nonexistent/cookies.txt", Now);
        Assert.Equal("error", level);
    }
}
