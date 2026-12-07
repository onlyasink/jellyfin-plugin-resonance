using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.Resonance.Scrobbling;

/// <summary>
/// Reads listening history exported from other services: Last.fm (CSV), ListenBrainz (JSON, JSON Lines or the
/// export ZIP), Spotify (streaming history JSON or the data ZIP) and Resonance's own export. Files are read
/// locally; nothing is fetched.
/// </summary>
public static class HistoryImport
{
    /// <summary>A parsed listen and the seconds played, if the file says.</summary>
    /// <param name="Scrobble">Listen.</param>
    /// <param name="Listened">Seconds played, if known.</param>
    public readonly record struct Item(Scrobble Scrobble, int? Listened);

    /// <summary>Reads every listen in a file (or ZIP of files).</summary>
    /// <param name="path">File on disk.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Listens; Scrobble.Source names the format.</returns>
    public static async IAsyncEnumerable<Item> ReadAsync(string path, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var head = new byte[4];
        await using (var probe = File.OpenRead(path))
        {
            _ = await probe.ReadAsync(head, ct).ConfigureAwait(false);
        }

        if (head[0] == (byte)'P' && head[1] == (byte)'K')
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var entry in zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                var ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                if (entry.Length == 0 || ext is not (".json" or ".jsonl" or ".csv"))
                {
                    continue;
                }

                await using var s = entry.Open();
                await foreach (var item in ReadStreamAsync(s, ct).ConfigureAwait(false))
                {
                    yield return item;
                }
            }

            yield break;
        }

        await using var f = File.OpenRead(path);
        await foreach (var item in ReadStreamAsync(f, ct).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    /// <summary>Reads every listen in one (non-ZIP) file.</summary>
    /// <param name="stream">Stream.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Listens.</returns>
    public static async IAsyncEnumerable<Item> ReadStreamAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Buffered so the first character can be peeked without seeking (ZIP entries can't seek).
        var buffered = new BufferedStream(stream, 1 << 16);
        int first;
        do
        {
            first = buffered.ReadByte();
        }
        while (first is ' ' or '\t' or '\r' or '\n' or 0xEF or 0xBB or 0xBF);

        if (first < 0)
        {
            yield break;
        }

        var rest = new PrefixedStream((byte)first, buffered);
        if (first == '[')
        {
            await foreach (var el in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(rest, cancellationToken: ct).ConfigureAwait(false))
            {
                if (FromJson(el) is { } item)
                {
                    yield return item;
                }
            }
        }
        else if (first == '{')
        {
            using var reader = new StreamReader(rest, Encoding.UTF8);
            var text = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            var firstLine = text;
            var isLines = true;
            while (text is not null)
            {
                if (text.Length > 0)
                {
                    JsonDocument? doc = null;
                    try
                    {
                        doc = JsonDocument.Parse(text);
                    }
                    catch (JsonException) when (ReferenceEquals(text, firstLine))
                    {
                        isLines = false;
                    }

                    if (!isLines)
                    {
                        break;
                    }

                    using (doc)
                    {
                        if (doc is not null && FromJson(doc.RootElement) is { } item)
                        {
                            yield return item;
                        }
                    }
                }

                text = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            }

            if (!isLines)
            {
                // A single pretty-printed object, e.g. a ListenBrainz API response or submission.
                var all = firstLine + "\n" + await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(all);
                foreach (var el in ListenArray(doc.RootElement))
                {
                    if (FromJson(el) is { } item)
                    {
                        yield return item;
                    }
                }
            }
        }
        else
        {
            using var reader = new StreamReader(rest, Encoding.UTF8);
            foreach (var item in ReadCsv(reader))
            {
                ct.ThrowIfCancellationRequested();
                yield return item;
            }
        }
    }

    private static IEnumerable<JsonElement> ListenArray(JsonElement root)
    {
        if (root.TryGetProperty("payload", out var p))
        {
            if (p.ValueKind == JsonValueKind.Array)
            {
                return p.EnumerateArray();
            }

            if (p.TryGetProperty("listens", out var l) && l.ValueKind == JsonValueKind.Array)
            {
                return l.EnumerateArray();
            }
        }

        return root.TryGetProperty("listens", out var ls) && ls.ValueKind == JsonValueKind.Array ? ls.EnumerateArray() : new[] { root };
    }

    /// <summary>Recognises one JSON record from any supported service.</summary>
    /// <param name="el">Element.</param>
    /// <returns>Listen, or null when the record isn't a usable music listen.</returns>
    public static Item? FromJson(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (el.TryGetProperty("track_metadata", out _))
        {
            return FromListenBrainz(el, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "import:listenbrainz") is { } s ? new Item(s, null) : null;
        }

        // Spotify "extended streaming history" (Streaming_History_Audio_*.json / endsong_*.json).
        if (el.TryGetProperty("master_metadata_track_name", out var trackName))
        {
            var title = Str(trackName);
            var artist = Str(el, "master_metadata_album_artist_name");
            var ts = Str(el, "ts");
            var ms = Num(el, "ms_played") ?? 0;
            if (title is null || artist is null || ts is null || ms < 30000
                || !DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end))
            {
                return null;
            }

            var listened = (int)(ms / 1000);
            return new Item(
                new Scrobble { Title = title, Artists = new() { artist }, Album = Str(el, "master_metadata_album_album_name"), PlayedAt = end.ToUnixTimeSeconds() - listened, Source = "import:spotify" },
                listened);
        }

        // Spotify "account data" streaming history (StreamingHistory_music_*.json).
        if (el.TryGetProperty("trackName", out var tn) && el.TryGetProperty("endTime", out var et))
        {
            var title = Str(tn);
            var artist = Str(el, "artistName");
            var ms = Num(el, "msPlayed") ?? 0;
            if (title is null || artist is null || ms < 30000
                || !DateTime.TryParseExact(Str(et), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var end))
            {
                return null;
            }

            var listened = (int)(ms / 1000);
            return new Item(
                new Scrobble { Title = title, Artists = new() { artist }, PlayedAt = new DateTimeOffset(end, TimeSpan.Zero).ToUnixTimeSeconds() - listened, Source = "import:spotify" },
                listened);
        }

        return null;
    }

    /// <summary>Parses a ListenBrainz listen (<c>{listened_at, track_metadata{…}}</c>).</summary>
    /// <param name="el">Listen.</param>
    /// <param name="now">Time to use when listened_at is missing (playing now).</param>
    /// <param name="source">Source label.</param>
    /// <returns>Scrobble, or null when the artist or title is missing.</returns>
    public static Scrobble? FromListenBrainz(JsonElement el, long now, string source)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("track_metadata", out var tm) || tm.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var title = Str(tm, "track_name");
        var artist = Str(tm, "artist_name");
        if (title is null || artist is null)
        {
            return null;
        }

        var s = new Scrobble { Title = title, Album = Str(tm, "release_name"), Source = source, PlayedAt = Num(el, "listened_at") ?? now };
        var artists = new List<string>();
        if (tm.TryGetProperty("additional_info", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            if (Num(info, "duration_ms") is { } ms and > 0)
            {
                s.Duration = (int)(ms / 1000);
            }
            else if (Num(info, "duration") is { } sec and > 0)
            {
                s.Duration = (int)sec;
            }

            // Separate credits only when they still spell out the artist line (so "A & B" isn't split into a "C").
            if (info.TryGetProperty("artist_names", out var names) && names.ValueKind == JsonValueKind.Array)
            {
                var list = names.EnumerateArray().Select(Str).OfType<string>().ToList();
                if (list.Count > 1 && list.All(n => artist.Contains(n, StringComparison.OrdinalIgnoreCase)))
                {
                    artists.AddRange(list);
                }
            }

            if (Str(info, "youtube_id") is { } yt)
            {
                s.VideoId = yt;
            }
        }

        s.Artists = artists.Count > 0 ? artists : new() { artist };
        return s;
    }

    // ============================================================ CSV

    private static readonly string[] LastFmDateFormats = { "dd MMM yyyy HH:mm", "d MMM yyyy HH:mm", "dd MMM yyyy, HH:mm", "d MMM yyyy, HH:mm" };

    private static IEnumerable<Item> ReadCsv(TextReader reader)
    {
        var rows = CsvRows(reader).GetEnumerator();
        if (!rows.MoveNext())
        {
            yield break;
        }

        var header = rows.Current.Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));
        var artistCol = Col("artist", "artist name", "artist_name", "artistname");
        var titleCol = Col("track", "title", "track name", "track_name", "trackname", "song");
        var hasHeader = artistCol >= 0 && titleCol >= 0;
        int albumCol, utsCol, dateCol;
        string source;
        if (hasHeader)
        {
            albumCol = Col("album", "album name", "album_name", "release", "release_name");
            utsCol = Col("uts", "timestamp", "listened_at", "played_at", "unix");
            dateCol = Col("utc_time", "date", "time", "datetime", "played", "date (utc)");
            source = header.Contains("uts") ? "import:lastfm" : "import:csv";
        }
        else
        {
            // lastfm-to-csv: artist, album, track, date — no header.
            (artistCol, albumCol, titleCol, utsCol, dateCol) = (0, 1, 2, -1, 3);
            source = "import:lastfm";
        }

        var row = hasHeader ? (rows.MoveNext() ? rows.Current : null) : rows.Current;
        while (row is not null)
        {
            string? Get(int i) => i >= 0 && i < row.Count && !string.IsNullOrWhiteSpace(row[i]) ? row[i].Trim() : null;
            long playedAt = 0;
            if (Get(utsCol) is { } uts && long.TryParse(uts, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u))
            {
                playedAt = u > 100_000_000_000 ? u / 1000 : u;
            }
            else if (Get(dateCol) is { } date)
            {
                playedAt = ParseDate(date);
            }

            if (Get(artistCol) is { } artist && Get(titleCol) is { } title && playedAt > 0)
            {
                yield return new Item(new Scrobble { Title = title, Artists = new() { artist }, Album = Get(albumCol), PlayedAt = playedAt, Source = source }, null);
            }

            row = rows.MoveNext() ? rows.Current : null;
        }
    }

    /// <summary>Parses a date as written by Last.fm export tools (always UTC).</summary>
    /// <param name="s">Text.</param>
    /// <returns>Unix seconds, or 0.</returns>
    public static long ParseDate(string s)
    {
        if (DateTime.TryParseExact(s, LastFmDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)
            || DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out d))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)).ToUnixTimeSeconds();
        }

        return 0;
    }

    /// <summary>Splits CSV text into rows (RFC 4180 quoting).</summary>
    /// <param name="reader">Reader.</param>
    /// <returns>Rows.</returns>
    public static IEnumerable<List<string>> CsvRows(TextReader reader)
    {
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var any = false;
        int c;
        while ((c = reader.Read()) >= 0)
        {
            var ch = (char)c;
            any = true;
            if (quoted)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        field.Append('"');
                        reader.Read();
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"' && field.Length == 0)
            {
                quoted = true;
            }
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && reader.Peek() == '\n')
                {
                    reader.Read();
                }

                row.Add(field.ToString());
                field.Clear();
                if (row.Count > 1 || row[0].Length > 0)
                {
                    yield return row;
                }

                row = new List<string>();
                any = false;
            }
            else
            {
                field.Append(ch);
            }
        }

        if (any)
        {
            row.Add(field.ToString());
            if (row.Count > 1 || row[0].Length > 0)
            {
                yield return row;
            }
        }
    }

    // ============================================================ JSON helpers

    private static string? Str(JsonElement el) => el.ValueKind == JsonValueKind.String && el.GetString() is { Length: > 0 } s ? s.Trim() : null;

    private static string? Str(JsonElement el, string name) => el.TryGetProperty(name, out var v) ? Str(v) : null;

    private static long? Num(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            JsonValueKind.Number => (long)v.GetDouble(),
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
            _ => null,
        };
    }

    /// <summary>A stream that yields one byte before the rest of another stream.</summary>
    private sealed class PrefixedStream : Stream
    {
        private readonly Stream _inner;
        private int _prefix;

        public PrefixedStream(byte prefix, Stream inner)
        {
            _prefix = prefix;
            _inner = inner;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0)
            {
                return 0;
            }

            if (_prefix >= 0)
            {
                buffer[offset] = (byte)_prefix;
                _prefix = -1;
                return 1;
            }

            return _inner.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
            {
                return 0;
            }

            if (_prefix >= 0)
            {
                buffer.Span[0] = (byte)_prefix;
                _prefix = -1;
                return 1;
            }

            return await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
