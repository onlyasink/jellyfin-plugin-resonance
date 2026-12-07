using Jellyfin.Plugin.Resonance.Data;
using Jellyfin.Plugin.Resonance.Discovery;
using Jellyfin.Plugin.Resonance.Downloads;
using Jellyfin.Plugin.Resonance.Import;
using Jellyfin.Plugin.Resonance.Library;
using Jellyfin.Plugin.Resonance.Playlists;
using Jellyfin.Plugin.Resonance.Scrobbling;
using Jellyfin.Plugin.Resonance.Streaming;
using Jellyfin.Plugin.Resonance.YouTubeMusic;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Resonance;

/// <summary>Registers Resonance services with Jellyfin's DI container.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHttpClient();
        serviceCollection.AddHttpClient(Upstream.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(Upstream.CreateHandler);
        serviceCollection.AddMemoryCache();
        serviceCollection.AddHttpContextAccessor();

        serviceCollection.AddSingleton<YtMusicClient>();
        serviceCollection.AddSingleton<YtDlpService>();
        serviceCollection.AddSingleton<StreamUrlSigner>();
        serviceCollection.AddSingleton<UserDataStore>();
        serviceCollection.AddSingleton<LocalLibraryService>();
        serviceCollection.AddSingleton<StreamingLibraryService>();
        serviceCollection.AddSingleton<LyricsService>();
        serviceCollection.AddSingleton<RecommendationService>();
        serviceCollection.AddSingleton<RadioService>();
        serviceCollection.AddSingleton<PlaylistService>();
        serviceCollection.AddSingleton<TrackMatcher>();
        serviceCollection.AddSingleton<ImportSourceReader>();
        serviceCollection.AddSingleton<ImportService>();
        serviceCollection.AddSingleton<DownloadService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<DownloadService>());
        serviceCollection.AddSingleton<ScrobbleStore>();
        serviceCollection.AddHostedService<JellyfinPlaybackRecorder>();
        // Jellyfin's ChannelManager receives IEnumerable<IChannel> from DI. TryAddEnumerable avoids a
        // duplicate registration should the host also auto-register exported channel types.
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Singleton<IChannel, ResonanceChannel>());
    }
}
