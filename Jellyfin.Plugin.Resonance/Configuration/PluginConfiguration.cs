using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Resonance.Configuration;

/// <summary>How radio stations and generated mixes source their tracks.</summary>
public enum RadioSourceMode
{
    /// <summary>Prefer tracks already in the Jellyfin library, fill the rest from YouTube Music.</summary>
    Hybrid = 0,

    /// <summary>Only use tracks that exist in the local Jellyfin library.</summary>
    LocalOnly = 1,

    /// <summary>Use YouTube Music for everything (local copies still preferred when matched).</summary>
    StreamingFirst = 2,
}

/// <summary>Audio format used when downloading tracks into the music library.</summary>
public enum DownloadFormat
{
    /// <summary>Keep the original stream (opus in webm/ogg or AAC in m4a) without re-encoding.</summary>
    Original = 0,

    /// <summary>AAC in an m4a container (remux when possible).</summary>
    M4a = 1,

    /// <summary>Opus in an ogg container.</summary>
    Opus = 2,

    /// <summary>MP3 (re-encoded).</summary>
    Mp3 = 3,

    /// <summary>FLAC (lossless container of a lossy source; large, for compatibility only).</summary>
    Flac = 4,
}

/// <summary>Plugin configuration.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    // ---------------- Streaming ----------------

    /// <summary>Gets or sets the path of the yt-dlp executable. Empty = auto-detect / auto-install.</summary>
    public string YtDlpPath { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the plugin may download yt-dlp automatically if it can't be found.</summary>
    public bool AutoInstallYtDlp { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether yt-dlp is updated by the scheduled task.</summary>
    public bool AutoUpdateYtDlp { get; set; } = true;

    /// <summary>Gets or sets an optional JavaScript runtime spec passed to yt-dlp --js-runtimes (e.g. "deno", "node:/usr/bin/node"). Empty = auto-detect.</summary>
    public string YtDlpJsRuntime { get; set; } = string.Empty;

    /// <summary>Gets or sets an optional Netscape cookies.txt used by yt-dlp (helps with age-restricted tracks).</summary>
    public string YtDlpCookiesPath { get; set; } = string.Empty;

    /// <summary>Gets or sets extra arguments appended to every yt-dlp invocation.</summary>
    public string YtDlpExtraArgs { get; set; } = string.Empty;

    /// <summary>Gets or sets the preferred stream format selector used for playback.</summary>
    public string StreamFormat { get; set; } = "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/bestaudio";

    /// <summary>Gets or sets how long resolved stream URLs are cached, in minutes.</summary>
    public int StreamUrlCacheMinutes { get; set; } = 180;

    /// <summary>
    /// Gets or sets the base URL that clients use to reach this server (e.g. https://jellyfin.home.lan).
    /// Used in channel media sources when the request URL can't be determined. Empty = auto.
    /// </summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the secret used to sign anonymous stream URLs. Generated automatically.</summary>
    public string StreamSigningKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the YouTube Music content language (hl).</summary>
    public string Language { get; set; } = "en";

    /// <summary>Gets or sets the YouTube Music content region (gl).</summary>
    public string Region { get; set; } = "US";

    // ---------------- Downloads ----------------

    /// <summary>Gets or sets the folder downloaded music is written to. Should be inside a Jellyfin music library.</summary>
    public string DownloadPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the download audio format.</summary>
    public DownloadFormat DownloadFormat { get; set; } = DownloadFormat.Original;

    /// <summary>Gets or sets the MP3 bitrate (kbps) when <see cref="DownloadFormat"/> is MP3.</summary>
    public int Mp3Bitrate { get; set; } = 320;

    /// <summary>Gets or sets the number of concurrent downloads.</summary>
    public int MaxConcurrentDownloads { get; set; } = 2;

    /// <summary>Gets or sets a value indicating whether non-admin users may download into the library.</summary>
    public bool AllowUserDownloads { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether downloaded tracks replace their streaming versions in playlists.</summary>
    public bool ReplaceStreamsWithDownloads { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether synced lyrics (.lrc) are written next to downloads when available.</summary>
    public bool DownloadLyrics { get; set; } = true;

    /// <summary>Gets or sets the folder/file naming template. Tokens: {albumartist} {artist} {album} {track} {title} {year}.</summary>
    public string FileNameTemplate { get; set; } = "{albumartist}/{album}/{track} - {title}";

    // ---------------- Discovery / Radio ----------------

    /// <summary>Gets or sets the radio sourcing mode.</summary>
    public RadioSourceMode RadioMode { get; set; } = RadioSourceMode.Hybrid;

    /// <summary>Gets or sets the number of daily mixes generated per user.</summary>
    public int DailyMixCount { get; set; } = 6;

    /// <summary>Gets or sets the number of tracks in generated mixes.</summary>
    public int MixLength { get; set; } = 50;

    /// <summary>Gets or sets a value indicating whether YouTube Music's public home feed/charts appear on the home page.</summary>
    public bool ShowYouTubeMusicHome { get; set; } = true;

    // ---------------- Import ----------------

    /// <summary>Gets or sets an optional Spotify Web API client id (improves Spotify imports: full playlists, ISRC).</summary>
    public string SpotifyClientId { get; set; } = string.Empty;

    /// <summary>Gets or sets an optional Spotify Web API client secret.</summary>
    public string SpotifyClientSecret { get; set; } = string.Empty;

    /// <summary>Gets or sets the minimum score (0-100) for an automatic match during imports.</summary>
    public int ImportMatchThreshold { get; set; } = 62;

    /// <summary>Gets or sets a value indicating whether local library tracks are preferred during imports.</summary>
    public bool ImportPreferLocal { get; set; } = true;
}
