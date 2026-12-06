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
}
