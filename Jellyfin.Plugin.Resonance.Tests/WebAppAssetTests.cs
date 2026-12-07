using Jellyfin.Plugin.Resonance.Api;
using Xunit;

namespace Jellyfin.Plugin.Resonance.Tests;

public class WebAppAssetTests
{
    [Theory]
    [InlineData("fonts", "selawik-400.woff2", "font/woff2")]
    [InlineData("fonts", "LICENSE.txt", "text/plain; charset=utf-8")]
    [InlineData("wallpapers", "skyline-3.jpg", "image/jpeg")]
    [InlineData("wallpapers", "skyline-3.woff2", null)]
    [InlineData("fonts", "../app.js", null)]
    [InlineData("fonts", "..", null)]
    [InlineData("Configuration", "configPage.html", null)]
    [InlineData("fonts", "a b.woff2", null)]
    [InlineData("fonts", "", null)]
    public void OnlyBundledFontsAndWallpapersAreServed(string folder, string file, string? expected)
        => Assert.Equal(expected, WebAppController.BundledMime(folder, file));

    [Theory]
    [InlineData("fonts.selawik-400.woff2")]
    [InlineData("fonts.cascadia-code-latin-wght-italic.woff2")]
    [InlineData("fonts.google-sans-code-italic.woff2")]
    [InlineData("fonts.LICENSE.txt")]
    [InlineData("wallpapers.skyline-1.jpg")]
    [InlineData("wallpapers.skyline-7.jpg")]
    public void BundledFilesAreEmbedded(string name)
    {
        using var s = typeof(WebAppController).Assembly.GetManifestResourceStream("Jellyfin.Plugin.Resonance.Web." + name);
        Assert.NotNull(s);
    }

    [Fact]
    public void PageAsksForThisBuildsScriptsAndStyles()
    {
        var html = "<link rel=\"stylesheet\" href=\"app.css\"><link rel=\"manifest\" href=\"manifest.json\"><script src=\"app.js\"></script><script src=\"views.js\"></script><img src=\"icon.png\">";
        var result = WebAppController.VersionAssetUrls(html, "abc123");
        Assert.Contains("href=\"app.css?v=abc123\"", result, StringComparison.Ordinal);
        Assert.Contains("src=\"app.js?v=abc123\"", result, StringComparison.Ordinal);
        Assert.Contains("src=\"views.js?v=abc123\"", result, StringComparison.Ordinal);
        Assert.Contains("href=\"manifest.json?v=abc123\"", result, StringComparison.Ordinal);
        Assert.Contains("src=\"icon.png\"", result, StringComparison.Ordinal);
        Assert.Matches("^[0-9a-f]{12}$", WebAppController.BuildTag);
    }

    [Fact]
    public void ShippedPageReferencesEveryVersionedAsset()
    {
        using var s = typeof(WebAppController).Assembly.GetManifestResourceStream("Jellyfin.Plugin.Resonance.Web.index.html");
        using var r = new System.IO.StreamReader(s!);
        var result = WebAppController.VersionAssetUrls(r.ReadToEnd(), "t");
        foreach (var f in new[] { "app.css", "app.js", "views.js", "stats.js" })
        {
            Assert.Contains(f + "?v=t", result, StringComparison.Ordinal);
        }
    }
}
