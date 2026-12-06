using Jellyfin.Plugin.Resonance.Import;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

public class ImportSourceReaderTests
{
    private static ImportSourceReader Reader()
    {
        var http = new Mock<IHttpClientFactory>();
        http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FailingHandler()));
        var yt = new YtMusicClient(http.Object, new MemoryCache(new MemoryCacheOptions()), NullLogger<YtMusicClient>.Instance);
        return new ImportSourceReader(http.Object, yt, new Mock<ILibraryManager>().Object, NullLogger<ImportSourceReader>.Instance);
    }

    private static Task<List<ParsedPlaylist>> Read(string content, string? fileName = null, string? format = null)
        => Reader().ReadAsync(new ImportInput { Content = content, FileName = fileName, LineFormat = format }, CancellationToken.None);

    [Theory]
    [InlineData("Daft Punk - Get Lucky", "artist-title", "Daft Punk", "Get Lucky")]
    [InlineData("Get Lucky - Daft Punk", "title-artist", "Daft Punk", "Get Lucky")]
    [InlineData("Get Lucky by Daft Punk", "artist-title", "Daft Punk", "Get Lucky")]
    [InlineData("Daft Punk – Get Lucky", "artist-title", "Daft Punk", "Get Lucky")]
    [InlineData("Daft Punk\tGet Lucky", "artist-title", "Daft Punk", "Get Lucky")]
    [InlineData("Get Lucky - Radio Edit", "title", null, "Get Lucky - Radio Edit")]
    public void SplitLine_Variants(string line, string format, string? artist, string title)
    {
        var (a, t) = ImportSourceReader.SplitLine(line, format);
        Assert.Equal(artist, a);
        Assert.Equal(title, t);
    }

    [Fact]
    public async Task PlainText_ParsesNumberedListsDurationsAndYouTubeLinks()
    {
        var result = await Read("""
            # my list
            1. Daft Punk - Get Lucky (4:08)
            02) Radiohead – Weird Fishes/Arpeggi
            Bohemian Rhapsody by Queen
            https://music.youtube.com/watch?v=dQw4w9WgXcQ
            """, "favs.txt");
        var pl = Assert.Single(result);
        Assert.Equal("favs", pl.Name);
        Assert.Equal(4, pl.Tracks.Count);
        Assert.Equal("Get Lucky", pl.Tracks[0].Title);
        Assert.Equal(248, pl.Tracks[0].Duration);
        Assert.Equal(new[] { "Radiohead" }, pl.Tracks[1].Artists);
        Assert.Equal("Weird Fishes/Arpeggi", pl.Tracks[1].Title);
        Assert.Equal(new[] { "Queen" }, pl.Tracks[2].Artists);
        Assert.Equal("dQw4w9WgXcQ", pl.Tracks[3].VideoId);
    }

    [Fact]
    public async Task ExportifyCsv_IsParsed()
    {
        var csv = "\"Track URI\",\"Track Name\",\"Artist Name(s)\",\"Album Name\",\"Duration (ms)\",\"ISRC\"\n"
            + "\"spotify:track:1\",\"Get Lucky (feat. Pharrell Williams)\",\"Daft Punk, Pharrell Williams\",\"Random Access Memories\",\"248413\",\"USQX91300108\"\n"
            + "\"spotify:track:2\",\"Hello, Goodbye\",\"The Beatles\",\"Magical Mystery Tour\",\"208000\",\"\"\n";
        var pl = Assert.Single(await Read(csv, "Road Trip.csv"));
        Assert.Equal(2, pl.Tracks.Count);
        Assert.Equal("Get Lucky (feat. Pharrell Williams)", pl.Tracks[0].Title);
        Assert.Contains("Pharrell Williams", pl.Tracks[0].Artists);
        Assert.Equal(248, pl.Tracks[0].Duration);
        Assert.Equal("USQX91300108", pl.Tracks[0].Isrc);
        Assert.Equal("Hello, Goodbye", pl.Tracks[1].Title);
    }

    [Fact]
    public async Task SpotifyAccountExport_ReadsEveryPlaylist()
    {
        var json = """
            {"playlists":[
              {"name":"Chill","items":[{"track":{"trackName":"Teardrop","artistName":"Massive Attack","albumName":"Mezzanine"}}]},
              {"name":"Empty","items":[{"episode":{"episodeName":"x"}}]},
              {"name":"Run","items":[{"track":{"trackName":"Stronger","artistName":"Kanye West"}},{"track":{"trackName":"Lose Yourself","artistName":"Eminem"}}]}
            ]}
            """;
        var result = await Read(json, "Playlist1.json");
        Assert.Equal(new[] { "Chill", "Run" }, result.Select(p => p.Name));
        Assert.Equal("Mezzanine", result[0].Tracks[0].Album);
        Assert.Equal(2, result[1].Tracks.Count);
    }

    [Fact]
    public async Task SpotifyLikedSongsExport_IsParsed()
    {
        var pl = Assert.Single(await Read("""{"tracks":[{"artist":"Lorde","album":"Melodrama","track":"Green Light"}]}""", "YourLibrary.json"));
        Assert.Equal("Green Light", pl.Tracks[0].Title);
        Assert.Equal(new[] { "Lorde" }, pl.Tracks[0].Artists);
    }

    [Fact]
    public async Task ITunesLibraryXml_SkipsMasterAndSmartFolders()
    {
        var xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
              <key>Tracks</key><dict>
                <key>100</key><dict><key>Track ID</key><integer>100</integer><key>Name</key><string>Royals</string><key>Artist</key><string>Lorde</string><key>Album</key><string>Pure Heroine</string><key>Total Time</key><integer>190000</integer></dict>
                <key>101</key><dict><key>Track ID</key><integer>101</integer><key>Name</key><string>Team</string><key>Artist</key><string>Lorde</string></dict>
              </dict>
              <key>Playlists</key><array>
                <dict><key>Name</key><string>Library</string><key>Master</key><true/><key>Playlist Items</key><array><dict><key>Track ID</key><integer>100</integer></dict></array></dict>
                <dict><key>Name</key><string>Music</string><key>Distinguished Kind</key><integer>4</integer><key>Playlist Items</key><array><dict><key>Track ID</key><integer>100</integer></dict></array></dict>
                <dict><key>Name</key><string>Lorde favourites</string><key>Playlist Items</key><array><dict><key>Track ID</key><integer>101</integer></dict><dict><key>Track ID</key><integer>100</integer></dict></array></dict>
              </array>
            </dict></plist>
            """;
        var pl = Assert.Single(await Read(xml, "Library.xml"));
        Assert.Equal("Lorde favourites", pl.Name);
        Assert.Equal(new[] { "Team", "Royals" }, pl.Tracks.Select(t => t.Title));
        Assert.Equal(190, pl.Tracks[1].Duration);
    }

    [Fact]
    public async Task M3u_UsesExtinfMetadata()
    {
        var m3u = "#EXTM3U\n#EXTINF:248,Daft Punk - Get Lucky\n/music/daft punk/get lucky.flac\n#EXTINF:-1,Queen - Bohemian Rhapsody\nhttps://example.invalid/stream\n";
        var pl = Assert.Single(await Read(m3u, "list.m3u"));
        Assert.Equal(2, pl.Tracks.Count);
        Assert.Equal("Get Lucky", pl.Tracks[0].Title);
        Assert.Equal(248, pl.Tracks[0].Duration);
        Assert.Equal(new[] { "Queen" }, pl.Tracks[1].Artists);
    }

    [Fact]
    public async Task AppleMusicTextExport_IsParsed()
    {
        var tsv = "Name\tArtist\tComposer\tAlbum\tTime\nSuperstition\tStevie Wonder\t\tTalking Book\t266\n";
        var pl = Assert.Single(await Read(tsv, "Soul.txt"));
        Assert.Equal("Superstition", pl.Tracks[0].Title);
        Assert.Equal(new[] { "Stevie Wonder" }, pl.Tracks[0].Artists);
        Assert.Equal("Talking Book", pl.Tracks[0].Album);
    }

    [Fact]
    public async Task UnknownUrl_IsRejected()
        => await Assert.ThrowsAsync<NotSupportedException>(() => Reader().ReadAsync(new ImportInput { Url = "https://example.com/x" }, CancellationToken.None));

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("network disabled in tests");
    }
}
