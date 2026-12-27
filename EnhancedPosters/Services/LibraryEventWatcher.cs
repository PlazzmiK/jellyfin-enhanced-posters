using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using EnhancedPosters.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EnhancedPosters.Services;

/// <summary>
/// Watches Jellyfin library events and automatically enhances newly added or updated movies and series
/// after a short debounce delay when <see cref="PluginConfiguration.AutoEnhanceOnLibraryImport"/> is enabled.
/// </summary>
public sealed class LibraryEventWatcher : IHostedService, IDisposable
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly ILibraryManager _libraryManager;
    private readonly PosterProcessingService _processingService;
    private readonly ILogger<LibraryEventWatcher> _logger;
    private readonly ConcurrentDictionary<Guid, DateTime> _pendingItems = new();

    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryEventWatcher"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="processingService">The poster processing service.</param>
    /// <param name="logger">The logger.</param>
    public LibraryEventWatcher(
        ILibraryManager libraryManager,
        PosterProcessingService processingService,
        ILogger<LibraryEventWatcher> logger)
    {
        _libraryManager = libraryManager;
        _processingService = processingService;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;

        _cts = new CancellationTokenSource();
        _workerTask = RunWorkerLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        if (_workerTask is not null)
        {
            try
            {
                await _workerTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        _cts?.Cancel();
        _cts?.Dispose();
    }

    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null || !config.AutoEnhanceOnLibraryImport)
        {
            return;
        }

        var targetId = ResolveTargetItemId(e.Item);
        if (targetId == Guid.Empty)
        {
            return;
        }

        _pendingItems[targetId] = DateTime.UtcNow + DebounceDelay;
    }

    private static Guid ResolveTargetItemId(BaseItem? item)
    {
        return item switch
        {
            Movie movie => movie.Id,
            Series series => series.Id,
            Episode episode when episode.SeriesId != Guid.Empty => episode.SeriesId,
            _ => Guid.Empty
        };
    }

    private async Task RunWorkerLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            var config = Plugin.Instance?.Configuration;
            if (config is null || !config.AutoEnhanceOnLibraryImport)
            {
                _pendingItems.Clear();
                continue;
            }

            var now = DateTime.UtcNow;
            foreach (var entry in _pendingItems)
            {
                if (entry.Value > now)
                {
                    continue;
                }

                if (!_pendingItems.TryRemove(entry.Key, out _))
                {
                    continue;
                }

                var item = _libraryManager.GetItemById(entry.Key);
                if (item is null)
                {
                    continue;
                }

                try
                {
                    var updated = await _processingService.EnhanceSingleItemAsync(item, config, cancellationToken).ConfigureAwait(false);
                    if (updated)
                    {
                        _logger.LogInformation("Auto-enhanced poster for {ItemName} ({ItemId})", item.Name, item.Id);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Auto-enhance failed for {ItemName} ({ItemId})", item.Name, item.Id);
                }
            }
        }
    }
}
