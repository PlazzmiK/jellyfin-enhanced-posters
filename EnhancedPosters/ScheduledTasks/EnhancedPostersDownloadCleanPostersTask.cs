using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EnhancedPosters.Configuration;
using EnhancedPosters.Services;
using MediaBrowser.Model.Tasks;

namespace EnhancedPosters.ScheduledTasks;

/// <summary>
/// Scheduled task that re-downloads pristine, clean posters directly from remote providers (TMDb, TheTVDB, btttr.cc)
/// and writes them away as the original / backup files (and restores Jellyfin primary images to clean originals).
/// </summary>
public class EnhancedPostersDownloadCleanPostersTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly PosterProcessingService _processingService;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnhancedPostersDownloadCleanPostersTask"/> class.
    /// </summary>
    /// <param name="processingService">The poster processing service.</param>
    public EnhancedPostersDownloadCleanPostersTask(PosterProcessingService processingService)
    {
        _processingService = processingService;
    }

    /// <inheritdoc />
    public string Name => "Re-download Pristine Original Posters";

    /// <inheritdoc />
    public string Key => "EnhancedPostersDownloadCleanPosters";

    /// <inheritdoc />
    public string Description => "Re-downloads fresh, label-free posters from remote providers (TMDb, TheTVDB, btttr.cc) and saves them as the original / backup poster.";

    /// <inheritdoc />
    public string Category => Plugin.PluginName;

    /// <inheritdoc />
    public bool IsHidden => false;

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public bool IsLogged => true;

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        await _processingService.DownloadCleanOriginalsAsync(configuration, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return [];
    }
}
