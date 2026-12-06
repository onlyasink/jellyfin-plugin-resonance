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
}
