using System.Collections.Concurrent;
using System.Globalization;
using Jellyfin.Plugin.Resonance.Matching;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Scrobbling;

/// <summary>Listening statistics for a period.</summary>
public sealed class ScrobbleStats
{
    /// <summary>Gets or sets the period start, Unix seconds (0 for all time).</summary>
    public long From { get; set; }

    /// <summary>Gets or sets the period end, Unix seconds.</summary>
    public long To { get; set; }

    /// <summary>Gets or sets the scrobble count.</summary>
    public int Total { get; set; }

    /// <summary>Gets or sets the scrobble count of the period before, or null for all time.</summary>
    public int? PreviousTotal { get; set; }

    /// <summary>Gets or sets the number of different artists.</summary>
    public int Artists { get; set; }

    /// <summary>Gets or sets the number of different albums.</summary>
    public int Albums { get; set; }

    /// <summary>Gets or sets the number of different tracks.</summary>
    public int Tracks { get; set; }

    /// <summary>Gets or sets the approximate listening time in seconds.</summary>
    public long Seconds { get; set; }

    /// <summary>Gets or sets the first scrobble ever, Unix seconds.</summary>
    public long? FirstScrobble { get; set; }

    /// <summary>Gets or sets the top artists.</summary>
    public List<TopEntry> TopArtists { get; set; } = new();

    /// <summary>Gets or sets the top albums.</summary>
    public List<TopEntry> TopAlbums { get; set; } = new();

    /// <summary>Gets or sets the top tracks.</summary>
    public List<TopEntry> TopTracks { get; set; } = new();

    /// <summary>Gets or sets the bucket size of <see cref="Series"/>: day, week or month.</summary>
    public string Bucket { get; set; } = "day";

    /// <summary>Gets or sets scrobbles per bucket, oldest first; each start is local midnight in Unix seconds.</summary>
    public List<long[]> Series { get; set; } = new();

    /// <summary>Gets or sets scrobbles per local hour of day.</summary>
    public int[] Hours { get; set; } = new int[24];

    /// <summary>Gets or sets scrobbles per local weekday, Monday first.</summary>
    public int[] Weekdays { get; set; } = new int[7];
}

/// <summary>
/// The scrobble log: every listen of every user, kept in a SQLite database in the plugin's data folder.
/// Nothing here talks to anything outside the server.
/// </summary>
public sealed class ScrobbleStore
{
    /// <summary>Length assumed for listens whose length nobody recorded (most imports), for listening time.</summary>
    public const int AverageTrackSeconds = 210;

    /// <summary>Separator between artist names in the artists column.</summary>
    private const char Sep = '\u001f';

    private readonly ILogger<ScrobbleStore> _logger;
    private readonly ConcurrentDictionary<Guid, NowPlaying> _nowPlaying = new();
    private readonly object _writeLock = new();
    private readonly Lazy<string> _connectionString;

    /// <summary>Initializes a new instance of the <see cref="ScrobbleStore"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public ScrobbleStore(ILogger<ScrobbleStore> logger)
        : this(logger, null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ScrobbleStore"/> class with a database path (tests).</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="path">Database file, or null for the plugin data folder.</param>
    public ScrobbleStore(ILogger<ScrobbleStore> logger, string? path)
    {
        _logger = logger;
        _connectionString = new Lazy<string>(() => Open(path ?? Path.Combine(Plugin.Instance!.DataFolderPath, "scrobbles.db")));
    }

    // ============================================================ rules

    /// <summary>
    /// The Last.fm rule: a track counts once it is longer than 30 seconds and was played for half its length
    /// or for 4 minutes, whichever comes first.
    /// </summary>
    /// <param name="duration">Track length in seconds, if known.</param>
    /// <param name="listened">Seconds actually played.</param>
    /// <returns>Whether the play is a scrobble.</returns>
    public static bool Qualifies(int? duration, double listened)
    {
        if (duration is not { } d || d <= 0)
        {
            return listened >= 30;
        }

        return d > 30 && (listened >= d / 2.0 || listened >= 240);
    }

    /// <summary>Grouping key for a name: case, accents and punctuation ignored.</summary>
    /// <param name="s">Name.</param>
    /// <returns>Key.</returns>
    public static string Key(string? s)
    {
        var n = TextMatch.Normalize(s);
        return n.Length > 0 ? n : (s ?? string.Empty).Trim().ToLowerInvariant();
    }

    /// <summary>Parses a range name into a start time.</summary>
    /// <param name="range">7d, 30d, 90d, 365d or all.</param>
    /// <param name="now">Now, Unix seconds.</param>
    /// <returns>Start, Unix seconds (0 for all time).</returns>
    public static long RangeStart(string? range, long now) => range switch
    {
        "7d" => now - (7 * 86400),
        "30d" => now - (30 * 86400),
        "90d" => now - (90 * 86400),
        "365d" => now - (365 * 86400),
        _ => 0,
    };

    // ============================================================ database

    private string Open(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var cs = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 30, Pooling = true }.ToString();
        using var c = new SqliteConnection(cs);
        c.Open();
        Exec(c, "PRAGMA journal_mode=WAL;");
        Exec(c, """
            CREATE TABLE IF NOT EXISTS scrobbles(
              id INTEGER PRIMARY KEY,
              user_id TEXT NOT NULL,
              played_at INTEGER NOT NULL,
              title TEXT NOT NULL,
              artists TEXT NOT NULL,
              album TEXT,
              album_artist TEXT,
              duration INTEGER,
              listened INTEGER,
              item_id TEXT,
              video_id TEXT,
              thumbnail TEXT,
              source TEXT NOT NULL,
              track_key TEXT NOT NULL,
              album_key TEXT,
              UNIQUE(user_id, played_at, track_key));
            CREATE INDEX IF NOT EXISTS ix_scrobbles_time ON scrobbles(user_id, played_at);
            CREATE INDEX IF NOT EXISTS ix_scrobbles_track ON scrobbles(user_id, track_key, played_at);
            CREATE INDEX IF NOT EXISTS ix_scrobbles_album ON scrobbles(user_id, album_key, played_at);
            CREATE TABLE IF NOT EXISTS scrobble_artists(
              scrobble_id INTEGER NOT NULL,
              user_id TEXT NOT NULL,
              played_at INTEGER NOT NULL,
              name TEXT NOT NULL,
              artist_key TEXT NOT NULL,
              PRIMARY KEY(scrobble_id, artist_key)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS ix_sa_time ON scrobble_artists(user_id, played_at);
            CREATE INDEX IF NOT EXISTS ix_sa_key ON scrobble_artists(user_id, artist_key, played_at);
            CREATE TABLE IF NOT EXISTS tokens(user_id TEXT PRIMARY KEY, token TEXT NOT NULL UNIQUE, created_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS user_settings(user_id TEXT PRIMARY KEY, paused INTEGER NOT NULL DEFAULT 0, record_jellyfin INTEGER NOT NULL DEFAULT 1);
            """);
        return cs;
    }

    private SqliteConnection Connect()
    {
        var c = new SqliteConnection(_connectionString.Value);
        c.Open();
        return c;
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Cmd(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd;
    }

    private static string U(Guid userId) => userId.ToString("N");

    // ============================================================ writing

    /// <summary>Records one listen, unless the user paused scrobbling or it was already recorded.</summary>
    /// <param name="userId">User.</param>
    /// <param name="s">Listen.</param>
    /// <param name="listened">Seconds actually played, if known.</param>
    /// <returns>Whether it was added.</returns>
    public bool Add(Guid userId, Scrobble s, int? listened = null)
    {
        if (GetSettings(userId).Paused)
        {
            return false;
        }

        var r = AddMany(userId, new[] { (s, listened) }, Math.Max(60, (s.Duration ?? 0) / 2));
        if (r.Added > 0 && _nowPlaying.TryGetValue(userId, out var np) && Key(np.Track.Title) == Key(s.Title))
        {
            _nowPlaying.TryRemove(userId, out _);
        }

        return r.Added > 0;
    }

    /// <summary>Records many listens in one transaction (imports), skipping ones already recorded.</summary>
    /// <param name="userId">User.</param>
    /// <param name="items">Listens with the seconds played, if known.</param>
    /// <param name="window">Seconds either side in which the same track counts as a duplicate.</param>
    /// <returns>Counts.</returns>
    public AddResult AddMany(Guid userId, IEnumerable<(Scrobble Scrobble, int? Listened)> items, int window = 30)
    {
        var result = new AddResult();
        var u = U(userId);
        lock (_writeLock)
        {
            using var c = Connect();
            using var tx = c.BeginTransaction();
            using var dupe = Cmd(c, "SELECT 1 FROM scrobbles WHERE user_id=$u AND track_key=$k AND played_at BETWEEN $a AND $b LIMIT 1", ("$u", u), ("$k", null), ("$a", null), ("$b", null));
            using var ins = Cmd(
                c,
                """
                INSERT OR IGNORE INTO scrobbles(user_id, played_at, title, artists, album, album_artist, duration, listened, item_id, video_id, thumbnail, source, track_key, album_key)
                VALUES($u, $t, $title, $artists, $album, $aa, $d, $l, $item, $video, $thumb, $src, $tk, $ak) RETURNING id
                """,
                ("$u", u), ("$t", null), ("$title", null), ("$artists", null), ("$album", null), ("$aa", null), ("$d", null), ("$l", null), ("$item", null), ("$video", null), ("$thumb", null), ("$src", null), ("$tk", null), ("$ak", null));
            using var art = Cmd(c, "INSERT OR IGNORE INTO scrobble_artists(scrobble_id, user_id, played_at, name, artist_key) VALUES($id, $u, $t, $n, $k)", ("$id", null), ("$u", u), ("$t", null), ("$n", null), ("$k", null));
            dupe.Transaction = ins.Transaction = art.Transaction = tx;

            foreach (var (s, listened) in items)
            {
                var artists = s.Artists.Select(a => a?.Trim() ?? string.Empty).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var title = s.Title?.Trim() ?? string.Empty;
                if (artists.Count == 0 || title.Length == 0 || s.PlayedAt <= 0)
                {
                    result.Invalid++;
                    continue;
                }

                var trackKey = Key(artists[0]) + Sep + Key(title);
                dupe.Parameters["$k"].Value = trackKey;
                dupe.Parameters["$a"].Value = s.PlayedAt - window;
                dupe.Parameters["$b"].Value = s.PlayedAt + window;
                if (dupe.ExecuteScalar() is not null)
                {
                    result.Duplicates++;
                    continue;
                }

                var album = string.IsNullOrWhiteSpace(s.Album) ? null : s.Album.Trim();
                ins.Parameters["$t"].Value = s.PlayedAt;
                ins.Parameters["$title"].Value = title;
                ins.Parameters["$artists"].Value = string.Join(Sep, artists);
                ins.Parameters["$album"].Value = (object?)album ?? DBNull.Value;
                ins.Parameters["$aa"].Value = album is null ? DBNull.Value : artists[0];
                ins.Parameters["$d"].Value = s.Duration is > 0 ? s.Duration.Value : DBNull.Value;
                ins.Parameters["$l"].Value = listened is >= 0 ? listened.Value : DBNull.Value;
                ins.Parameters["$item"].Value = s.ItemId is { } id ? id.ToString("N") : DBNull.Value;
                ins.Parameters["$video"].Value = (object?)s.VideoId ?? DBNull.Value;
                ins.Parameters["$thumb"].Value = (object?)s.Thumbnail ?? DBNull.Value;
                ins.Parameters["$src"].Value = string.IsNullOrEmpty(s.Source) ? "resonance" : s.Source;
                ins.Parameters["$tk"].Value = trackKey;
                ins.Parameters["$ak"].Value = album is null ? DBNull.Value : Key(artists[0]) + Sep + Key(album);
                if (ins.ExecuteScalar() is not long rowId)
                {
                    result.Duplicates++;
                    continue;
                }

                foreach (var a in artists)
                {
                    art.Parameters["$id"].Value = rowId;
                    art.Parameters["$t"].Value = s.PlayedAt;
                    art.Parameters["$n"].Value = a;
                    art.Parameters["$k"].Value = Key(a);
                    art.ExecuteNonQuery();
                }

                result.Added++;
            }

            tx.Commit();
        }

        return result;
    }

    /// <summary>Deletes one of the user's scrobbles.</summary>
    /// <param name="userId">User.</param>
    /// <param name="id">Scrobble id.</param>
    /// <returns>Whether it existed.</returns>
    public bool Delete(Guid userId, long id)
    {
        lock (_writeLock)
        {
            using var c = Connect();
            using var tx = c.BeginTransaction();
            using var del = Cmd(c, "DELETE FROM scrobbles WHERE id=$id AND user_id=$u", ("$id", id), ("$u", U(userId)));
            del.Transaction = tx;
            var n = del.ExecuteNonQuery();
            using var delA = Cmd(c, "DELETE FROM scrobble_artists WHERE scrobble_id=$id AND user_id=$u", ("$id", id), ("$u", U(userId)));
            delA.Transaction = tx;
            delA.ExecuteNonQuery();
            tx.Commit();
            return n > 0;
        }
    }

    /// <summary>Deletes all of a user's scrobbles.</summary>
    /// <param name="userId">User.</param>
    /// <returns>How many were deleted.</returns>
    public int DeleteAll(Guid userId)
    {
        lock (_writeLock)
        {
            using var c = Connect();
            using var tx = c.BeginTransaction();
            using var del = Cmd(c, "DELETE FROM scrobbles WHERE user_id=$u", ("$u", U(userId)));
            del.Transaction = tx;
            var n = del.ExecuteNonQuery();
            using var delA = Cmd(c, "DELETE FROM scrobble_artists WHERE user_id=$u", ("$u", U(userId)));
            delA.Transaction = tx;
            delA.ExecuteNonQuery();
            tx.Commit();
            return n;
        }
    }

    // ============================================================ now playing

    /// <summary>Sets what the user is listening to.</summary>
    /// <param name="userId">User.</param>
    /// <param name="track">Track (PlayedAt ignored).</param>
    public void SetNowPlaying(Guid userId, Scrobble track)
    {
        if (GetSettings(userId).Paused)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        track.PlayedAt = now;
        _nowPlaying[userId] = new NowPlaying { Track = track, StartedAt = now, ExpiresAt = now + Math.Clamp(track.Duration ?? 300, 30, 3600) + 30 };
    }

    /// <summary>Clears now playing when the given track (or anything, when null) stops.</summary>
    /// <param name="userId">User.</param>
    /// <param name="title">Title of the track that stopped, or null.</param>
    public void ClearNowPlaying(Guid userId, string? title = null)
    {
        if (_nowPlaying.TryGetValue(userId, out var np) && (title is null || Key(np.Track.Title) == Key(title)))
        {
            _nowPlaying.TryRemove(userId, out _);
        }
    }

    /// <summary>Gets what the user is listening to, if anything.</summary>
    /// <param name="userId">User.</param>
    /// <returns>Now playing or null.</returns>
    public NowPlaying? GetNowPlaying(Guid userId)
    {
        if (_nowPlaying.TryGetValue(userId, out var np))
        {
            if (np.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                return np;
            }

            _nowPlaying.TryRemove(userId, out _);
        }

        return null;
    }

    // ============================================================ reading

    private static Scrobble ReadScrobble(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        PlayedAt = r.GetInt64(1),
        Title = r.GetString(2),
        Artists = r.GetString(3).Split(Sep).ToList(),
        Album = r.IsDBNull(4) ? null : r.GetString(4),
        Duration = r.IsDBNull(5) ? null : r.GetInt32(5),
        ItemId = r.IsDBNull(6) ? null : Guid.Parse(r.GetString(6)),
        VideoId = r.IsDBNull(7) ? null : r.GetString(7),
        Thumbnail = r.IsDBNull(8) ? null : r.GetString(8),
        Source = r.GetString(9),
    };

    private const string ScrobbleColumns = "id, played_at, title, artists, album, duration, item_id, video_id, thumbnail, source";

    /// <summary>Recent scrobbles, newest first.</summary>
    /// <param name="userId">User.</param>
    /// <param name="before">Only scrobbles before this time (Unix seconds), for paging.</param>
    /// <param name="limit">Limit.</param>
    /// <returns>Scrobbles.</returns>
    public List<Scrobble> Recent(Guid userId, long? before = null, int limit = 50)
    {
        using var c = Connect();
        using var cmd = Cmd(c, $"SELECT {ScrobbleColumns} FROM scrobbles WHERE user_id=$u AND played_at < $b ORDER BY played_at DESC, id DESC LIMIT $n", ("$u", U(userId)), ("$b", before ?? long.MaxValue), ("$n", Math.Clamp(limit, 1, 1000)));
        using var r = cmd.ExecuteReader();
        var list = new List<Scrobble>();
        while (r.Read())
        {
            list.Add(ReadScrobble(r));
        }

        return list;
    }

    /// <summary>Streams every scrobble of a user, oldest first (export).</summary>
    /// <param name="userId">User.</param>
    /// <returns>Scrobbles.</returns>
    public IEnumerable<Scrobble> All(Guid userId)
    {
        using var c = Connect();
        using var cmd = Cmd(c, $"SELECT {ScrobbleColumns} FROM scrobbles WHERE user_id=$u ORDER BY played_at, id", ("$u", U(userId)));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            yield return ReadScrobble(r);
        }
    }

    /// <summary>How many times the user scrobbled a track and its artist.</summary>
    /// <param name="userId">User.</param>
    /// <param name="artist">Main artist.</param>
    /// <param name="title">Title.</param>
    /// <returns>Track and artist counts.</returns>
    public (int Track, int Artist) Counts(Guid userId, string artist, string title)
    {
        using var c = Connect();
        var u = U(userId);
        using var t = Cmd(c, "SELECT COUNT(*) FROM scrobbles WHERE user_id=$u AND track_key=$k", ("$u", u), ("$k", Key(artist) + Sep + Key(title)));
        using var a = Cmd(c, "SELECT COUNT(*) FROM scrobble_artists WHERE user_id=$u AND artist_key=$k", ("$u", u), ("$k", Key(artist)));
        return (Convert.ToInt32(t.ExecuteScalar(), CultureInfo.InvariantCulture), Convert.ToInt32(a.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    /// <summary>Top artists, albums or tracks in a period.</summary>
    /// <param name="userId">User.</param>
    /// <param name="kind">artists, albums or tracks.</param>
    /// <param name="from">Start, Unix seconds.</param>
    /// <param name="to">End, Unix seconds.</param>
    /// <param name="limit">Limit.</param>
    /// <param name="offset">Offset.</param>
    /// <returns>Entries, most played first.</returns>
    public List<TopEntry> Top(Guid userId, string kind, long from, long to, int limit = 10, int offset = 0)
    {
        using var c = Connect();
        return Top(c, U(userId), kind, from, to, limit, offset);
    }

    private static List<TopEntry> Top(SqliteConnection c, string u, string kind, long from, long to, int limit, int offset)
    {
        var sql = kind switch
        {
            "artists" => """
                WITH g AS (SELECT artist_key k, COUNT(*) c, MAX(played_at) last FROM scrobble_artists
                           WHERE user_id=$u AND played_at>=$f AND played_at<$t GROUP BY artist_key ORDER BY c DESC, last DESC LIMIT $n OFFSET $o)
                SELECT (SELECT name FROM scrobble_artists WHERE user_id=$u AND artist_key=g.k ORDER BY played_at DESC LIMIT 1), NULL, g.c, g.last, NULL, NULL, NULL
                FROM g ORDER BY g.c DESC, g.last DESC
                """,
            "albums" => """
                WITH g AS (SELECT album_key k, COUNT(*) c, MAX(played_at) last, MAX(thumbnail) th FROM scrobbles
                           WHERE user_id=$u AND album_key IS NOT NULL AND played_at>=$f AND played_at<$t GROUP BY album_key ORDER BY c DESC, last DESC LIMIT $n OFFSET $o)
                SELECT s.album, s.album_artist, g.c, g.last, COALESCE(s.thumbnail, g.th), s.item_id, NULL
                FROM g JOIN scrobbles s ON s.id = (SELECT id FROM scrobbles WHERE user_id=$u AND album_key=g.k ORDER BY played_at DESC LIMIT 1)
                ORDER BY g.c DESC, g.last DESC
                """,
            _ => """
                WITH g AS (SELECT track_key k, COUNT(*) c, MAX(played_at) last, MAX(thumbnail) th, MAX(item_id) iid, MAX(video_id) vid FROM scrobbles
                           WHERE user_id=$u AND played_at>=$f AND played_at<$t GROUP BY track_key ORDER BY c DESC, last DESC LIMIT $n OFFSET $o)
                SELECT s.title, s.artists, g.c, g.last, COALESCE(s.thumbnail, g.th), COALESCE(s.item_id, g.iid), COALESCE(s.video_id, g.vid)
                FROM g JOIN scrobbles s ON s.id = (SELECT id FROM scrobbles WHERE user_id=$u AND track_key=g.k ORDER BY played_at DESC LIMIT 1)
                ORDER BY g.c DESC, g.last DESC
                """,
        };
        using var cmd = Cmd(c, sql, ("$u", u), ("$f", from), ("$t", to), ("$n", Math.Clamp(limit, 1, 500)), ("$o", Math.Max(0, offset)));
        using var r = cmd.ExecuteReader();
        var list = new List<TopEntry>();
        while (r.Read())
        {
            list.Add(new TopEntry
            {
                Name = r.GetString(0),
                Artist = r.IsDBNull(1) ? null : string.Join(", ", r.GetString(1).Split(Sep)),
                Count = r.GetInt32(2),
                LastPlayed = r.GetInt64(3),
                Thumbnail = r.IsDBNull(4) ? null : r.GetString(4),
                ItemId = r.IsDBNull(5) ? null : Guid.Parse(r.GetString(5)),
                VideoId = r.IsDBNull(6) ? null : r.GetString(6),
            });
        }

        return list;
    }

    /// <summary>Statistics for a period.</summary>
    /// <param name="userId">User.</param>
    /// <param name="range">7d, 30d, 90d, 365d or all.</param>
    /// <param name="zone">The listener's time zone, for days and hours.</param>
    /// <param name="top">How many top entries of each kind.</param>
    /// <returns>Stats.</returns>
    public ScrobbleStats Stats(Guid userId, string? range, TimeZoneInfo zone, int top = 10)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var from = RangeStart(range, now);
        var to = now + 1;
        var u = U(userId);
        using var c = Connect();
        var s = new ScrobbleStats { From = from, To = now };

        using (var cmd = Cmd(c, "SELECT COUNT(*), COUNT(DISTINCT track_key), COUNT(DISTINCT album_key), COALESCE(SUM(COALESCE(listened, duration, $avg)),0) FROM scrobbles WHERE user_id=$u AND played_at>=$f AND played_at<$t", ("$u", u), ("$f", from), ("$t", to), ("$avg", AverageTrackSeconds)))
        using (var r = cmd.ExecuteReader())
        {
            r.Read();
            s.Total = r.GetInt32(0);
            s.Tracks = r.GetInt32(1);
            s.Albums = r.GetInt32(2);
            s.Seconds = r.GetInt64(3);
        }

        using (var cmd = Cmd(c, "SELECT COUNT(DISTINCT artist_key) FROM scrobble_artists WHERE user_id=$u AND played_at>=$f AND played_at<$t", ("$u", u), ("$f", from), ("$t", to)))
        {
            s.Artists = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using (var cmd = Cmd(c, "SELECT MIN(played_at) FROM scrobbles WHERE user_id=$u", ("$u", u)))
        {
            s.FirstScrobble = cmd.ExecuteScalar() is long first ? first : null;
        }

        if (from > 0)
        {
            using var cmd = Cmd(c, "SELECT COUNT(*) FROM scrobbles WHERE user_id=$u AND played_at>=$f AND played_at<$t", ("$u", u), ("$f", from - (now - from)), ("$t", from));
            s.PreviousTotal = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        s.TopArtists = Top(c, u, "artists", from, to, top, 0);
        s.TopAlbums = Top(c, u, "albums", from, to, top, 0);
        s.TopTracks = Top(c, u, "tracks", from, to, top, 0);

        // Buckets in the listener's own calendar.
        var start = from > 0 ? from : s.FirstScrobble ?? now;
        var span = now - start;
        s.Bucket = span <= 100L * 86400 ? "day" : span <= 2L * 366 * 86400 ? "week" : "month";
        var startLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(start), zone);
        var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(now), zone);
        var buckets = new List<DateTime>();
        for (var d = BucketStart(startLocal.DateTime, s.Bucket); d <= nowLocal.DateTime; d = Next(d, s.Bucket))
        {
            buckets.Add(d);
        }

        var counts = new long[buckets.Count];
        using (var cmd = Cmd(c, "SELECT played_at FROM scrobbles WHERE user_id=$u AND played_at>=$f AND played_at<$t", ("$u", u), ("$f", from), ("$t", to)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)), zone).DateTime;
                s.Hours[local.Hour]++;
                s.Weekdays[((int)local.DayOfWeek + 6) % 7]++;
                var b = BucketStart(local, s.Bucket);
                var i = buckets.BinarySearch(b);
                if (i >= 0)
                {
                    counts[i]++;
                }
            }
        }

        for (var i = 0; i < buckets.Count; i++)
        {
            var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(buckets[i], DateTimeKind.Unspecified), zone);
            s.Series.Add(new[] { new DateTimeOffset(utc).ToUnixTimeSeconds(), counts[i] });
        }

        return s;
    }

    private static DateTime BucketStart(DateTime local, string bucket) => bucket switch
    {
        "week" => local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7)),
        "month" => new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified),
        _ => local.Date,
    };

    private static DateTime Next(DateTime d, string bucket) => bucket switch
    {
        "week" => d.AddDays(7),
        "month" => d.AddMonths(1),
        _ => d.AddDays(1),
    };

    // ============================================================ settings and tokens

    /// <summary>Gets a user's scrobbling settings.</summary>
    /// <param name="userId">User.</param>
    /// <returns>Settings.</returns>
    public ScrobbleSettings GetSettings(Guid userId)
    {
        using var c = Connect();
        using var cmd = Cmd(c, "SELECT paused, record_jellyfin FROM user_settings WHERE user_id=$u", ("$u", U(userId)));
        using var r = cmd.ExecuteReader();
        return r.Read() ? new ScrobbleSettings { Paused = r.GetInt32(0) != 0, RecordJellyfinClients = r.GetInt32(1) != 0 } : new ScrobbleSettings();
    }

    /// <summary>Saves a user's scrobbling settings.</summary>
    /// <param name="userId">User.</param>
    /// <param name="settings">Settings.</param>
    public void SaveSettings(Guid userId, ScrobbleSettings settings)
    {
        lock (_writeLock)
        {
            using var c = Connect();
            using var cmd = Cmd(c, "INSERT INTO user_settings(user_id, paused, record_jellyfin) VALUES($u, $p, $j) ON CONFLICT(user_id) DO UPDATE SET paused=$p, record_jellyfin=$j", ("$u", U(userId)), ("$p", settings.Paused ? 1 : 0), ("$j", settings.RecordJellyfinClients ? 1 : 0));
            cmd.ExecuteNonQuery();
        }

        if (settings.Paused)
        {
            _nowPlaying.TryRemove(userId, out _);
        }
    }

    /// <summary>Gets the user's scrobbling token, creating one if needed.</summary>
    /// <param name="userId">User.</param>
    /// <param name="renew">Replace any existing token.</param>
    /// <returns>Token.</returns>
    public string GetToken(Guid userId, bool renew = false)
    {
        lock (_writeLock)
        {
            using var c = Connect();
            if (!renew)
            {
                using var get = Cmd(c, "SELECT token FROM tokens WHERE user_id=$u", ("$u", U(userId)));
                if (get.ExecuteScalar() is string existing)
                {
                    return existing;
                }
            }

            // ListenBrainz tokens are UUIDs; some clients check the format.
            var token = Guid.NewGuid().ToString("D"); // version 4, from the OS secure random source
            using var put = Cmd(c, "INSERT INTO tokens(user_id, token, created_at) VALUES($u, $t, $n) ON CONFLICT(user_id) DO UPDATE SET token=$t, created_at=$n", ("$u", U(userId)), ("$t", token), ("$n", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            put.ExecuteNonQuery();
            return token;
        }
    }

    /// <summary>Finds the user a scrobbling token belongs to.</summary>
    /// <param name="token">Token.</param>
    /// <returns>User id or null.</returns>
    public Guid? UserForToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100)
        {
            return null;
        }

        using var c = Connect();
        using var cmd = Cmd(c, "SELECT user_id FROM tokens WHERE token=$t", ("$t", token.Trim()));
        return cmd.ExecuteScalar() is string u && Guid.TryParse(u, out var g) ? g : null;
    }

    /// <summary>Logs a warning (used by recorders that must never throw into the host).</summary>
    /// <param name="ex">Exception.</param>
    /// <param name="what">What failed.</param>
    internal void LogFailure(Exception ex, string what) => _logger.LogWarning(ex, "Scrobbling: {What} failed", what);
}
