using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EnhancedPosters.Configuration;
using EnhancedPosters.Services;
using MediaBrowser.Model.Tasks;

namespace EnhancedPosters.ScheduledTasks;

/// <summary>
/// Scheduled task that non-destructively overlays media info badges and dynamic rating pills on posters.
/// </summary>
public class EnhancedPostersUpdateTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly PosterProcessingService _processingService;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnhancedPostersUpdateTask"/> class.
    /// </summary>
    /// <param name="processingService">The poster processing service.</param>
    public EnhancedPostersUpdateTask(PosterProcessingService processingService)
    {
        _processingService = processingService;
    }

    /// <inheritdoc />
    public string Name => "Update Enhanced Posters";

    /// <inheritdoc />
    public string Key => "EnhancedPostersUpdate";

    /// <inheritdoc />
    public string Description => "Non-destructively enhances movie and series posters with media badges and dynamic rating pills.";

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
        await _processingService.UpdateAllPostersAsync(configuration, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return [];
    }
}
