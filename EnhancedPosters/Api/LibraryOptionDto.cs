namespace EnhancedPosters.Api;

/// <summary>
/// Represents a Jellyfin library selectable in plugin settings.
/// </summary>
public sealed class LibraryOptionDto
{
    /// <summary>Gets or sets the library folder ID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the library display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the collection type (e.g., movies, tvshows).</summary>
    public string CollectionType { get; set; } = string.Empty;
}
