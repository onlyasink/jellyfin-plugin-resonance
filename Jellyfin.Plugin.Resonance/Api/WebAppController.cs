using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Resonance.Api;

/// <summary>Serves the Resonance web player (static files embedded in the plugin; contain no user data).</summary>
[AllowAnonymous]
public sealed class WebAppController : ResonanceControllerBase
{
    private static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["app.css"] = "text/css; charset=utf-8",
        ["views.js"] = "text/javascript; charset=utf-8",
        ["stats.js"] = "text/javascript; charset=utf-8",
        ["icon.png"] = "image/png",
        ["manifest.json"] = "application/manifest+json",
    };

    /// <summary>
    /// Identifies this build of the plugin. The page asks for its scripts and styles with it (app.js?v=…), so every
    /// update is fetched fresh instead of a browser or proxy serving the previous version's files from its cache.
    /// </summary>
    public static readonly string BuildTag = typeof(WebAppController).Assembly.ManifestModule.ModuleVersionId.ToString("N")[..12];

    private static readonly Lazy<string> IndexHtml = new(() => VersionAssetUrls(ReadResource("index.html") ?? string.Empty, BuildTag));

    /// <summary>Adds the build tag to the page's own script and stylesheet URLs.</summary>
    /// <param name="html">index.html.</param>
    /// <param name="tag">Build tag.</param>
    /// <returns>The page with versioned asset URLs.</returns>
    public static string VersionAssetUrls(string html, string tag)
        => Regex.Replace(html, "(href|src)=\"(app\\.css|app\\.js|views\\.js|stats\\.js|manifest\\.json)\"", m => $"{m.Groups[1].Value}=\"{m.Groups[2].Value}?v={tag}\"");

    private static string? ReadResource(string file)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Jellyfin.Plugin.Resonance.Web." + file);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The web app entry point.</summary>
    /// <returns>index.html.</returns>
    [HttpGet("App")]
    public IActionResult Index()
    {
        // ensure relative asset URLs resolve below /Resonance/App/
        if (!Request.Path.Value!.EndsWith('/'))
        {
            return Redirect(Request.PathBase + Request.Path + "/" + Request.QueryString);
        }

        return Asset("index.html");
    }

    /// <summary>A web app asset.</summary>
    /// <param name="file">File name.</param>
    /// <returns>The file.</returns>
    [HttpGet("App/{file}")]
    public IActionResult Asset([FromRoute] string file)
    {
        if (!Files.TryGetValue(file, out var mime))
        {
            return NotFound();
        }

        if (file.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            Response.Headers.CacheControl = "no-cache";
            return Content(IndexHtml.Value, mime);
        }

        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Jellyfin.Plugin.Resonance.Web." + file);
        if (stream is null)
        {
            return NotFound();
        }

        // a URL carrying this build's tag never changes; anything else is checked again each time
        Response.Headers.CacheControl = Request.Query["v"] == BuildTag ? "public, max-age=31536000, immutable" : "no-cache";
        return File(stream, mime);
    }

    /// <summary>A font or wallpaper bundled with the web app.</summary>
    /// <param name="folder">fonts or wallpapers.</param>
    /// <param name="file">File name.</param>
    /// <returns>The file.</returns>
    [HttpGet("App/{folder}/{file}")]
    public IActionResult BundledAsset([FromRoute] string folder, [FromRoute] string file)
    {
        var mime = BundledMime(folder, file);
        if (mime is null)
        {
            return NotFound();
        }

        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Jellyfin.Plugin.Resonance.Web.{folder}.{file}");
        if (stream is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=86400";
        return File(stream, mime);
    }

    /// <summary>The content type of a bundled file, or null if the name isn't one the web app ships.</summary>
    /// <param name="folder">Folder.</param>
    /// <param name="file">File name.</param>
    /// <returns>The content type, or null.</returns>
    public static string? BundledMime(string folder, string file)
    {
        if (string.IsNullOrEmpty(file) || file.Length > 64 || file.StartsWith('.') || !file.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            return null;
        }

        var ext = Path.GetExtension(file).ToLowerInvariant();
        return (folder, ext) switch
        {
            ("fonts", ".woff2") => "font/woff2",
            ("fonts", ".txt") => "text/plain; charset=utf-8",
            ("wallpapers", ".jpg") => "image/jpeg",
            _ => null,
        };
    }
}
