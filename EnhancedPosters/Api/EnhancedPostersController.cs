using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net.Mime;
using EnhancedPosters.Configuration;
using EnhancedPosters.Drawing;
using EnhancedPosters.Metadata;
using EnhancedPosters.Models;
using EnhancedPosters.Services;
using EnhancedPosters.Storage;
using EnhancedPosters.Themes;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SkiaSharp;

namespace EnhancedPosters.Api;

/// <summary>
/// REST API endpoints powering the Enhanced Posters configuration UI (info, themes, libraries, and live SkiaSharp preview).
/// </summary>
[ApiController]
[Route("EnhancedPosters")]
[Authorize(Policy = Policies.RequiresElevation)]
public class EnhancedPostersController : ControllerBase
{
    private static readonly string[] DefaultPreviewBadgeKeys =
    [
        "4k", "1080p", "720p", "sd",
        "dv", "hdr", "hdr10", "hdr10plus", "hlg",
        "4kdv", "4khdr", "4kdvhdr",
        "atmos", "truehd", "truehd_atmos", "dtsx", "dtshd", "flac",
        "3d", "imax", "extended", "directorscut", "theatrical",
        "unrated", "specialedition", "remastered", "finalcut"
    ];

    private readonly ILibraryManager _libraryManager;
    private readonly ThemeAssetManager _themeManager;
    private readonly PosterBackupManager _backupManager;
    private readonly PosterProcessingService _processingService;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnhancedPostersController"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="themeManager">The theme asset manager.</param>
    /// <param name="backupManager">The poster backup manager.</param>
    /// <param name="processingService">The poster processing service.</param>
    public EnhancedPostersController(
        ILibraryManager libraryManager,
        ThemeAssetManager themeManager,
        PosterBackupManager backupManager,
        PosterProcessingService processingService)
    {
        _libraryManager = libraryManager;
        _themeManager = themeManager;
        _backupManager = backupManager;
        _processingService = processingService;
    }

    /// <summary>
    /// Returns plugin version, installed themes, Movie/TV libraries, and sample items for live preview.
    /// </summary>
    /// <returns>The <see cref="PluginInfoResponse"/> payload.</returns>
    [HttpGet("Info")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PluginInfoResponse> GetInfo()
    {
        var version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
        var themes = _themeManager.GetAvailableThemes();

        var libraries = new List<LibraryOptionDto>();
        foreach (var folder in _libraryManager.GetVirtualFolders())
        {
            var type = folder.CollectionType?.ToString() ?? string.Empty;
            if (!string.Equals(type, "movies", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(type, "tvshows", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(type))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(folder.ItemId))
            {
                libraries.Add(new LibraryOptionDto
                {
                    Id = folder.ItemId,
                    Name = folder.Name ?? "Unnamed Library",
                    CollectionType = string.IsNullOrEmpty(type) ? "mixed" : type
                });
            }
        }

        var allItems = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            Recursive = true
        });

        var sampleItems = allItems
            .OrderBy(_ => Random.Shared.Next())
            .Take(20)
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => new PreviewItemDto
            {
                Id = item.Id.ToString("N"),
                Name = item.Name ?? "Untitled",
                Year = item.ProductionYear,
                Type = item is Movie ? "Movie" : "Series"
            })
            .ToList();

        return Ok(new PluginInfoResponse
        {
            Version = version,
            Themes = themes,
            Libraries = libraries,
            SampleItems = sampleItems
        });
    }

    /// <summary>
    /// Returns base64 PNG thumbnails of the active theme's badges for the requested keys.
    /// </summary>
    /// <param name="theme">The theme folder name (defaults to "default").</param>
    /// <param name="keys">Optional comma-separated list of badge keys.</param>
    /// <returns>A dictionary mapping badge key to PNG data URI.</returns>
    [HttpGet("Badges")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<Dictionary<string, string>> GetThemeBadges(
        [FromQuery] string? theme = null,
        [FromQuery] string? keys = null)
    {
        var effectiveTheme = string.IsNullOrWhiteSpace(theme) ? "default" : theme.Trim();
        var keyList = string.IsNullOrWhiteSpace(keys)
            ? DefaultPreviewBadgeKeys
            : keys.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawKey in keyList)
        {
            var key = rawKey.ToLowerInvariant();
            if (result.ContainsKey(key))
            {
                continue;
            }

            var img = _themeManager.GetCachedBadgeImage(effectiveTheme, key, 44f, customBadgeDataUrl: null, transparentBg: true);
            if (img is null)
            {
                continue;
            }

            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            if (data is not null)
            {
                result[key] = "data:image/png;base64," + Convert.ToBase64String(data.ToArray());
            }
        }

        return Ok(result);
    }

    /// <summary>
    /// Renders a live SkiaSharp poster preview using the supplied unsaved configuration and optional library item ID.
    /// </summary>
    /// <param name="configuration">The preview configuration.</param>
    /// <param name="itemId">Optional Jellyfin item ID to preview with real artwork and metadata.</param>
    /// <returns>A composited JPEG preview image.</returns>
    [HttpPost("Preview")]
    [Produces(MediaTypeNames.Image.Jpeg)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult RenderPreview([FromBody] PluginConfiguration? configuration, [FromQuery] Guid? itemId = null)
    {
        var effectiveConfig = configuration ?? Plugin.Instance?.Configuration ?? new PluginConfiguration();

        Stream? sourceStream = null;
        ExtractedMediaInfo mediaInfo;

        try
        {
            if (itemId.HasValue && itemId.Value != Guid.Empty)
            {
                var item = _libraryManager.GetItemById(itemId.Value);
                if (item is not null)
                {
                    mediaInfo = _processingService.ExtractItemMediaInfo(item, effectiveConfig);
                    sourceStream = OpenItemPreviewPosterStream(item, effectiveConfig);
                }
                else
                {
                    mediaInfo = CreateSampleMediaInfo();
                }
            }
            else
            {
                mediaInfo = CreateSampleMediaInfo();
            }

            sourceStream ??= CreateStylizedSamplePosterStream();

            using (sourceStream)
            using (var composited = ImageCompositor.Composite(sourceStream, mediaInfo, effectiveConfig, _themeManager))
            {
                using var ms = new MemoryStream();
                composited.CopyTo(ms);
                return File(ms.ToArray(), MediaTypeNames.Image.Jpeg);
            }
        }
        catch
        {
            sourceStream?.Dispose();
            throw;
        }
    }

    private static ExtractedMediaInfo CreateSampleMediaInfo()
    {
        return new ExtractedMediaInfo(
            MediaResolution.Uhd4K,
            VideoHdrType.DolbyVision,
            AudioCodecType.DolbyAtmos,
            8.6f,
            EditionType.Imax,
            CustomEditionName: null,
            Is3D: true,
            HasHdrFallback: true,
            HasHdr10PlusFallback: false,
            HasTrueHdWithAtmos: true);
    }

    private static MemoryStream CreateStylizedSamplePosterStream()
    {
        const int width = 600;
        const int height = 900;

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;

        using var bgShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(width, height),
            [new SKColor(0x0F, 0x17, 0x2A), new SKColor(0x1E, 0x29, 0x3B), new SKColor(0x02, 0x06, 0x17)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var bgPaint = new SKPaint { Shader = bgShader };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var glowShader = SKShader.CreateRadialGradient(
            new SKPoint(width * 0.5f, height * 0.36f),
            width * 0.55f,
            [new SKColor(0x00, 0xA4, 0xDC, 0x44), new SKColor(0x00, 0xA4, 0xDC, 0x00)],
            [0f, 1f],
            SKShaderTileMode.Clamp);
        using var glowPaint = new SKPaint { Shader = glowShader };
        canvas.DrawRect(0, 0, width, height, glowPaint);

        using var titlePaint = new SKPaint
        {
            Color = new SKColor(0xFF, 0xFF, 0xFF, 0xCC),
            IsAntialias = true,
            TextSize = 42f,
            TextAlign = SKTextAlign.Center,
            Typeface = ThemeAssetManager.BoldTypeface
        };
        canvas.DrawText("SAMPLE POSTER", width / 2f, height * 0.44f, titlePaint);

        using var subPaint = new SKPaint
        {
            Color = new SKColor(0x94, 0xA3, 0xB8, 0xAA),
            IsAntialias = true,
            TextSize = 20f,
            TextAlign = SKTextAlign.Center,
            Typeface = ThemeAssetManager.BoldTypeface
        };
        canvas.DrawText("4K • DV HDR • TRUEHD ATMOS • IMAX • 3D", width / 2f, height * 0.50f, subPaint);

        canvas.Flush();

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        var ms = new MemoryStream();
        data.SaveTo(ms);
        ms.Position = 0;
        return ms;
    }

    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "File paths come from server-managed Jellyfin BaseItem records looked up by Guid, not user-supplied path strings.")]
    private FileStream? OpenItemPreviewPosterStream(BaseItem item, PluginConfiguration config)
    {
        var backupPath = _backupManager.GetBackupFilePath(item, config);
        if (System.IO.File.Exists(backupPath))
        {
            return new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        var primaryPath = item.GetImagePath(ImageType.Primary);
        if (!string.IsNullOrEmpty(primaryPath) && System.IO.File.Exists(primaryPath))
        {
            return new FileStream(primaryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        return null;
    }
}
