using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EnhancedPosters.Configuration;
using EnhancedPosters.Services;
using MediaBrowser.Model.Tasks;

namespace EnhancedPosters.ScheduledTasks;

/// <summary>
/// Scheduled task that snapshots the current primary posters set in Jellyfin and establishes them as the pristine originals / backups.
/// </summary>
public class EnhancedPostersSnapshotCurrentTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly PosterProcessingService _processingService;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnhancedPostersSnapshotCurrentTask"/> class.
    /// </summary>
    /// <param name="processingService">The poster processing service.</param>
    public EnhancedPostersSnapshotCurrentTask(PosterProcessingService processingService)
    {
        _processingService = processingService;
    }

    /// <inheritdoc />
    public string Name => "Snapshot Current Posters as Originals";

    /// <inheritdoc />
    public string Key => "EnhancedPostersSnapshotCurrent";

    /// <inheritdoc />
    public string Description => "Copies all current Jellyfin primary posters and saves them as the original / backup files (poster-original.jpg).";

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
        await _processingService.SnapshotCurrentPostersAsync(configuration, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return [];
    }
}
