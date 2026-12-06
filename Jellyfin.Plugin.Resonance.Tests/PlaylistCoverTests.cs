using Jellyfin.Plugin.Resonance.Playlists;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

public class PlaylistCoverTests
{
    [Theory]
    [InlineData("https://lh3.googleusercontent.com/abc=w544-h544-l90-rj", true)]
    [InlineData("https://yt3.ggpht.com/abc=s544", true)]
    [InlineData("https://i.ytimg.com/vi/abc/hqdefault.jpg", true)]
    [InlineData("http://i.ytimg.com/vi/abc/hqdefault.jpg", false)]
    [InlineData("https://googleusercontent.com.evil.example/x.jpg", false)]
    [InlineData("https://evil-ytimg.com/x.jpg", false)]
    [InlineData("https://127.0.0.1/x.jpg", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyYouTubeMusicArtworkIsFetched(string? url, bool expected)
        => Assert.Equal(expected, PlaylistService.IsArtworkHost(url));
}
