using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Resonance.Streaming;

/// <summary>Creates and validates signed, expiring URLs for the anonymous stream proxy endpoint.</summary>
public sealed class StreamUrlSigner
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IServerApplicationHost _appHost;

    /// <summary>Initializes a new instance of the <see cref="StreamUrlSigner"/> class.</summary>
    /// <param name="httpContextAccessor">HTTP context accessor.</param>
    /// <param name="appHost">Application host.</param>
    public StreamUrlSigner(IHttpContextAccessor httpContextAccessor, IServerApplicationHost appHost)
    {
        _httpContextAccessor = httpContextAccessor;
        _appHost = appHost;
    }

    private static byte[] Key
    {
        get
        {
            var plugin = Plugin.Instance!;
            if (string.IsNullOrEmpty(plugin.Configuration.StreamSigningKey))
            {
                plugin.Configuration.StreamSigningKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                plugin.SaveConfiguration();
            }

            return Encoding.UTF8.GetBytes(plugin.Configuration.StreamSigningKey);
        }
    }

    /// <summary>Returns the server-relative stream path with signature (no base url).</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="lifetime">Validity.</param>
    /// <returns>Relative URL (without leading slash).</returns>
    public string RelativeUrl(string videoId, TimeSpan? lifetime = null)
    {
        var exp = DateTimeOffset.UtcNow.Add(lifetime ?? TimeSpan.FromHours(24)).ToUnixTimeSeconds();
        var sig = Sign(videoId, exp);
        return $"Resonance/Stream/{videoId}?exp={exp.ToString(CultureInfo.InvariantCulture)}&sig={sig}";
    }

    /// <summary>Returns an absolute stream URL usable by any Jellyfin client and by the server's ffmpeg.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="ext">Container extension appended as a hint.</param>
    /// <returns>Absolute URL.</returns>
    public string AbsoluteUrl(string videoId, string? ext = null)
    {
        var rel = RelativeUrl(videoId, TimeSpan.FromHours(30));
        if (!string.IsNullOrEmpty(ext))
        {
            rel += "&container=" + ext;
        }

        return BaseUrl().TrimEnd('/') + "/" + rel;
    }

    /// <summary>Determines the base URL clients should use.</summary>
    /// <returns>Base URL.</returns>
    public string BaseUrl()
    {
        var cfg = Plugin.Instance!.Configuration.PublicBaseUrl;
        if (!string.IsNullOrWhiteSpace(cfg))
        {
            return cfg.TrimEnd('/');
        }

        var req = _httpContextAccessor.HttpContext?.Request;
        if (req is not null && req.Host.HasValue)
        {
            return $"{req.Scheme}://{req.Host}{req.PathBase}";
        }

        return _appHost.GetApiUrlForLocalAccess();
    }

    /// <summary>Validates a signature.</summary>
    /// <param name="videoId">Video id.</param>
    /// <param name="exp">Expiry (unix seconds).</param>
    /// <param name="sig">Signature.</param>
    /// <returns>True when valid and not expired.</returns>
    public bool Validate(string videoId, long exp, string? sig)
    {
        if (string.IsNullOrEmpty(sig) || DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp)
        {
            return false;
        }

        var expected = Sign(videoId, exp);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(sig));
    }

    private static string Sign(string videoId, long exp)
    {
        var data = Encoding.UTF8.GetBytes(videoId + "|" + exp.ToString(CultureInfo.InvariantCulture));
        var mac = HMACSHA256.HashData(Key, data);
        return Convert.ToHexString(mac, 0, 16).ToLowerInvariant();
    }
}
