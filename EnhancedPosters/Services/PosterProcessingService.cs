using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EnhancedPosters.Configuration;
using EnhancedPosters.Drawing;
using EnhancedPosters.Metadata;
using EnhancedPosters.Storage;
using EnhancedPosters.Themes;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace EnhancedPosters.Services;

/// <summary>
/// Coordinates parallel poster enhancement, restoration, clean re-download, and snapshotting across Jellyfin libraries.
/// </summary>
public class PosterProcessingService
{
    private const int StampCheckpointInterval = 25;
    private const int MaxSeriesEpisodesToSample = 50;

    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly PosterBackupManager _backupManager;
    private readonly RenderStampTracker _stampTracker;
    private readonly ThemeAssetManager _themeManager;
    private readonly ILogger<PosterProcessingService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PosterProcessingService"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="backupManager">The poster backup manager.</param>
    /// <param name="stampTracker">The render stamp tracker.</param>
    /// <param name="themeManager">The theme asset manager.</param>
    /// <param name="logger">The logger.</param>
    public PosterProcessingService(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        PosterBackupManager backupManager,
        RenderStampTracker stampTracker,
        ThemeAssetManager themeManager,
        ILogger<PosterProcessingService> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _backupManager = backupManager;
        _stampTracker = stampTracker;
        _themeManager = themeManager;
        _logger = logger;
    }

    private enum ItemOutcome
    {
        Processed,
        Skipped,
        Failed
    }

    private static int MaxCompositingConcurrency => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>
    /// Enhances all movie and series posters in parallel with bounded concurrency and periodic stamp checkpointing.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="progress">Progress reporter (0-100).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The batch processing result.</returns>
    public async Task<BatchProcessingResult> UpdateAllPostersAsync(
        PluginConfiguration configuration,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(progress);

        var items = GetTargetItems(configuration);
        if (items.Count == 0)
        {
            _logger.LogInformation("No movies or shows found for Enhanced Posters update");
            progress.Report(100);
            return new BatchProcessingResult(0, 0, 0);
        }

        var configHash = configuration.ComputeConfigHash();
        var updatedCount = 0;
        var skippedCount = 0;
        var failedCount = 0;
        var completedCount = 0;

        _logger.LogInformation(
            "Scanning and enhancing posters for {ItemCount} items (concurrency: {Concurrency})",
            items.Count,
            MaxCompositingConcurrency);

        try
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxCompositingConcurrency,
                CancellationToken = cancellationToken
            };

            await Parallel.ForEachAsync(items, options, async (item, ct) =>
            {
                var outcome = await ProcessSingleItemAsync(item, configuration, configHash, ct).ConfigureAwait(false);
                switch (outcome)
                {
                    case ItemOutcome.Processed:
                        var currentUpdated = Interlocked.Increment(ref updatedCount);
                        if (currentUpdated % StampCheckpointInterval == 0)
                        {
                            _stampTracker.Save();
                        }

                        break;
                    case ItemOutcome.Skipped:
                        Interlocked.Increment(ref skippedCount);
                        break;
                    case ItemOutcome.Failed:
                        Interlocked.Increment(ref failedCount);
                        break;
                }

                var done = Interlocked.Increment(ref completedCount);
                progress.Report(done * 100D / items.Count);
            }).ConfigureAwait(false);
        }
        finally
        {
            _stampTracker.Save();
        }

        _logger.LogInformation(
            "Enhanced Posters update completed: {UpdatedCount} updated, {SkippedCount} skipped (unchanged), {FailedCount} failed",
            updatedCount,
            skippedCount,
            failedCount);

        return new BatchProcessingResult(updatedCount, skippedCount, failedCount);
    }

    /// <summary>
    /// Restores all movie and series posters from their pristine original backups.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="progress">Progress reporter (0-100).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The batch processing result.</returns>
    public async Task<BatchProcessingResult> RestoreAllPostersAsync(
        PluginConfiguration configuration,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(progress);

        var items = GetTargetItems(configuration);
        if (items.Count == 0)
        {
            progress.Report(100);
            return new BatchProcessingResult(0, 0, 0);
        }

        var restoredCount = 0;
        var skippedCount = 0;
        var failedCount = 0;
        var completedCount = 0;

        _logger.LogInformation("Restoring original posters for {ItemCount} items", items.Count);

        try
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = cancellationToken
            };

            await Parallel.ForEachAsync(items, options, async (item, ct) =>
            {
                var backupPath = _backupManager.GetBackupFilePath(item, configuration);
                if (File.Exists(backupPath))
                {
                    try
                    {
                        var mimeType = PosterBackupManager.GetMimeTypeForPath(backupPath);
                        var stream = new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        await using (stream.ConfigureAwait(false))
                        {
                            await _providerManager.SaveImage(item, stream, mimeType, ImageType.Primary, null, ct).ConfigureAwait(false);
                            await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
                        }

                        _stampTracker.ClearOutputImage(item.Id);
                        _stampTracker.ClearRender(item.Id);

                        var currentRestored = Interlocked.Increment(ref restoredCount);
                        if (currentRestored % StampCheckpointInterval == 0)
                        {
                            _stampTracker.Save();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to restore poster for {ItemName} ({ItemId})", item.Name, item.Id);
                        Interlocked.Increment(ref failedCount);
                    }
                }
                else
                {
                    Interlocked.Increment(ref skippedCount);
                }

                var done = Interlocked.Increment(ref completedCount);
                progress.Report(done * 100D / items.Count);
            }).ConfigureAwait(false);
        }
        finally
        {
            _stampTracker.Save();
        }

        _logger.LogInformation(
            "Restore complete: {RestoredCount} restored, {SkippedCount} skipped (no backup found), {FailedCount} failed",
            restoredCount,
            skippedCount,
            failedCount);

        return new BatchProcessingResult(restoredCount, skippedCount, failedCount);
    }

    /// <summary>
    /// Re-downloads clean pristine posters from remote providers and replaces both backups and primary images.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="progress">Progress reporter (0-100).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The batch processing result.</returns>
    public async Task<BatchProcessingResult> DownloadCleanOriginalsAsync(
        PluginConfiguration configuration,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(progress);

        var items = GetTargetItems(configuration);
        if (items.Count == 0)
        {
            _logger.LogInformation("No movies or shows found for clean poster download");
            progress.Report(100);
            return new BatchProcessingResult(0, 0, 0);
        }

        var downloadedCount = 0;
        var skippedCount = 0;
        var failedCount = 0;
        var completedCount = 0;

        _logger.LogInformation("Re-downloading pristine clean posters for {ItemCount} items", items.Count);

        try
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = cancellationToken
            };

            await Parallel.ForEachAsync(items, options, async (item, ct) =>
            {
                try
                {
                    var refreshed = await _backupManager.ForceRefreshPristineBackupAsync(item, configuration, ct).ConfigureAwait(false);
                    if (refreshed)
                    {
                        var backupPath = _backupManager.GetBackupFilePath(item, configuration);
                        if (File.Exists(backupPath))
                        {
                            var mimeType = PosterBackupManager.GetMimeTypeForPath(backupPath);
                            var stream = new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                            await using (stream.ConfigureAwait(false))
                            {
                                await _providerManager.SaveImage(item, stream, mimeType, ImageType.Primary, null, ct).ConfigureAwait(false);
                                await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
                            }
                        }

                        _stampTracker.ClearOutputImage(item.Id);
                        _stampTracker.ClearRender(item.Id);

                        var currentDownloaded = Interlocked.Increment(ref downloadedCount);
                        if (currentDownloaded % StampCheckpointInterval == 0)
                        {
                            _stampTracker.Save();
                        }
                    }
                    else
                    {
                        Interlocked.Increment(ref skippedCount);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to re-download pristine poster for {ItemName} ({ItemId})", item.Name, item.Id);
                    Interlocked.Increment(ref failedCount);
                }

                var done = Interlocked.Increment(ref completedCount);
                progress.Report(done * 100D / items.Count);
            }).ConfigureAwait(false);
        }
        finally
        {
            _stampTracker.Save();
        }

        _logger.LogInformation(
            "Re-download pristine original posters completed: {DownloadedCount} downloaded & saved as original, {SkippedCount} skipped/not found, {FailedCount} failed",
            downloadedCount,
            skippedCount,
            failedCount);

        return new BatchProcessingResult(downloadedCount, skippedCount, failedCount);
    }

    /// <summary>
    /// Snapshots all current primary posters as pristine backups.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="progress">Progress reporter (0-100).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The batch processing result.</returns>
    public async Task<BatchProcessingResult> SnapshotCurrentPostersAsync(
        PluginConfiguration configuration,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(progress);

        var items = GetTargetItems(configuration);
        if (items.Count == 0)
        {
            _logger.LogInformation("No movies or shows found to snapshot");
            progress.Report(100);
            return new BatchProcessingResult(0, 0, 0);
        }

        var snapshottedCount = 0;
        var skippedCount = 0;
        var failedCount = 0;
        var completedCount = 0;

        _logger.LogInformation("Snapshotting current posters as original backups for {ItemCount} items", items.Count);

        try
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = cancellationToken
            };

            await Parallel.ForEachAsync(items, options, async (item, ct) =>
            {
                try
                {
                    var success = await _backupManager.SnapshotCurrentAsBackupAsync(item, configuration, ct).ConfigureAwait(false);
                    if (success)
                    {
                        _stampTracker.ClearOutputImage(item.Id);
                        _stampTracker.ClearRender(item.Id);

                        var currentSnap = Interlocked.Increment(ref snapshottedCount);
                        if (currentSnap % StampCheckpointInterval == 0)
                        {
                            _stampTracker.Save();
                        }
                    }
                    else
                    {
                        Interlocked.Increment(ref skippedCount);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to snapshot current poster for {ItemName} ({ItemId})", item.Name, item.Id);
                    Interlocked.Increment(ref failedCount);
                }

                var done = Interlocked.Increment(ref completedCount);
                progress.Report(done * 100D / items.Count);
            }).ConfigureAwait(false);
        }
        finally
        {
            _stampTracker.Save();
        }

        _logger.LogInformation(
            "Snapshot current posters as originals completed: {SnapshottedCount} snapshotted as original, {SkippedCount} skipped, {FailedCount} failed",
            snapshottedCount,
            skippedCount,
            failedCount);

        return new BatchProcessingResult(snapshottedCount, skippedCount, failedCount);
    }

    /// <summary>
    /// Enhances a single movie or series item if it belongs to the enabled libraries and needs rendering.
    /// </summary>
    /// <param name="item">The library item.</param>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the item's poster was updated; otherwise false.</returns>
    public async Task<bool> EnhanceSingleItemAsync(
        BaseItem item,
        PluginConfiguration configuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!IsItemInEnabledLibraries(item, configuration))
        {
            return false;
        }

        var configHash = configuration.ComputeConfigHash();
        var outcome = await ProcessSingleItemAsync(item, configuration, configHash, cancellationToken).ConfigureAwait(false);
        if (outcome == ItemOutcome.Processed)
        {
            _stampTracker.Save();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Extracts media info for a movie or series (sampling child episodes for series).
    /// </summary>
    /// <param name="item">The library item.</param>
    /// <param name="configuration">The plugin configuration.</param>
    /// <returns>The extracted media information.</returns>
    public ExtractedMediaInfo ExtractItemMediaInfo(BaseItem item, PluginConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(configuration);

        if (item is Series series)
        {
            var episodes = _libraryManager.GetItemList(new InternalItemsQuery
            {
                AncestorIds = [series.Id],
                IncludeItemTypes = [BaseItemKind.Episode],
                Recursive = true,
                Limit = MaxSeriesEpisodesToSample
            });

            return MediaInfoExtractor.Extract(item, configuration.RatingSource, episodes);
        }

        return MediaInfoExtractor.Extract(item, configuration.RatingSource);
    }

    /// <summary>
    /// Checks whether an item belongs to the configured enabled libraries (or all libraries if none are filtered).
    /// </summary>
    /// <param name="item">The library item.</param>
    /// <param name="configuration">The plugin configuration.</param>
    /// <returns>True if the item should be processed; otherwise false.</returns>
    public bool IsItemInEnabledLibraries(BaseItem item, PluginConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(configuration);

        var enabledIds = ParseLibraryIds(configuration.EnabledLibraryIds);
        if (enabledIds.Length == 0)
        {
            return true;
        }

        var topParent = item.GetTopParent();
        if (topParent is not null && Array.IndexOf(enabledIds, topParent.Id) >= 0)
        {
            return true;
        }

        return false;
    }

    private static Guid[] ParseLibraryIds(Collection<string>? libraryIds)
    {
        if (libraryIds is null || libraryIds.Count == 0)
        {
            return [];
        }

        var parsed = new List<Guid>(libraryIds.Count);
        foreach (var raw in libraryIds)
        {
            if (Guid.TryParse(raw, out var id))
            {
                parsed.Add(id);
            }
        }

        return [.. parsed];
    }

    private IReadOnlyList<BaseItem> GetTargetItems(PluginConfiguration configuration)
    {
        var query = new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true
        };

        var enabledIds = ParseLibraryIds(configuration.EnabledLibraryIds);
        if (enabledIds.Length > 0)
        {
            query.AncestorIds = enabledIds;
        }

        return _libraryManager.GetItemList(query);
    }

    private async Task<ItemOutcome> ProcessSingleItemAsync(
        BaseItem item,
        PluginConfiguration configuration,
        string configHash,
        CancellationToken cancellationToken)
    {
        var mediaInfo = ExtractItemMediaInfo(item, configuration);
        var backupPath = _backupManager.GetBackupFilePath(item, configuration);
        var currentPrimaryPath = item.GetImagePath(ImageType.Primary);

        var isExternallyModified = _stampTracker.IsPrimaryImageExternallyModified(item.Id, currentPrimaryPath, backupPath);
        if (isExternallyModified)
        {
            _logger.LogInformation("Detected newly refreshed poster for {ItemName}. Updating pristine backup...", item.Name);
            await _backupManager.UpdateBackupFromCurrentPrimaryAsync(item, configuration, cancellationToken).ConfigureAwait(false);
            backupPath = _backupManager.GetBackupFilePath(item, configuration);
        }
        else if (!_stampTracker.NeedsReRender(item, mediaInfo, configuration, backupPath, configHash))
        {
            return ItemOutcome.Skipped;
        }

        try
        {
            var pristineStream = await _backupManager.GetPristinePosterStreamAsync(item, configuration, cancellationToken).ConfigureAwait(false);
            if (pristineStream is null)
            {
                return ItemOutcome.Skipped;
            }

            await using (pristineStream.ConfigureAwait(false))
            {
                using var compositedStream = ImageCompositor.Composite(pristineStream, mediaInfo, configuration, _themeManager);
                await _providerManager.SaveImage(
                    item,
                    compositedStream,
                    "image/jpeg",
                    ImageType.Primary,
                    null,
                    cancellationToken).ConfigureAwait(false);

                await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, cancellationToken).ConfigureAwait(false);
            }

            // Re-resolve backup path in case backup was saved to the fallback directory
            var resolvedBackupPath = _backupManager.GetBackupFilePath(item, configuration);
            var updatedPrimaryPath = item.GetImagePath(ImageType.Primary) ?? currentPrimaryPath;
            _stampTracker.RecordOutputImage(item.Id, updatedPrimaryPath);
            _stampTracker.RecordRender(item, mediaInfo, configuration, resolvedBackupPath, configHash);
            return ItemOutcome.Processed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enhance poster for {ItemName} ({ItemId})", item.Name, item.Id);
            return ItemOutcome.Failed;
        }
    }
}
