using System.Collections.Generic;

namespace EnhancedPosters.Api;

/// <summary>
/// Metadata returned to the Enhanced Posters configuration UI on load.
/// </summary>
public sealed class PluginInfoResponse
{
    /// <summary>Gets or sets the plugin assembly version.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Gets or sets the discovered theme folder names.</summary>
    public IReadOnlyList<string> Themes { get; set; } = [];

    /// <summary>Gets or sets the available Jellyfin movie/series libraries.</summary>
    public IReadOnlyList<LibraryOptionDto> Libraries { get; set; } = [];

    /// <summary>Gets or sets sample movies and series available for live poster preview.</summary>
    public IReadOnlyList<PreviewItemDto> SampleItems { get; set; } = [];
}
