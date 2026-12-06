using System.Net;
using System.Net.Sockets;
using Jellyfin.Plugin.Resonance.Streaming;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

public class UpstreamTests
{
    private const string V4Url = "https://rr3---sn-abc.googlevideo.com/videoplayback?expire=1&ei=x&ip=203.0.113.7&id=o-1&itag=140&source=youtube&c=WEB_REMIX&sig=abc";
    private const string V6Url = "https://rr3---sn-abc.googlevideo.com/videoplayback?expire=1&ip=2001%3Adb8%3A%3A1&itag=251&c=TVHTML5&sig=abc";

    [Fact]
    public void IssuedFamily_ReadsIpParameter()
    {
        Assert.Equal(AddressFamily.InterNetwork, Upstream.IssuedFamily(new Uri(V4Url)));
        Assert.Equal(AddressFamily.InterNetworkV6, Upstream.IssuedFamily(new Uri(V6Url)));
        Assert.Null(Upstream.IssuedFamily(new Uri("https://example.com/a?b=c")));
    }

    [Fact]
    public void Describe_NamesClientFormatAndFamily()
    {
        Assert.Equal("client WEB_REMIX, format 140, issued to an IPv4 address", Upstream.Describe(V4Url));
        Assert.Equal("client TVHTML5, format 251, issued to an IPv6 address", Upstream.Describe(V6Url));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.Gone, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.PartialContent, false)]
    public void IsRefusal(HttpStatusCode status, bool expected)
    {
        Assert.Equal(expected, Upstream.IsRefusal(status));
    }

    [Fact]
    public void Classify_DescribedRefusal_PointsAtYtDlp()
    {
        var hint = StreamDiagnostics.Classify(
            "YouTube refused the stream: YouTube answered HTTP 403 Forbidden at byte 0 (" + Upstream.Describe(V4Url) + "). yt-dlp could not download it either: yt-dlp download failed: ERROR: unable to download video data: HTTP Error 403: Forbidden",
            cookiesUsed: false);
        Assert.Contains("403", hint, StringComparison.Ordinal);
    }
}
