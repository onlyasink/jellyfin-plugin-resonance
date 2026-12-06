using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Resonance.Streaming;

/// <summary>Fetching audio from YouTube's servers (googlevideo.com).</summary>
public static class Upstream
{
    /// <summary>The named HTTP client used for upstream audio.</summary>
    public const string HttpClientName = "ResonanceStream";

    /// <summary>Gets a value indicating whether a status means YouTube refused the URL rather than failed.</summary>
    /// <param name="status">HTTP status.</param>
    /// <returns>True for 401, 403, 404 and 410.</returns>
    public static bool IsRefusal(HttpStatusCode status)
        => status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone;

    /// <summary>Creates a request for a resolved stream, with yt-dlp's headers and an optional byte range.</summary>
    /// <param name="rs">The resolved stream.</param>
    /// <param name="from">First byte.</param>
    /// <param name="to">Last byte.</param>
    /// <returns>The request.</returns>
    public static HttpRequestMessage NewRequest(ResolvedStream rs, long? from, long? to)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, rs.Url);
        foreach (var (k, v) in rs.Headers)
        {
            if (!k.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.TryAddWithoutValidation(k, v);
            }
        }

        if (from is not null)
        {
            req.Headers.Range = new RangeHeaderValue(from, to);
        }

        return req;
    }

    /// <summary>Asks for the first byte, to learn the total size and whether YouTube accepts the URL.</summary>
    /// <param name="client">HTTP client.</param>
    /// <param name="rs">The resolved stream.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The size if known, and the status YouTube answered.</returns>
    public static async Task<(long? Size, HttpStatusCode Status)> ProbeAsync(HttpClient client, ResolvedStream rs, CancellationToken ct)
    {
        using var req = NewRequest(rs, 0, 0);
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return (null, resp.StatusCode);
        }

        var size = resp.Content.Headers.ContentRange?.Length ?? (resp.StatusCode == HttpStatusCode.OK ? resp.Content.Headers.ContentLength : null);
        return (size, resp.StatusCode);
    }

    /// <summary>Gets the address family a googlevideo URL was issued for, from its <c>ip</c> parameter.</summary>
    /// <param name="url">The stream URL.</param>
    /// <returns>The family, or null when the URL doesn't say.</returns>
    public static AddressFamily? IssuedFamily(Uri? url)
    {
        var ip = QueryValue(url?.Query, "ip");
        return ip is not null && IPAddress.TryParse(ip, out var addr) ? addr.AddressFamily : null;
    }

    /// <summary>Describes a stream URL for diagnostics: the YouTube client, format and IP family it was issued for.</summary>
    /// <param name="url">The stream URL.</param>
    /// <returns>For example "client WEB_REMIX, format 140, issued to an IPv6 address".</returns>
    public static string Describe(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return "unknown URL";
        }

        var parts = new List<string>();
        if (QueryValue(uri.Query, "c") is { } c)
        {
            parts.Add("client " + c);
        }

        if (QueryValue(uri.Query, "itag") is { } itag)
        {
            parts.Add("format " + itag);
        }

        parts.Add(IssuedFamily(uri) switch
        {
            AddressFamily.InterNetwork => "issued to an IPv4 address",
            AddressFamily.InterNetworkV6 => "issued to an IPv6 address",
            _ => "no IP in URL",
        });
        return string.Join(", ", parts);
    }

    /// <summary>
    /// Opens connections on the same IP family (IPv4 or IPv6) that the stream URL was issued for.
    /// YouTube ties each stream URL to the address that asked for it, so fetching an IPv4-issued URL
    /// over IPv6 (or the reverse) is refused with 403.
    /// </summary>
    /// <param name="context">Connection context.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The connected stream.</returns>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
        var want = IssuedFamily(context.InitialRequestMessage.RequestUri);
        var ordered = want is null ? addresses : addresses.OrderBy(a => a.AddressFamily == want ? 0 : 1).ToArray();

        Exception? last = null;
        foreach (var address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
        }

        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>Creates the handler for <see cref="HttpClientName"/>.</summary>
    /// <returns>The handler.</returns>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        ConnectCallback = ConnectAsync,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AllowAutoRedirect = true,
    };

    private static string? QueryValue(string? query, string name)
    {
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        var m = Regex.Match(query, "[?&]" + Regex.Escape(name) + "=([^&]*)");
        return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null;
    }
}
