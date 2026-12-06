using Jellyfin.Plugin.Resonance.Streaming;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Resonance.Tasks;

/// <summary>Keeps yt-dlp up to date (YouTube changes frequently break older versions).</summary>
public sealed class UpdateYtDlpTask : IScheduledTask
{
    private readonly YtDlpService _ytDlp;
    private readonly ILogger<UpdateYtDlpTask> _logger;

    /// <summary>Initializes a new instance of the <see cref="UpdateYtDlpTask"/> class.</summary>
    /// <param name="ytDlp">yt-dlp.</param>
    /// <param name="logger">Logger.</param>
    public UpdateYtDlpTask(YtDlpService ytDlp, ILogger<UpdateYtDlpTask> logger)
    {
        _ytDlp = ytDlp;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Update yt-dlp";

    /// <inheritdoc />
    public string Key => "ResonanceUpdateYtDlp";

    /// <inheritdoc />
    public string Description => "Installs or updates yt-dlp, used by Resonance to stream and download music.";

    /// <inheritdoc />
    public string Category => "Resonance";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (!cfg.AutoUpdateYtDlp && !string.IsNullOrWhiteSpace(cfg.YtDlpPath))
        {
            _logger.LogInformation("yt-dlp auto update is disabled");
            return;
        }

        progress.Report(10);
        await _ytDlp.InstallOrUpdateAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger };
        yield return new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(24).Ticks };
    }
}
