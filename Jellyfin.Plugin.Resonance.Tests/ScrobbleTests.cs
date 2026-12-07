using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.Resonance.Scrobbling;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

public sealed class ScrobbleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "resonance-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ScrobbleStore _store;
    private readonly Guid _user = Guid.NewGuid();

    public ScrobbleTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new ScrobbleStore(NullLogger<ScrobbleStore>.Instance, Path.Combine(_dir, "s.db"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    private static Scrobble S(string artist, string title, long at, string? album = null, int? duration = 200)
        => new() { Artists = artist.Split('|').ToList(), Title = title, PlayedAt = at, Album = album, Duration = duration };

    [Theory]
    [InlineData(200, 99, false)]
    [InlineData(200, 100, true)]
    [InlineData(600, 239, false)]
    [InlineData(600, 240, true)]
    [InlineData(30, 30, false)] // too short to scrobble at all
    [InlineData(31, 16, true)]
    [InlineData(null, 29, false)]
    [InlineData(null, 30, true)]
    public void LastFmRule(int? duration, double listened, bool expected)
        => Assert.Equal(expected, ScrobbleStore.Qualifies(duration, listened));

    [Fact]
    public void DuplicatesNearbyAreSkipped()
    {
        Assert.True(_store.Add(_user, S("Artist", "Song", 1_700_000_000)));
        Assert.False(_store.Add(_user, S("artist", "SONG!", 1_700_000_050))); // same play reported twice
        Assert.True(_store.Add(_user, S("Artist", "Song", 1_700_000_300))); // played again
        Assert.Equal(2, _store.Recent(_user).Count);
    }

    [Fact]
    public void ImportSkipsWhatIsAlreadyThere()
    {
        var items = new[] { S("A", "One", 1000), S("A", "Two", 2000), S("", "No artist", 3000), S("A", "One", 1000) };
        var r = _store.AddMany(_user, items.Select(s => (s, (int?)null)));
        Assert.Equal(2, r.Added);
        Assert.Equal(1, r.Duplicates);
        Assert.Equal(1, r.Invalid);
        var again = _store.AddMany(_user, items.Take(2).Select(s => (s, (int?)null)));
        Assert.Equal(0, again.Added);
        Assert.Equal(2, again.Duplicates);
    }

    [Fact]
    public void ChartsCountEveryCreditedArtist()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _store.Add(_user, S("Main|Guest", "Duet", now - 5000, "Album X"));
        _store.Add(_user, S("Main", "Solo", now - 4000, "Album X"));
        _store.Add(_user, S("Main", "Solo", now - 3000, "Album X"));
        _store.Add(_user, S("Other", "Thing", now - 120 * 86400)); // outside 30 days

        var stats = _store.Stats(_user, "30d", TimeZoneInfo.Utc);
        Assert.Equal(3, stats.Total);
        Assert.Equal(2, stats.Artists);
        Assert.Equal(1, stats.Albums);
        Assert.Equal(2, stats.Tracks);
        Assert.Equal(("Main", 3), (stats.TopArtists[0].Name, stats.TopArtists[0].Count));
        Assert.Equal(("Guest", 1), (stats.TopArtists[1].Name, stats.TopArtists[1].Count));
        Assert.Equal(("Solo", "Main", 2), (stats.TopTracks[0].Name, stats.TopTracks[0].Artist, stats.TopTracks[0].Count));
        Assert.Equal("Main, Guest", stats.TopTracks[1].Artist);
        Assert.Equal(("Album X", "Main", 3), (stats.TopAlbums[0].Name, stats.TopAlbums[0].Artist, stats.TopAlbums[0].Count));
        Assert.Equal(3, stats.Series.Sum(b => b[1]));
        Assert.Equal(3, stats.Hours.Sum());
        Assert.Equal("day", stats.Bucket);

        var all = _store.Stats(_user, "all", TimeZoneInfo.Utc);
        Assert.Equal(4, all.Total);
        Assert.Equal("week", all.Bucket);
        Assert.Equal(4, all.Series.Sum(b => b[1]));
    }

    [Fact]
    public void PausedUsersAreNotRecorded()
    {
        _store.SaveSettings(_user, new ScrobbleSettings { Paused = true });
        Assert.False(_store.Add(_user, S("A", "B", 1000)));
        _store.SetNowPlaying(_user, S("A", "B", 0));
        Assert.Null(_store.GetNowPlaying(_user));
    }

    [Fact]
    public void DeleteOnlyTouchesTheOwner()
    {
        _store.Add(_user, S("A", "B", 1000));
        var id = _store.Recent(_user)[0].Id;
        Assert.False(_store.Delete(Guid.NewGuid(), id));
        Assert.True(_store.Delete(_user, id));
        Assert.Empty(_store.Recent(_user));
        Assert.Empty(_store.Stats(_user, "all", TimeZoneInfo.Utc).TopArtists);
    }

    [Fact]
    public void TokensIdentifyTheirUser()
    {
        var t = _store.GetToken(_user);
        Assert.Equal(t, _store.GetToken(_user));
        Assert.Equal(_user, _store.UserForToken(t));
        var renewed = _store.GetToken(_user, renew: true);
        Assert.NotEqual(t, renewed);
        Assert.Null(_store.UserForToken(t));
        Assert.Null(_store.UserForToken(null));
        Assert.True(Guid.TryParse(renewed, out _));
    }

    // ============================================================ import formats

    private async Task<List<HistoryImport.Item>> Read(string content, string ext = ".txt")
    {
        var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ext);
        await File.WriteAllTextAsync(p, content);
        var list = new List<HistoryImport.Item>();
        await foreach (var i in HistoryImport.ReadAsync(p))
        {
            list.Add(i);
        }

        return list;
    }

    [Fact]
    public async Task LastFmCsvWithoutHeader()
    {
        var items = await Read("Radiohead,OK Computer,\"Paranoid Android\",05 Dec 2026 14:03\n\"Simon & Garfunkel\",\"Bookends\",\"America, Live\",1 Jan 2020 00:00\n");
        Assert.Equal(2, items.Count);
        Assert.Equal("Paranoid Android", items[0].Scrobble.Title);
        Assert.Equal("OK Computer", items[0].Scrobble.Album);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 14, 3, 0, TimeSpan.Zero).ToUnixTimeSeconds(), items[0].Scrobble.PlayedAt);
        Assert.Equal("America, Live", items[1].Scrobble.Title);
        Assert.Equal("Simon & Garfunkel", items[1].Scrobble.Artists[0]);
        Assert.Equal("import:lastfm", items[0].Scrobble.Source);
    }

    [Fact]
    public async Task LastFmCsvWithHeader()
    {
        var items = await Read("﻿uts,utc_time,artist,artist_mbid,album,album_mbid,track,track_mbid\r\n1700000000,\"14 Nov 2023, 22:13\",Björk,,Homogenic,,Jóga,\r\n");
        var s = Assert.Single(items).Scrobble;
        Assert.Equal(1_700_000_000, s.PlayedAt);
        Assert.Equal("Jóga", s.Title);
        Assert.Equal("Björk", s.Artists[0]);
    }

    [Fact]
    public async Task ListenBrainzJsonLinesAndArray()
    {
        const string listen = "{\"listened_at\":1700000000,\"track_metadata\":{\"artist_name\":\"A feat. B\",\"track_name\":\"T\",\"release_name\":\"R\",\"additional_info\":{\"duration_ms\":215000,\"artist_names\":[\"A\",\"B\"]}}}";
        var lines = await Read(listen + "\n" + listen.Replace("1700000000", "1700000300", StringComparison.Ordinal) + "\n", ".jsonl");
        Assert.Equal(2, lines.Count);
        Assert.Equal(new[] { "A", "B" }, lines[0].Scrobble.Artists);
        Assert.Equal(215, lines[0].Scrobble.Duration);
        Assert.Equal("R", lines[0].Scrobble.Album);

        var array = await Read("[" + listen + "]", ".json");
        Assert.Single(array);

        var pretty = await Read("{\n  \"payload\": {\n \"listens\": [" + listen + "]\n }\n}", ".json");
        Assert.Single(pretty);
    }

    [Fact]
    public async Task SpotifyHistoryInAZip()
    {
        var zipPath = Path.Combine(_dir, "my_spotify_data.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                w.Write(text);
            }

            Add("Spotify Extended Streaming History/Streaming_History_Audio_2024.json", """
                [{"ts":"2024-03-01T12:00:00Z","ms_played":180000,"master_metadata_track_name":"Song","master_metadata_album_artist_name":"Band","master_metadata_album_album_name":"LP"},
                 {"ts":"2024-03-01T12:05:00Z","ms_played":5000,"master_metadata_track_name":"Skipped","master_metadata_album_artist_name":"Band","master_metadata_album_album_name":"LP"},
                 {"ts":"2024-03-01T13:00:00Z","ms_played":900000,"master_metadata_track_name":null,"episode_name":"Podcast"}]
                """);
            Add("Spotify Account Data/StreamingHistory_music_0.json", """[{"endTime":"2024-01-02 10:00","artistName":"X","trackName":"Y","msPlayed":60000}]""");
            Add("ReadMeFirst.pdf", "not json");
        }

        var items = new List<HistoryImport.Item>();
        await foreach (var i in HistoryImport.ReadAsync(zipPath))
        {
            items.Add(i);
        }

        Assert.Equal(2, items.Count);
        var y = items.Single(i => i.Scrobble.Title == "Y");
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 10, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() - 60, y.Scrobble.PlayedAt);
        var song = items.Single(i => i.Scrobble.Title == "Song");
        Assert.Equal(180, song.Listened);
        Assert.Equal("LP", song.Scrobble.Album);
        Assert.Equal("import:spotify", song.Scrobble.Source);
    }

    [Fact]
    public void ListenBrainzKeepsJoinedArtistsTogether()
    {
        using var doc = JsonDocument.Parse("{\"track_metadata\":{\"artist_name\":\"Simon & Garfunkel\",\"track_name\":\"Cecilia\",\"additional_info\":{\"artist_names\":[\"Paul Simon\",\"Art Garfunkel\"]}}}");
        var s = HistoryImport.FromListenBrainz(doc.RootElement, 42, "x")!;
        Assert.Equal(new[] { "Simon & Garfunkel" }, s.Artists);
        Assert.Equal(42, s.PlayedAt);
    }
}
