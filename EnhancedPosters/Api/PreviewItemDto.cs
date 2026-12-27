namespace EnhancedPosters.Api;

/// <summary>
/// Represents a library item selectable for live poster preview.
/// </summary>
public sealed class PreviewItemDto
{
    /// <summary>Gets or sets the item ID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the item title.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the release year, if known.</summary>
    public int? Year { get; set; }

    /// <summary>Gets or sets the item kind (Movie or Series).</summary>
    public string Type { get; set; } = string.Empty;
}
