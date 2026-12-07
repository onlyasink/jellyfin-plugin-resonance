namespace Jellyfin.Plugin.Resonance.Scrobbling;

/// <summary>One recorded listen.</summary>
public sealed class Scrobble
{
    /// <summary>Gets or sets the row id.</summary>
    public long Id { get; set; }

    /// <summary>Gets or sets when the listen started, in Unix seconds.</summary>
    public long PlayedAt { get; set; }

    /// <summary>Gets or sets the track title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the credited artists, first is the main artist.</summary>
    public List<string> Artists { get; set; } = new();

    /// <summary>Gets or sets the album name.</summary>
    public string? Album { get; set; }

    /// <summary>Gets or sets the track length in seconds.</summary>
    public int? Duration { get; set; }

    /// <summary>Gets or sets the Jellyfin item id, when the track is in the library.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets the YouTube Music video id, when known.</summary>
    public string? VideoId { get; set; }

    /// <summary>Gets or sets the artwork URL.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets where the listen came from ("resonance", "jellyfin:Finamp", "listenbrainz:…", "import:lastfm").</summary>
    public string Source { get; set; } = "resonance";
}

/// <summary>What a user is listening to right now.</summary>
public sealed class NowPlaying
{
    /// <summary>Gets or sets the track.</summary>
    public Scrobble Track { get; set; } = new();

    /// <summary>Gets or sets when it started, in Unix seconds.</summary>
    public long StartedAt { get; set; }

    /// <summary>Gets or sets when the entry stops being shown, in Unix seconds.</summary>
    public long ExpiresAt { get; set; }
}

/// <summary>A row in a top artists, albums or tracks chart.</summary>
public sealed class TopEntry
{
    /// <summary>Gets or sets the name (artist, album or track title).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the artist line (albums and tracks).</summary>
    public string? Artist { get; set; }

    /// <summary>Gets or sets the number of scrobbles.</summary>
    public int Count { get; set; }

    /// <summary>Gets or sets the artwork URL.</summary>
    public string? Thumbnail { get; set; }

    /// <summary>Gets or sets a Jellyfin item id to open (track, album or artist).</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets a YouTube Music video id to play (tracks).</summary>
    public string? VideoId { get; set; }

    /// <summary>Gets or sets the most recent listen, in Unix seconds.</summary>
    public long LastPlayed { get; set; }
}

/// <summary>Per-user scrobbling settings.</summary>
public sealed class ScrobbleSettings
{
    /// <summary>Gets or sets a value indicating whether recording is paused (a private session).</summary>
    public bool Paused { get; set; }

    /// <summary>Gets or sets a value indicating whether plays from other Jellyfin apps are recorded.</summary>
    public bool RecordJellyfinClients { get; set; } = true;
}

/// <summary>Outcome of adding listens.</summary>
public sealed class AddResult
{
    /// <summary>Gets or sets how many were added.</summary>
    public int Added { get; set; }

    /// <summary>Gets or sets how many were already recorded.</summary>
    public int Duplicates { get; set; }

    /// <summary>Gets or sets how many could not be used (no title or artist).</summary>
    public int Invalid { get; set; }
}
