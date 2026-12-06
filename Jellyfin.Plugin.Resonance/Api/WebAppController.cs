using System.Reflection;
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
        ["icon.png"] = "image/png",
        ["manifest.json"] = "application/manifest+json",
    };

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

        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Jellyfin.Plugin.Resonance.Web." + file);
        if (stream is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = file.EndsWith(".html", StringComparison.Ordinal) ? "no-cache" : "public, max-age=300";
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

        // these never change within a version
        Response.Headers.CacheControl = "public, max-age=604800";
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
