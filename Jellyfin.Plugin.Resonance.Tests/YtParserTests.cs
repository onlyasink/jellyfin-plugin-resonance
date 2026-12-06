using System.Text.Json;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

/// <summary>Parses real YouTube Music responses (fixtures from the MIT-licensed ytmusicapi test suite).</summary>
public class YtParserTests
{
    private static JsonElement Load(string name)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json"))).RootElement;

    [Fact]
    public void Album_IsParsed()
    {
        var album = YtParser.ParseAlbum(Load("2026_05_get_album"), "MPREb_test");
        Assert.Equal("17", album.Title);
        Assert.Equal("Album", album.Type);
        Assert.Equal(2017, album.Year);
        Assert.Equal("OLAK5uy_kW9hN-oBmekJ06jhhfStpwRd5pcRKIztY", album.PlaylistId);
        Assert.Equal("XXXTENTACION", Assert.Single(album.Artists).Name);
        Assert.Equal(11, album.Tracks.Count);
        Assert.Equal(10, album.Related.Count);
        var first = album.Tracks[0];
        Assert.Equal("0m68rsj48X0", first.VideoId);
        Assert.Equal("The Explanation", first.Title);
        Assert.Equal("UCnAcxgRZ065f_eXK1o85c1w", first.Artists[0].Id);
        Assert.Equal("17", first.Album?.Name);
        Assert.NotNull(first.Duration);
        Assert.All(album.Tracks, t => Assert.False(string.IsNullOrEmpty(t.VideoId)));
        Assert.Equal(1325, album.Tracks.Sum(t => t.Duration ?? 0));
    }

    [Fact]
    public void OlderAlbumFormat_IsParsed()
    {
        var album = YtParser.ParseAlbum(Load("2024_03_get_album"), "MPREb_test");
        Assert.Equal("Revival", album.Title);
        Assert.Equal(19, album.Tracks.Count);
        Assert.StartsWith("Walk On Water", album.Tracks[0].Title);
    }

    [Theory]
    [InlineData("2026_05_get_artist1", "Hatsune Miku", "RDAOA703AE9PNaNYb3T-XAhR9g", "RDEMA703AE9PNaNYb3T-XAhR9g")]
    [InlineData("2026_05_get_artist2", "Hoshimachi Suisei", null, null)]
    public void Artist_IsParsed(string fixture, string name, string? shuffle, string? radio)
    {
        var artist = YtParser.ParseArtist(Load(fixture), "UCtest");
        Assert.Equal(name, artist.Name);
        Assert.False(string.IsNullOrEmpty(artist.Subscribers));
        Assert.False(string.IsNullOrEmpty(artist.Thumbnail));
        Assert.Equal(5, artist.TopSongs.Count);
        Assert.All(artist.TopSongs, t => Assert.Equal(11, t.VideoId!.Length));
        Assert.StartsWith("OLAK5uy_", artist.SongsPlaylistId, StringComparison.Ordinal);
        if (shuffle is not null)
        {
            Assert.Equal(shuffle, artist.ShuffleId);
            Assert.Equal(radio, artist.RadioId);
        }

        var albums = Assert.Single(artist.Shelves, s => s.Title == "Albums");
        Assert.All(albums.Items, c => Assert.StartsWith("MPREb_", c.Id, StringComparison.Ordinal));
        Assert.Contains(artist.Shelves, s => s.Title == "Singles & EPs" && s.Items.All(c => c.Type == "single"));
        Assert.Contains(artist.Shelves, s => s.Title == "Fans might also like" && s.Items.All(c => c.Type == "artist" && c.Id.StartsWith("UC", StringComparison.Ordinal)));
    }

    [Fact]
    public void ChartPlaylist_IsParsed()
    {
        var (pl, _) = YtParser.ParsePlaylist(Load("2025_01_get_playlist_chart"), "OLAK5uy_mzYnlaHgFOvLaxqIPnnouEr-idiUn4NIM");
        Assert.Equal("Trending 20 Spain", pl.Title);
        Assert.Equal(20, pl.TrackCount);
        Assert.Equal(20, pl.Tracks.Count);
        Assert.All(pl.Tracks, t => Assert.NotEmpty(t.Artists));
    }

    [Fact]
    public void HeaderlessAlbumPlaylist_FallsBackToAlbumName()
    {
        var (pl, _) = YtParser.ParsePlaylist(Load("2025_12_get_playlist_audio"), "OLAK5uy_n0x1TMX8DL2eli2g_LysCSg-6Nq5YQa1g");
        Assert.Equal("Revival", pl.Title);
        Assert.Equal(19, pl.Tracks.Count);
        Assert.Equal("Eminem", pl.Author);
    }

    [Fact]
    public void ExplorePage_HasExpectedShelves()
    {
        var shelves = YtParser.ToShelves(YtParser.FindShelves(Load("2025_11_get_explore")));
        var releases = Assert.Single(shelves, s => s.Title == "New albums & singles");
        Assert.Equal(24, releases.Items.Count);
        Assert.All(releases.Items, c => Assert.Contains(c.Type, new[] { "album", "single" }));
        var moods = Assert.Single(shelves, s => s.Title == "Moods & genres");
        Assert.Equal(39, moods.Items.Count);
        Assert.All(moods.Items, c => Assert.False(string.IsNullOrEmpty(c.Params)));
        var trending = Assert.Single(shelves, s => s.Title == "Trending");
        Assert.All(trending.Items, c => Assert.NotNull(c.Track));
    }

    [Fact]
    public void ChartsPage_HasArtists()
    {
        var shelves = YtParser.ToShelves(YtParser.FindShelves(Load("2026_07_get_charts_us_albums_no_genres")));
        var artists = Assert.Single(shelves, s => s.Title == "Top artists");
        Assert.Equal(40, artists.Items.Count);
        Assert.Equal("YoungBoy Never Broke Again", artists.Items[0].Title);
    }
}
