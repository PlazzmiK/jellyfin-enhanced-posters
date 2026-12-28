using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Common.Configuration;
using SkiaSharp;

namespace EnhancedPosters.Themes;

/// <summary>
/// Manages badge assets, custom theme folders, in-memory badge caching, and vector badge rendering.
/// </summary>
public sealed class ThemeAssetManager : IDisposable
{
    private const int MaxCacheEntries = 512;

    private static readonly SKColor[] HdrGradientColors =
    [
        new SKColor(0xFF, 0xCC, 0x00),
        new SKColor(0xFF, 0x77, 0x00),
        new SKColor(0xFF, 0x33, 0x00)
    ];

    private static readonly float[] HdrGradientPositions = [0.0f, 0.5f, 1.0f];

    private static readonly string[] PreferredFontFamilies =
    [
        "Arial",
        "DejaVu Sans",
        "Liberation Sans",
        "Noto Sans",
        "Segoe UI",
        "Helvetica Neue"
    ];

    private static readonly Lazy<SKTypeface> SharedBoldTypeface = new(ResolveBoldTypeface);

    private readonly IApplicationPaths _applicationPaths;
    private readonly ConcurrentDictionary<string, SKImage> _badgeCache = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThemeAssetManager"/> class.
    /// </summary>
    /// <param name="applicationPaths">The Jellyfin application paths.</param>
    public ThemeAssetManager(IApplicationPaths applicationPaths)
    {
        _applicationPaths = applicationPaths;
        EnsureThemesDirectory();
    }

    /// <summary>
    /// Gets a shared, thread-safe bold sans-serif typeface with cross-platform Linux/Docker fallbacks.
    /// Do not dispose this instance.
    /// </summary>
    public static SKTypeface BoldTypeface => SharedBoldTypeface.Value;

    /// <summary>
    /// Gets the base path for Enhanced Posters themes.
    /// </summary>
    public string ThemesDirectory
    {
        get
        {
            var newDir = Path.Combine(_applicationPaths.PluginConfigurationsPath, "EnhancedPosters", "themes");
            var oldDir = Path.Combine(_applicationPaths.PluginConfigurationsPath, "PostersEnhanced", "themes");
            if (!Directory.Exists(newDir) && Directory.Exists(oldDir))
            {
                return oldDir;
            }

            return newDir;
        }
    }

    /// <summary>
    /// Ensures default directories exist.
    /// </summary>
    public void EnsureThemesDirectory()
    {
        try
        {
            var defaultThemeBadges = Path.Combine(ThemesDirectory, "default", "badges");
            if (!Directory.Exists(defaultThemeBadges))
            {
                Directory.CreateDirectory(defaultThemeBadges);
            }
        }
        catch
        {
            // Ignore directory creation errors if permissions are restricted
        }
    }

    /// <summary>
    /// Discovers installed theme folder names under <see cref="ThemesDirectory"/>.
    /// Always includes "default".
    /// </summary>
    /// <returns>A sorted list of available theme names.</returns>
    public IReadOnlyList<string> GetAvailableThemes()
    {
        var themes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "default" };
        try
        {
            if (Directory.Exists(ThemesDirectory))
            {
                foreach (var dir in Directory.GetDirectories(ThemesDirectory))
                {
                    var name = Path.GetFileName(dir);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        themes.Add(name);
                    }
                }
            }
        }
        catch
        {
            // Ignore directory enumeration errors
        }

        return new List<string>(themes);
    }

    /// <summary>
    /// Returns a cached, immutable <see cref="SKImage"/> for the requested badge.
    /// Callers must NOT dispose the returned image; it is owned by the cache and safe for concurrent drawing.
    /// </summary>
    /// <param name="theme">The theme name.</param>
    /// <param name="badgeKey">The badge key.</param>
    /// <param name="targetHeight">The desired badge height in pixels.</param>
    /// <param name="customBadgeDataUrl">Optional Base64 data URI uploaded by the user.</param>
    /// <param name="transparentBg">Whether to render vector fallback with a transparent background.</param>
    /// <returns>A cached <see cref="SKImage"/>, or null if rendering failed.</returns>
    public SKImage? GetCachedBadgeImage(
        string theme,
        string badgeKey,
        float targetHeight,
        string? customBadgeDataUrl = null,
        bool transparentBg = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var roundedHeight = Math.Max(14, (int)Math.Round(targetHeight));
        var customHash = string.IsNullOrWhiteSpace(customBadgeDataUrl)
            ? string.Empty
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(customBadgeDataUrl)));

        var diskPath = FindDiskBadgePath(theme, badgeKey);
        var diskStamp = diskPath is not null ? GetSafeLastWriteTicks(diskPath) : 0L;

        var cacheKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{theme}|{badgeKey.ToLowerInvariant()}|{roundedHeight}|{(transparentBg ? 1 : 0)}|{customHash}|{diskStamp}");

        if (_badgeCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        if (_badgeCache.Count >= MaxCacheEntries)
        {
            ClearCache();
        }

        using var bitmap = RenderBadgeBitmap(diskPath, badgeKey, roundedHeight, customBadgeDataUrl, transparentBg);
        if (bitmap is null)
        {
            return null;
        }

        var image = SKImage.FromBitmap(bitmap);
        if (image is null)
        {
            return null;
        }

        var stored = _badgeCache.GetOrAdd(cacheKey, image);
        if (!ReferenceEquals(stored, image))
        {
            image.Dispose();
        }

        return stored;
    }

    /// <summary>
    /// Loads a badge image for the specified key and theme, or generates a crisp vector fallback if not present on disk.
    /// Callers own and must dispose the returned <see cref="SKBitmap"/>.
    /// </summary>
    /// <param name="theme">The theme name.</param>
    /// <param name="badgeKey">The badge key (e.g., "4k", "dv", "hdr", "atmos", "3d", "imax").</param>
    /// <param name="targetHeight">The desired badge height for scaling.</param>
    /// <param name="customBadgeDataUrl">Optional Base64 data URI uploaded by the user.</param>
    /// <param name="transparentBg">Whether to render badge with a transparent background (for use inside unified pill).</param>
    /// <returns>An SKBitmap representing the badge, or null.</returns>
    public SKBitmap? GetBadge(
        string theme,
        string badgeKey,
        float targetHeight,
        string? customBadgeDataUrl = null,
        bool transparentBg = false)
    {
        var cachedImage = GetCachedBadgeImage(theme, badgeKey, targetHeight, customBadgeDataUrl, transparentBg);
        return cachedImage is not null ? SKBitmap.FromImage(cachedImage) : null;
    }

    /// <summary>
    /// Clears all cached badge images and disposes their native resources.
    /// </summary>
    public void ClearCache()
    {
        var keys = new List<string>(_badgeCache.Keys);
        foreach (var key in keys)
        {
            if (_badgeCache.TryRemove(key, out var img))
            {
                img.Dispose();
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
        ClearCache();
    }

    /// <summary>
    /// Generates a vector badge with anti-aliasing and styling.
    /// </summary>
    /// <param name="badgeKey">The badge identifier.</param>
    /// <param name="targetHeight">The height of the badge in pixels.</param>
    /// <param name="transparentBg">Whether to omit individual capsule backgrounds (for unified pill).</param>
    /// <returns>A rendered SKBitmap.</returns>
    public static SKBitmap GenerateVectorBadge(string badgeKey, float targetHeight, bool transparentBg = false)
    {
        var height = (int)Math.Max(16, targetHeight);

        return badgeKey.ToLowerInvariant() switch
        {
            "4k" => Render4KBadge(height),
            "1080p" => RenderTextBadge("1080p", height, SKColors.White, transparentBg ? null : new SKColor(0x33, 0x33, 0x33, 0xCC)),
            "720p" => RenderTextBadge("720p", height, SKColors.White, transparentBg ? null : new SKColor(0x33, 0x33, 0x33, 0xCC)),
            "sd" => RenderTextBadge("SD", height, SKColors.White, transparentBg ? null : new SKColor(0x33, 0x33, 0x33, 0xCC)),
            "dv" => RenderDolbyVisionBadge(height, transparentBg),
            "hdr" => RenderHdrBadge(height),
            "hdr10" => RenderTextBadge("HDR10", height, new SKColor(0x38, 0xBD, 0xF8), transparentBg ? null : new SKColor(0x0F, 0x17, 0x2A, 0xCC)),
            "hdr10plus" => RenderTextBadge("HDR10+", height, new SKColor(0x38, 0xBD, 0xF8), transparentBg ? null : new SKColor(0x0F, 0x17, 0x2A, 0xCC)),
            "hlg" => RenderTextBadge("HLG", height, SKColors.White, transparentBg ? null : new SKColor(0x37, 0x41, 0x51, 0xCC)),
            "atmos" => RenderTextBadge("ATMOS", height, SKColors.White, transparentBg ? null : new SKColor(0x11, 0x18, 0x27, 0xCC)),
            "dtsx" => RenderTextBadge("DTS:X", height, new SKColor(0xF9, 0x73, 0x16), transparentBg ? null : new SKColor(0x18, 0x18, 0x1B, 0xCC)),
            "truehd" => RenderTextBadge("TrueHD", height, SKColors.White, transparentBg ? null : new SKColor(0x1E, 0x29, 0x3B, 0xCC)),
            "dtshd" => RenderTextBadge("DTS-HD", height, new SKColor(0xFB, 0x92, 0x3C), transparentBg ? null : new SKColor(0x18, 0x18, 0x1B, 0xCC)),
            "flac" => RenderTextBadge("FLAC", height, SKColors.White, transparentBg ? null : new SKColor(0x18, 0x18, 0x1B, 0xCC)),
            "3d" => Render3DBadge(height),
            "imax" => RenderTextBadge("IMAX", height, new SKColor(0x00, 0xA4, 0xE4), transparentBg ? null : new SKColor(0x00, 0x20, 0x40, 0xCC)),
            "extended" => RenderTextBadge("EXTENDED", height, SKColors.White, transparentBg ? null : new SKColor(0x33, 0x33, 0x33, 0xCC)),
            "directorscut" => RenderTextBadge("DIRECTOR'S CUT", height, new SKColor(0xF5, 0xC5, 0x18), transparentBg ? null : new SKColor(0x22, 0x1E, 0x10, 0xCC)),
            "theatrical" => RenderTextBadge("THEATRICAL", height, SKColors.White, transparentBg ? null : new SKColor(0x33, 0x33, 0x33, 0xCC)),
            "unrated" => RenderTextBadge("UNRATED", height, new SKColor(0xE2, 0x31, 0x33), transparentBg ? null : new SKColor(0x33, 0x10, 0x10, 0xCC)),
            "specialedition" => RenderTextBadge("SPECIAL EDITION", height, new SKColor(0x5B, 0xC4, 0xF0), transparentBg ? null : new SKColor(0x10, 0x25, 0x35, 0xCC)),
            "remastered" => RenderTextBadge("REMASTERED", height, new SKColor(0xF5, 0xC5, 0x18), transparentBg ? null : new SKColor(0x28, 0x24, 0x10, 0xCC)),
            "finalcut" => RenderTextBadge("FINAL CUT", height, SKColors.White, transparentBg ? null : new SKColor(0x33, 0x33, 0x33, 0xCC)),
            _ => RenderTextBadge(badgeKey.ToUpperInvariant(), height, SKColors.White, transparentBg ? null : new SKColor(0x27, 0x27, 0x2A, 0xCC))
        };
    }

    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "Theme and badgeKey are stripped with Path.GetFileName and resolved full paths are verified to stay under ThemesDirectory.")]
    private string? FindDiskBadgePath(string theme, string badgeKey)
    {
        var safeTheme = Path.GetFileName(string.IsNullOrWhiteSpace(theme) ? "default" : theme);
        var safeKey = Path.GetFileName(badgeKey);
        if (string.IsNullOrWhiteSpace(safeTheme) || string.IsNullOrWhiteSpace(safeKey))
        {
            return null;
        }

        var themesRoot = Path.GetFullPath(ThemesDirectory) + Path.DirectorySeparatorChar;
        var themeBadgesDir = Path.GetFullPath(Path.Combine(ThemesDirectory, safeTheme, "badges"));
        if (!themeBadgesDir.StartsWith(themesRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(themeBadgesDir))
        {
            return null;
        }

        var candidateDiskPaths = new[]
        {
            Path.Combine(themeBadgesDir, $"{safeKey}.png"),
            Path.Combine(themeBadgesDir, "resolution", $"{safeKey}.png"),
            Path.Combine(themeBadgesDir, "edition", $"{safeKey}.png"),
            Path.Combine(themeBadgesDir, "audio", $"{safeKey}.png")
        };

        foreach (var path in candidateDiskPaths)
        {
            var fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(themesRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
            {
                return fullPath;
            }
        }

        return null;
    }

    private static long GetSafeLastWriteTicks(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch
        {
            return 0L;
        }
    }

    [SuppressMessage("Security", "CA3003:Review code for file path injection vulnerabilities", Justification = "diskPath is validated by FindDiskBadgePath to reside strictly inside ThemesDirectory.")]
    private static SKBitmap? RenderBadgeBitmap(
        string? diskPath,
        string badgeKey,
        int targetHeight,
        string? customBadgeDataUrl,
        bool transparentBg)
    {
        // 1. Check custom uploaded data URI from plugin configuration
        if (!string.IsNullOrWhiteSpace(customBadgeDataUrl))
        {
            try
            {
                var commaIdx = customBadgeDataUrl.IndexOf(',', StringComparison.Ordinal);
                var base64 = commaIdx >= 0 ? customBadgeDataUrl[(commaIdx + 1)..] : customBadgeDataUrl;
                var bytes = Convert.FromBase64String(base64);
                using var ms = new MemoryStream(bytes);
                using var original = SKBitmap.Decode(ms);
                if (original is not null)
                {
                    return ResizeToHeight(original, targetHeight);
                }
            }
            catch
            {
                // Fall through on corrupt or invalid base64 data
            }
        }

        // 2. Check theme folder on disk
        if (!string.IsNullOrEmpty(diskPath))
        {
            try
            {
                using var stream = File.OpenRead(diskPath);
                using var original = SKBitmap.Decode(stream);
                if (original is not null)
                {
                    return ResizeToHeight(original, targetHeight);
                }
            }
            catch
            {
                // Fall through
            }
        }

        // 3. Check embedded assembly resources (Kometa resolution, edition, audio, and 3D badges)
        try
        {
            using var resStream = GetBadgeResourceStream(badgeKey);
            if (resStream is not null)
            {
                using var original = SKBitmap.Decode(resStream);
                if (original is not null)
                {
                    return ResizeToHeight(original, targetHeight);
                }
            }
        }
        catch
        {
            // Fall back to vector generator
        }

        // 4. Generate vector badge dynamically
        return GenerateVectorBadge(badgeKey, targetHeight, transparentBg);
    }

    private static SKBitmap ResizeToHeight(SKBitmap original, int targetHeight)
    {
        var scale = (float)targetHeight / original.Height;
        var targetWidth = (int)Math.Max(1, Math.Round(original.Width * scale));
        return original.Resize(new SKImageInfo(targetWidth, targetHeight), SKFilterQuality.High);
    }

    private static SKTypeface ResolveBoldTypeface()
    {
        var boldStyle = new SKFontStyle(SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        foreach (var family in PreferredFontFamilies)
        {
            var tf = SKTypeface.FromFamilyName(family, boldStyle);
            if (tf is not null && string.Equals(tf.FamilyName, family, StringComparison.OrdinalIgnoreCase))
            {
                return tf;
            }

            tf?.Dispose();
        }

        return SKTypeface.FromFamilyName(SKTypeface.Default.FamilyName, boldStyle) ?? SKTypeface.Default;
    }

    private static Stream? GetBadgeResourceStream(string badgeKey)
    {
        var key = badgeKey.ToLowerInvariant();
        var assembly = typeof(ThemeAssetManager).Assembly;

        var candidates = new List<string>();
        void AddKeyCandidates(string k)
        {
            candidates.Add($"EnhancedPosters.Assets.Badges.resolution.{k}.png");
            candidates.Add($"EnhancedPosters.Assets.Badges.edition.{k}.png");
            candidates.Add($"EnhancedPosters.Assets.Badges.audio.{k}.png");
            candidates.Add($"EnhancedPosters.Assets.Badges.{k}.png");
        }

        AddKeyCandidates(key);

        switch (key)
        {
            case "directorscut":
                AddKeyCandidates("directors");
                break;
            case "specialedition":
                AddKeyCandidates("special");
                break;
            case "finalcut":
                AddKeyCandidates("final");
                break;
            case "hdr10plus":
                AddKeyCandidates("plus");
                break;
            case "hdr10":
                AddKeyCandidates("hdr");
                break;
            case "4khdr10plus":
                AddKeyCandidates("4kplus");
                break;
            case "1080phdr10plus":
                AddKeyCandidates("1080pplus");
                break;
            case "720phdr10plus":
                AddKeyCandidates("720pplus");
                break;
            case "480phdr10plus":
                AddKeyCandidates("480pplus");
                break;
            case "4khdr10":
                AddKeyCandidates("4khdr");
                break;
            case "1080phdr10":
                AddKeyCandidates("1080phdr");
                break;
            case "720phdr10":
                AddKeyCandidates("720phdr");
                break;
            case "480phdr10":
                AddKeyCandidates("480phdr");
                break;
            case "dtshd":
                AddKeyCandidates("ma");
                AddKeyCandidates("dts");
                break;
            case "sd":
                AddKeyCandidates("480p");
                AddKeyCandidates("576p");
                break;
            case "atmos":
                AddKeyCandidates("dolby_atmos");
                break;
        }

        foreach (var resName in candidates)
        {
            var stream = assembly.GetManifestResourceStream(resName);
            if (stream is not null)
            {
                return stream;
            }
        }

        return null;
    }

    private static SKBitmap Render4KBadge(int height)
    {
        var fontSize = height * 0.85f;
        using var paint = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true,
            TextSize = fontSize,
            Typeface = BoldTypeface
        };

        var text = "4K";
        var textWidth = paint.MeasureText(text);
        var width = (int)Math.Ceiling(textWidth + (height * 0.2f));

        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        using var shadowPaint = new SKPaint
        {
            Color = new SKColor(0x00, 0x00, 0x00, 0xAA),
            IsAntialias = true,
            TextSize = fontSize,
            Typeface = BoldTypeface
        };
        canvas.DrawText(text, (height * 0.1f) + 2f, (height * 0.82f) + 2f, shadowPaint);
        canvas.DrawText(text, height * 0.1f, height * 0.82f, paint);

        return bitmap;
    }

    private static SKBitmap RenderDolbyVisionBadge(int height, bool transparentBg = false)
    {
        var fontSize = height * 0.78f;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            TextSize = fontSize,
            Typeface = BoldTypeface
        };

        var doWidth = paint.MeasureText("DO");
        var dvWidth = paint.MeasureText("DV");
        var width = (int)Math.Ceiling(doWidth + dvWidth + (height * 0.4f));

        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        var startX = height * 0.15f;

        if (!transparentBg)
        {
            var pillRect = new SKRoundRect(new SKRect(0, 0, width, height), height * 0.18f);
            using var bgPaint = new SKPaint
            {
                Color = new SKColor(0x00, 0x00, 0x00, 0xBB),
                IsAntialias = true
            };
            canvas.DrawRoundRect(pillRect, bgPaint);
        }
        else
        {
            using var shadowPaint = new SKPaint
            {
                Color = new SKColor(0x00, 0x00, 0x00, 0xAA),
                IsAntialias = true,
                TextSize = fontSize,
                Typeface = BoldTypeface
            };
            canvas.DrawText("DO", startX + 1.5f, (height * 0.78f) + 1.5f, shadowPaint);
            canvas.DrawText("DV", startX + doWidth + 5.5f, (height * 0.78f) + 1.5f, shadowPaint);
        }

        paint.Color = new SKColor(0x38, 0xBD, 0xF8);
        canvas.DrawText("DO", startX, height * 0.78f, paint);

        paint.Color = new SKColor(0x02, 0x84, 0xC7);
        canvas.DrawText("DV", startX + doWidth + 4f, height * 0.78f, paint);

        return bitmap;
    }

    private static SKBitmap RenderTextBadge(string text, int height, SKColor textColor, SKColor? bgColor)
    {
        var fontSize = height * (bgColor.HasValue ? 0.65f : 0.75f);
        using var paint = new SKPaint
        {
            Color = textColor,
            IsAntialias = true,
            TextSize = fontSize,
            Typeface = BoldTypeface
        };

        var textWidth = paint.MeasureText(text);
        var paddingX = bgColor.HasValue ? (height * 0.35f) : (height * 0.12f);
        var width = (int)Math.Ceiling(textWidth + (paddingX * 2));

        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        if (bgColor.HasValue)
        {
            var rect = new SKRoundRect(new SKRect(0, 0, width, height), height * 0.22f);
            using var bgPaint = new SKPaint
            {
                Color = bgColor.Value,
                IsAntialias = true
            };
            canvas.DrawRoundRect(rect, bgPaint);
        }
        else
        {
            using var shadowPaint = new SKPaint
            {
                Color = new SKColor(0x00, 0x00, 0x00, 0xAA),
                IsAntialias = true,
                TextSize = fontSize,
                Typeface = BoldTypeface
            };
            canvas.DrawText(text, paddingX + 1.5f, (height * 0.78f) + 1.5f, shadowPaint);
        }

        canvas.DrawText(text, paddingX, height * 0.78f, paint);
        return bitmap;
    }

    private static SKBitmap RenderHdrBadge(int height)
    {
        var fontSize = height * 0.78f;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            TextSize = fontSize,
            Typeface = BoldTypeface
        };

        var text = "HDR";
        var textWidth = paint.MeasureText(text);
        var width = (int)Math.Ceiling(textWidth + (height * 0.15f));

        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(textWidth, 0),
            HdrGradientColors,
            HdrGradientPositions,
            SKShaderTileMode.Clamp);

        paint.Shader = shader;
        canvas.DrawText(text, height * 0.05f, height * 0.78f, paint);
        return bitmap;
    }

    private static SKBitmap Render3DBadge(int height)
    {
        var fontSize = height * 0.78f;
        using var textPaint = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true,
            TextSize = fontSize,
            Typeface = BoldTypeface
        };

        var text3DWidth = textPaint.MeasureText("3D");
        var glassesWidth = height * 0.95f;
        var width = (int)Math.Ceiling(glassesWidth + text3DWidth + (height * 0.35f));

        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        var lensY = height * 0.28f;
        var lensH = height * 0.44f;
        var lensW = height * 0.38f;

        using var redPaint = new SKPaint { Color = new SKColor(0xFF, 0x45, 0x00), IsAntialias = true };
        using var bluePaint = new SKPaint { Color = new SKColor(0x00, 0x80, 0xFF), IsAntialias = true };
        using var framePaint = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(2f, height * 0.06f) };

        var leftRect = new SKRoundRect(new SKRect(height * 0.05f, lensY, (height * 0.05f) + lensW, lensY + lensH), height * 0.08f);
        var rightRect = new SKRoundRect(new SKRect((height * 0.05f) + lensW + (height * 0.06f), lensY, (height * 0.05f) + (lensW * 2f) + (height * 0.06f), lensY + lensH), height * 0.08f);

        canvas.DrawRoundRect(leftRect, redPaint);
        canvas.DrawRoundRect(rightRect, bluePaint);
        canvas.DrawRoundRect(leftRect, framePaint);
        canvas.DrawRoundRect(rightRect, framePaint);

        canvas.DrawText("3D", glassesWidth + (height * 0.2f), height * 0.78f, textPaint);
        return bitmap;
    }
}
