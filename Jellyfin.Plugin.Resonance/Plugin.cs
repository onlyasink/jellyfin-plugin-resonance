using System.Globalization;
using Jellyfin.Plugin.Resonance.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Resonance;

/// <summary>Resonance: a full music streaming experience for Jellyfin.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The name of the streaming channel. Changing it would orphan existing channel items.</summary>
    public const string ChannelName = "Resonance";

    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="applicationPaths">Application paths.</param>
    /// <param name="xmlSerializer">XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>Gets the current plugin instance.</summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Resonance";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("65373438-9a04-41f9-9ee3-7289005afc01");

    /// <inheritdoc />
    public override string Description => "Discover, stream and download music via YouTube Music; radio, mixes, playlist blending/sharing and Spotify/Apple Music/TXT imports.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        var ns = GetType().Namespace;
        return new[]
        {
            new PluginPageInfo
            {
                // Name is the page's address (configurationpage?name=Resonance), so it keeps the plugin's old name
                Name = "Resonance",
                DisplayName = "wave.form",
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", ns),
                EnableInMainMenu = true,
                MenuSection = "server",
                MenuIcon = "library_music",
            },
            new PluginPageInfo
            {
                Name = "ResonancePlayer",
                DisplayName = "wave.form player",
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Web.launcher.html", ns),
                EnableInMainMenu = true,
                MenuIcon = "graphic_eq",
            },
        };
    }
}
