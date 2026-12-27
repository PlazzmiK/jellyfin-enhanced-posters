using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EnhancedPosters.Configuration;
using EnhancedPosters.Services;
using MediaBrowser.Model.Tasks;

namespace EnhancedPosters.ScheduledTasks;

/// <summary>
/// Scheduled task that restores all movie and series posters back to their pristine original backups.
/// </summary>
public class EnhancedPostersRestoreTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly PosterProcessingService _processingService;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnhancedPostersRestoreTask"/> class.
    /// </summary>
    /// <param name="processingService">The poster processing service.</param>
    public EnhancedPostersRestoreTask(PosterProcessingService processingService)
    {
        _processingService = processingService;
    }

    /// <inheritdoc />
    public string Name => "Restore Original Posters";

    /// <inheritdoc />
    public string Key => "EnhancedPostersRestore";

    /// <inheritdoc />
    public string Description => "Restores all movie and series posters from their pristine original backups.";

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
        await _processingService.RestoreAllPostersAsync(configuration, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return [];
    }
}
