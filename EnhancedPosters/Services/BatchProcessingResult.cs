namespace EnhancedPosters.Services;

/// <summary>
/// Summary of a batch poster operation.
/// </summary>
/// <param name="Processed">Number of items successfully updated/restored/downloaded/snapshotted.</param>
/// <param name="Skipped">Number of items skipped (unchanged or missing source).</param>
/// <param name="Failed">Number of items that failed with an error.</param>
public readonly record struct BatchProcessingResult(int Processed, int Skipped, int Failed);
