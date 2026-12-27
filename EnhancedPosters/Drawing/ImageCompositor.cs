using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using EnhancedPosters.Configuration;
using EnhancedPosters.Metadata;
using EnhancedPosters.Models;
using EnhancedPosters.Themes;
using SkiaSharp;

namespace EnhancedPosters.Drawing;

/// <summary>
/// Composites media badges, HDR icons, and dynamic rating pills over base poster artwork.
/// </summary>
public static class ImageCompositor
{
    /// <summary>
    /// Composites overlays on top of a poster image stream in a single render pass.
    /// </summary>
    /// <param name="posterStream">The source poster stream.</param>
    /// <param name="mediaInfo">The extracted media information.</param>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="themeManager">The theme and asset manager.</param>
    /// <returns>A stream containing the composited JPEG image.</returns>
    public static Stream Composite(
        Stream posterStream,
        ExtractedMediaInfo mediaInfo,
        PluginConfiguration configuration,
        ThemeAssetManager themeManager)
    {
        ArgumentNullException.ThrowIfNull(posterStream);
        ArgumentNullException.ThrowIfNull(mediaInfo);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(themeManager);

        using var baseBitmap = SKBitmap.Decode(posterStream);
        if (baseBitmap is null)
        {
            throw new InvalidOperationException("Failed to decode poster image stream.");
        }

        // Compute source crop rectangle and final surface dimensions in a single pass (no intermediate bitmaps).
        var srcRect = configuration.AutoCropToPortraitRatio
            ? ComputePortraitCropRect(baseBitmap.Width, baseBitmap.Height)
            : new SKRect(0, 0, baseBitmap.Width, baseBitmap.Height);

        var targetWidth = (int)Math.Round(srcRect.Width);
        var targetHeight = (int)Math.Round(srcRect.Height);

        if (configuration.ResizeLowResolutionPosters &&
            (targetWidth < configuration.TargetPosterWidth || targetHeight < configuration.TargetPosterHeight))
        {
            var scale = Math.Max(
                (double)configuration.TargetPosterWidth / targetWidth,
                (double)configuration.TargetPosterHeight / targetHeight);
            targetWidth = Math.Max(1, (int)Math.Round(targetWidth * scale));
            targetHeight = Math.Max(1, (int)Math.Round(targetHeight * scale));
        }

        using var surface = SKSurface.Create(new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;

        // 1. Draw pristine original poster with crop + upscale in a single pass
        var dstRect = new SKRect(0, 0, targetWidth, targetHeight);
        if (srcRect.Left == 0 && srcRect.Top == 0 && targetWidth == baseBitmap.Width && targetHeight == baseBitmap.Height)
        {
            canvas.DrawBitmap(baseBitmap, 0, 0);
        }
        else
        {
            using var resizePaint = new SKPaint { FilterQuality = SKFilterQuality.High };
            canvas.DrawBitmap(baseBitmap, srcRect, dstRect, resizePaint);
        }

        // 2. Draw Badges (Media, Edition, 3D) grouped by AnchorPosition using cached SKImages
        DrawAllBadges(canvas, targetWidth, targetHeight, mediaInfo, configuration, themeManager);

        // 3. Draw Dynamic Rating Pill
        DrawRatingBadge(canvas, targetWidth, targetHeight, mediaInfo, configuration);

        canvas.Flush();

        // 4. Encode to high-quality JPEG
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);

        var outputStream = new MemoryStream();
        data.SaveTo(outputStream);
        outputStream.Position = 0;
        return outputStream;
    }

    private static void DrawAllBadges(
        SKCanvas canvas,
        int posterWidth,
        int posterHeight,
        ExtractedMediaInfo mediaInfo,
        PluginConfiguration config,
        ThemeAssetManager themeManager)
    {
        var anchorGroups = new Dictionary<AnchorPosition, (int OffsetX, int OffsetY, float ScalePercent, List<string> Keys)>();

        void AddBadgeKey(AnchorPosition anchor, int offsetX, int offsetY, float scalePercent, string key)
        {
            if (!anchorGroups.TryGetValue(anchor, out var group))
            {
                group = (offsetX, offsetY, scalePercent, new List<string>());
                anchorGroups[anchor] = group;
            }

            if (!group.Keys.Contains(key))
            {
                group.Keys.Add(key);
            }
        }

        // 1. Media Badges (Resolution, Video Range, Audio)
        var mediaKeys = ResolveActiveMediaBadgeKeys(mediaInfo, config);
        foreach (var key in mediaKeys)
        {
            AddBadgeKey(config.MediaBadgesAnchor, config.MediaBadgesOffsetX, config.MediaBadgesOffsetY, config.MediaBadgesScalePercent, key);
        }

        // 2. 3D Badge
        if (config.Show3DBadge && mediaInfo.Is3D)
        {
            AddBadgeKey(config.ThreeDBadgeAnchor, config.ThreeDOffsetX, config.ThreeDOffsetY, config.ThreeDScalePercent, "3d");
        }

        // 3. Edition Badges
        var editionKey = ResolveActiveEditionBadgeKey(mediaInfo, config);
        if (!string.IsNullOrEmpty(editionKey))
        {
            AddBadgeKey(config.EditionBadgesAnchor, config.EditionBadgesOffsetX, config.EditionBadgesOffsetY, config.EditionBadgesScalePercent, editionKey);
        }

        // 4. Render each anchor group
        foreach (var (anchor, (offsetX, offsetY, scalePercent, keys)) in anchorGroups)
        {
            if (keys.Count == 0)
            {
                continue;
            }

            var scaleX = Math.Max(1f, posterWidth / 1000f);
            var scaleY = Math.Max(1f, posterHeight / 1500f);

            var totalHeight = Math.Max(24f, posterHeight * (scalePercent / 100f));
            var padY = config.CombineBadgesInPill
                ? Math.Max(config.PillPaddingY * scaleY, totalHeight * 0.18f)
                : 0f;
            var badgeHeight = config.CombineBadgesInPill
                ? Math.Max(14f, totalHeight - (padY * 2f))
                : totalHeight;

            var loadedBadges = new List<SKImage>(keys.Count);
            foreach (var key in keys)
            {
                var customData = config.GetCustomBadge(key);
                var img = themeManager.GetCachedBadgeImage(config.Theme, key, badgeHeight, customData, transparentBg: config.CombineBadgesInPill);
                if (img is not null)
                {
                    loadedBadges.Add(img);
                }
            }

            if (loadedBadges.Count == 0)
            {
                continue;
            }

            // Resolve effective offsets: fallback to offsetY if offsetX <= 0, and scale proportionally to poster resolution
            var effOffsetX = offsetX > 0 ? offsetX : (offsetY > 0 ? offsetY : 24);
            var effOffsetY = offsetY > 0 ? offsetY : 24;

            var scaledOffsetX = (int)Math.Round(effOffsetX * scaleX);
            var scaledOffsetY = (int)Math.Round(effOffsetY * scaleY);

            if (config.CombineBadgesInPill)
            {
                RenderCombinedPill(canvas, posterWidth, posterHeight, anchor, scaledOffsetX, scaledOffsetY, totalHeight, loadedBadges, config);
            }
            else
            {
                RenderSeparateBadges(canvas, posterWidth, posterHeight, anchor, scaledOffsetX, scaledOffsetY, badgeHeight, loadedBadges, config);
            }
        }
    }

    private static void RenderCombinedPill(
        SKCanvas canvas,
        int posterWidth,
        int posterHeight,
        AnchorPosition anchor,
        int offsetX,
        int offsetY,
        float containerHeight,
        List<SKImage> badges,
        PluginConfiguration config)
    {
        var scaleX = Math.Max(1f, posterWidth / 1000f);
        var scaleY = Math.Max(1f, posterHeight / 1500f);
        var padX = Math.Max(config.PillPaddingX * scaleX, containerHeight * 0.25f);
        var itemSpacing = Math.Max(config.PillItemSpacing * scaleX, 12f * scaleX);

        float totalContentWidth = 0;
        for (var i = 0; i < badges.Count; i++)
        {
            totalContentWidth += badges[i].Width;
            if (i < badges.Count - 1)
            {
                totalContentWidth += itemSpacing;
            }
        }

        var pillWidth = totalContentWidth + (padX * 2f);
        var pillHeight = containerHeight;

        var (originX, originY) = CalculateAnchorCoordinates(
            anchor,
            posterWidth,
            posterHeight,
            pillWidth,
            pillHeight,
            offsetX,
            offsetY);

        var pillRect = new SKRect(originX, originY, originX + pillWidth, originY + pillHeight);
        var cornerRadius = config.PillCornerRadius * Math.Max(scaleX, scaleY);
        var roundRect = new SKRoundRect(pillRect, cornerRadius);

        // Parse pill background color and opacity
        var baseColor = SKColor.TryParse(config.PillBackgroundColor, out var parsed) ? parsed : SKColors.Black;
        var alpha = (byte)Math.Clamp((int)(config.PillBackgroundOpacity * 255f), 0, 255);
        var pillBgColor = new SKColor(baseColor.Red, baseColor.Green, baseColor.Blue, alpha);

        // Soft drop shadow scaled to opacity
        var shadowAlpha = (byte)Math.Clamp((int)(alpha * 0.35f), 0, 90);
        using var shadowPaint = new SKPaint
        {
            Color = new SKColor(0x00, 0x00, 0x00, shadowAlpha),
            IsAntialias = true
        };
        var shadowRect = new SKRoundRect(new SKRect(originX + 1f, originY + 2f, originX + pillWidth + 1f, originY + pillHeight + 2f), cornerRadius);
        canvas.DrawRoundRect(shadowRect, shadowPaint);

        // Draw translucent pill body
        using var bgPaint = new SKPaint
        {
            Color = pillBgColor,
            IsAntialias = true
        };
        canvas.DrawRoundRect(roundRect, bgPaint);

        // Subtle translucent border outline for clean glassmorphism definition
        using var borderPaint = new SKPaint
        {
            Color = new SKColor(0xFF, 0xFF, 0xFF, 0x22),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1f * scaleX
        };
        canvas.DrawRoundRect(roundRect, borderPaint);

        // Draw each badge centered vertically inside the container pill
        var curX = originX + padX;
        foreach (var badge in badges)
        {
            var curY = originY + ((pillHeight - badge.Height) / 2f);
            canvas.DrawImage(badge, curX, curY);
            curX += badge.Width + itemSpacing;
        }
    }

    private static void RenderSeparateBadges(
        SKCanvas canvas,
        int posterWidth,
        int posterHeight,
        AnchorPosition anchor,
        int offsetX,
        int offsetY,
        float badgeHeight,
        List<SKImage> badges,
        PluginConfiguration config)
    {
        var scaleX = Math.Max(1f, posterWidth / 1000f);
        var scaleY = Math.Max(1f, posterHeight / 1500f);
        var spacing = config.MediaBadgesSpacing * (config.MediaBadgesDirection == BadgeLayoutDirection.Horizontal ? scaleX : scaleY);
        float totalWidth;
        float totalHeight;

        if (config.MediaBadgesDirection == BadgeLayoutDirection.Horizontal)
        {
            totalWidth = 0;
            totalHeight = badgeHeight;
            for (var i = 0; i < badges.Count; i++)
            {
                totalWidth += badges[i].Width;
                if (i < badges.Count - 1)
                {
                    totalWidth += spacing;
                }
            }
        }
        else
        {
            totalWidth = 0;
            totalHeight = 0;
            for (var i = 0; i < badges.Count; i++)
            {
                totalWidth = Math.Max(totalWidth, badges[i].Width);
                totalHeight += badges[i].Height;
                if (i < badges.Count - 1)
                {
                    totalHeight += spacing;
                }
            }
        }

        var (originX, originY) = CalculateAnchorCoordinates(
            anchor,
            posterWidth,
            posterHeight,
            totalWidth,
            totalHeight,
            offsetX,
            offsetY);

        var currentX = originX;
        var currentY = originY;

        foreach (var badge in badges)
        {
            canvas.DrawImage(badge, currentX, currentY);

            if (config.MediaBadgesDirection == BadgeLayoutDirection.Horizontal)
            {
                currentX += badge.Width + spacing;
            }
            else
            {
                currentY += badge.Height + spacing;
            }
        }
    }

    private static void DrawRatingBadge(
        SKCanvas canvas,
        int posterWidth,
        int posterHeight,
        ExtractedMediaInfo mediaInfo,
        PluginConfiguration config)
    {
        if (!config.ShowRatingBadge || !mediaInfo.Rating.HasValue)
        {
            return;
        }

        var score = mediaInfo.Rating.Value;
        var scoreText = score.ToString("0.0", CultureInfo.InvariantCulture);

        var scaleX = Math.Max(1f, posterWidth / 1000f);
        var scaleY = Math.Max(1f, posterHeight / 1500f);
        var pillHeight = Math.Max(24f, posterHeight * (config.RatingBadgeScalePercent / 100f));
        var fontSize = pillHeight * 0.70f;

        using var textPaint = new SKPaint
        {
            Color = SKColor.TryParse(config.RatingTextColor, out var textColor) ? textColor : SKColors.Black,
            IsAntialias = true,
            TextSize = fontSize,
            Typeface = ThemeAssetManager.BoldTypeface
        };

        var textWidth = textPaint.MeasureText(scoreText);
        var paddingX = config.RatingPaddingX * scaleX;
        var pillWidth = textWidth + (paddingX * 2f);

        var effOffsetX = config.RatingBadgeOffsetX > 0 ? config.RatingBadgeOffsetX : (config.RatingBadgeOffsetY > 0 ? config.RatingBadgeOffsetY : 24);
        var effOffsetY = config.RatingBadgeOffsetY > 0 ? config.RatingBadgeOffsetY : 24;

        var scaledOffsetX = (int)Math.Round(effOffsetX * scaleX);
        var scaledOffsetY = (int)Math.Round(effOffsetY * scaleY);

        var (originX, originY) = CalculateAnchorCoordinates(
            config.RatingBadgeAnchor,
            posterWidth,
            posterHeight,
            pillWidth,
            pillHeight,
            scaledOffsetX,
            scaledOffsetY);

        var pillRect = new SKRect(originX, originY, originX + pillWidth, originY + pillHeight);
        var baseCornerRadius = config.UseGlobalCornerRadiusForRating ? config.PillCornerRadius : config.RatingCornerRadius;
        var cornerRadius = baseCornerRadius * Math.Max(scaleX, scaleY);
        var roundRect = new SKRoundRect(pillRect, cornerRadius);

        // Resolve background color (score-based tiers or fixed)
        var bgColorHex = config.GetRatingBackgroundColor(score);
        var bgColor = SKColor.TryParse(bgColorHex, out var parsedBgColor) ? parsedBgColor : new SKColor(0xF5, 0xC5, 0x18);

        using var bgPaint = new SKPaint
        {
            Color = bgColor,
            IsAntialias = true
        };

        // Draw soft drop shadow for contrast
        using var shadowPaint = new SKPaint
        {
            Color = new SKColor(0x00, 0x00, 0x00, 0x66),
            IsAntialias = true
        };
        var shadowRect = new SKRoundRect(new SKRect(originX + 1f, originY + 2f, originX + pillWidth + 1f, originY + pillHeight + 2f), cornerRadius);
        canvas.DrawRoundRect(shadowRect, shadowPaint);

        // Draw pill body
        canvas.DrawRoundRect(roundRect, bgPaint);

        // Center text horizontally and vertically within pill
        SKRect textBounds = default;
        textPaint.MeasureText(scoreText, ref textBounds);
        var textX = originX + ((pillWidth - textWidth) / 2f);
        var textY = originY + ((pillHeight - textBounds.Height) / 2f) - textBounds.Top;
        canvas.DrawText(scoreText, textX, textY, textPaint);
    }

    /// <summary>
    /// Calculates the top-left coordinate for an element of given width and height based on the anchor point and offsets.
    /// </summary>
    /// <param name="anchor">The 9-point grid anchor position.</param>
    /// <param name="posterWidth">The width of the poster in pixels.</param>
    /// <param name="posterHeight">The height of the poster in pixels.</param>
    /// <param name="elementWidth">The width of the element to place in pixels.</param>
    /// <param name="elementHeight">The height of the element to place in pixels.</param>
    /// <param name="offsetX">The horizontal pixel offset from the anchor boundary.</param>
    /// <param name="offsetY">The vertical pixel offset from the anchor boundary.</param>
    /// <returns>A tuple containing the computed X and Y top-left coordinates.</returns>
    public static (float X, float Y) CalculateAnchorCoordinates(
        AnchorPosition anchor,
        int posterWidth,
        int posterHeight,
        float elementWidth,
        float elementHeight,
        int offsetX,
        int offsetY)
    {
        float x = anchor switch
        {
            AnchorPosition.TopLeft or AnchorPosition.CenterLeft or AnchorPosition.BottomLeft => offsetX,
            AnchorPosition.TopCenter or AnchorPosition.Center or AnchorPosition.BottomCenter => ((posterWidth - elementWidth) / 2f) + offsetX,
            AnchorPosition.TopRight or AnchorPosition.CenterRight or AnchorPosition.BottomRight => posterWidth - elementWidth - offsetX,
            _ => offsetX
        };

        float y = anchor switch
        {
            AnchorPosition.TopLeft or AnchorPosition.TopCenter or AnchorPosition.TopRight => offsetY,
            AnchorPosition.CenterLeft or AnchorPosition.Center or AnchorPosition.CenterRight => ((posterHeight - elementHeight) / 2f) + offsetY,
            AnchorPosition.BottomLeft or AnchorPosition.BottomCenter or AnchorPosition.BottomRight => posterHeight - elementHeight - offsetY,
            _ => offsetY
        };

        return (x, y);
    }

    /// <summary>
    /// Crops a bitmap to the standard 2:3 (1:1.5) portrait aspect ratio expected by Jellyfin cards, if needed.
    /// Trims excess width or height symmetrically from the center.
    /// </summary>
    /// <param name="source">The source bitmap.</param>
    /// <returns>A 2:3 aspect ratio bitmap. If cropping occurs, the original bitmap is disposed and the new cropped bitmap is returned.</returns>
    public static SKBitmap CropToPortraitRatio(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var cropRect = ComputePortraitCropRect(source.Width, source.Height);
        if (cropRect.Left == 0 && cropRect.Top == 0 &&
            (int)cropRect.Width == source.Width && (int)cropRect.Height == source.Height)
        {
            return source;
        }

        var targetWidth = (int)cropRect.Width;
        var targetHeight = (int)cropRect.Height;
        var croppedBitmap = new SKBitmap(targetWidth, targetHeight, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(croppedBitmap);
        var dstRect = new SKRect(0, 0, targetWidth, targetHeight);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(source, cropRect, dstRect, paint);
        canvas.Flush();

        source.Dispose();
        return croppedBitmap;
    }

    /// <summary>
    /// Upscales a bitmap proportionally to meet the target minimum dimensions using high-quality filtering if it is smaller than either dimension.
    /// </summary>
    /// <param name="source">The source bitmap.</param>
    /// <param name="minWidth">The target minimum width in pixels.</param>
    /// <param name="minHeight">The target minimum height in pixels.</param>
    /// <returns>The upscaled bitmap, or the original bitmap if already meeting or exceeding the minimum dimensions.</returns>
    public static SKBitmap UpscaleToMinimumResolution(SKBitmap source, int minWidth, int minHeight)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.Width >= minWidth && source.Height >= minHeight)
        {
            return source;
        }

        var scale = Math.Max((double)minWidth / source.Width, (double)minHeight / source.Height);
        var targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));

        var upscaled = new SKBitmap(targetWidth, targetHeight, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(upscaled);
        var srcRect = new SKRect(0, 0, source.Width, source.Height);
        var dstRect = new SKRect(0, 0, targetWidth, targetHeight);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(source, srcRect, dstRect, paint);
        canvas.Flush();

        source.Dispose();
        return upscaled;
    }

    private static SKRect ComputePortraitCropRect(int sourceWidth, int sourceHeight)
    {
        const double targetRatio = 2.0 / 3.0;
        var currentRatio = (double)sourceWidth / sourceHeight;

        if (Math.Abs(currentRatio - targetRatio) < 0.005)
        {
            return new SKRect(0, 0, sourceWidth, sourceHeight);
        }

        int cropX = 0;
        int cropY = 0;
        int targetWidth = sourceWidth;
        int targetHeight = sourceHeight;

        if (currentRatio > targetRatio)
        {
            targetWidth = Math.Min(sourceWidth, Math.Max(1, (int)Math.Round(sourceHeight * targetRatio)));
            cropX = Math.Max(0, (sourceWidth - targetWidth) / 2);
            if (cropX + targetWidth > sourceWidth)
            {
                targetWidth = sourceWidth - cropX;
            }
        }
        else
        {
            targetHeight = Math.Min(sourceHeight, Math.Max(1, (int)Math.Round(sourceWidth / targetRatio)));
            cropY = Math.Max(0, (sourceHeight - targetHeight) / 2);
            if (cropY + targetHeight > sourceHeight)
            {
                targetHeight = sourceHeight - cropY;
            }
        }

        return new SKRect(cropX, cropY, cropX + targetWidth, cropY + targetHeight);
    }

    private static List<string> ResolveActiveMediaBadgeKeys(ExtractedMediaInfo info, PluginConfiguration config)
    {
        var keys = new List<string>();

        // 1. Resolve Resolution Prefix
        string? resPrefix = null;
        if (config.ShowResolutionBadges)
        {
            if (info.Resolution == MediaResolution.Uhd4K && config.Show4K)
            {
                resPrefix = "4k";
            }
            else if (info.Resolution == MediaResolution.Fhd1080p && config.Show1080p)
            {
                resPrefix = "1080p";
            }
            else if (info.Resolution == MediaResolution.Hd720p && config.Show720p)
            {
                resPrefix = "720p";
            }
            else if (info.Resolution == MediaResolution.Sd && config.ShowSD)
            {
                resPrefix = "480p";
            }
        }

        // 2. Resolve Video Range / HDR
        var hdrActive = false;
        var isDv = false;
        var isHdr10Plus = false;
        var isHdr10 = false;
        var isHdr = false;
        var isHlg = false;

        if (config.ShowVideoRangeBadges)
        {
            if (info.HdrType == VideoHdrType.DolbyVision && config.ShowDolbyVision)
            {
                hdrActive = true;
                isDv = true;
            }
            else if (info.HdrType == VideoHdrType.Hdr10Plus && config.ShowHdr10Plus)
            {
                hdrActive = true;
                isHdr10Plus = true;
            }
            else if (info.HdrType == VideoHdrType.Hdr10 && config.ShowHdr10)
            {
                hdrActive = true;
                isHdr10 = true;
            }
            else if (info.HdrType == VideoHdrType.Hdr && config.ShowHdr)
            {
                hdrActive = true;
                isHdr = true;
            }
            else if (info.HdrType == VideoHdrType.Hlg && config.ShowHlg)
            {
                hdrActive = true;
                isHlg = true;
            }
        }

        // 3. Combine Resolution & HDR if preferred and both active
        if (config.PreferCombinedResolutionAndHdrBadges && resPrefix is not null && hdrActive)
        {
            if (isDv)
            {
                if (info.HasHdr10PlusFallback)
                {
                    keys.Add($"{resPrefix}dvhdrplus");
                }
                else if (info.HasHdrFallback)
                {
                    keys.Add($"{resPrefix}dvhdr");
                }
                else
                {
                    keys.Add($"{resPrefix}dv");
                }
            }
            else if (isHdr10Plus)
            {
                keys.Add($"{resPrefix}plus");
            }
            else if (isHdr10 || isHdr)
            {
                keys.Add($"{resPrefix}hdr");
            }
            else if (isHlg)
            {
                keys.Add($"{resPrefix}hlg");
            }
        }
        else
        {
            if (resPrefix is not null)
            {
                keys.Add(resPrefix == "480p" ? "sd" : resPrefix);
            }

            if (hdrActive)
            {
                if (isDv)
                {
                    if (info.HasHdr10PlusFallback)
                    {
                        keys.Add("dvhdrplus");
                    }
                    else if (info.HasHdrFallback)
                    {
                        keys.Add("dvhdr");
                    }
                    else
                    {
                        keys.Add("dv");
                    }
                }
                else if (isHdr10Plus)
                {
                    keys.Add("hdr10plus");
                }
                else if (isHdr10)
                {
                    keys.Add("hdr10");
                }
                else if (isHdr)
                {
                    keys.Add("hdr");
                }
                else if (isHlg)
                {
                    keys.Add("hlg");
                }
            }
        }

        // 4. Audio Badges
        if (config.ShowAudioBadges)
        {
            if (info.AudioCodec == AudioCodecType.DolbyAtmos && config.ShowDolbyAtmos)
            {
                if (config.PreferCombinedAudioBadges && info.HasTrueHdWithAtmos)
                {
                    keys.Add("truehd_atmos");
                }
                else
                {
                    keys.Add("atmos");
                    if (!config.PreferCombinedAudioBadges && info.HasTrueHdWithAtmos && config.ShowTrueHd)
                    {
                        keys.Add("truehd");
                    }
                }
            }
            else if (info.AudioCodec == AudioCodecType.DtsX && config.ShowDtsX)
            {
                keys.Add("dtsx");
            }
            else if (info.AudioCodec == AudioCodecType.TrueHd && config.ShowTrueHd)
            {
                keys.Add("truehd");
            }
            else if (info.AudioCodec == AudioCodecType.DtsHdMa && config.ShowDtsHdMa)
            {
                keys.Add("dtshd");
            }
            else if (info.AudioCodec == AudioCodecType.Flac && config.ShowFlac)
            {
                keys.Add("flac");
            }
        }

        return keys;
    }

    private static string? ResolveActiveEditionBadgeKey(ExtractedMediaInfo info, PluginConfiguration config)
    {
        if (!config.ShowEditionBadges || info.Edition == EditionType.None)
        {
            return null;
        }

        return info.Edition switch
        {
            EditionType.Imax when config.ShowImax => "imax",
            EditionType.Extended when config.ShowExtended => "extended",
            EditionType.DirectorsCut when config.ShowDirectorsCut => "directorscut",
            EditionType.Theatrical when config.ShowTheatrical => "theatrical",
            EditionType.Unrated when config.ShowUnrated => "unrated",
            EditionType.SpecialEdition when config.ShowSpecialEdition => "specialedition",
            EditionType.Remastered when config.ShowRemastered => "remastered",
            EditionType.FinalCut => "finalcut",
            EditionType.Custom => string.IsNullOrEmpty(info.CustomEditionName) ? null : info.CustomEditionName.ToLowerInvariant(),
            _ => null
        };
    }
}
