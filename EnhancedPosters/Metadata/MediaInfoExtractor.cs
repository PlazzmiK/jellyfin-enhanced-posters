using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using EnhancedPosters.Models;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace EnhancedPosters.Metadata;

/// <summary>
/// Extracts media information (resolution, video range, audio codec, rating, edition, 3D) from Jellyfin items.
/// </summary>
public static partial class MediaInfoExtractor
{
    /// <summary>
    /// Extracts media and rating information from a Jellyfin BaseItem.
    /// </summary>
    /// <param name="item">The Jellyfin library item.</param>
    /// <param name="ratingPreference">The rating source preference.</param>
    /// <returns>The extracted media information.</returns>
    public static ExtractedMediaInfo Extract(BaseItem item, RatingSourcePreference ratingPreference = RatingSourcePreference.Community)
    {
        return Extract(item, ratingPreference, childEpisodes: null);
    }

    /// <summary>
    /// Extracts media and rating information from a Jellyfin BaseItem, optionally aggregating
    /// stream properties from child episodes when <paramref name="item"/> is a series.
    /// </summary>
    /// <param name="item">The Jellyfin library item.</param>
    /// <param name="ratingPreference">The rating source preference.</param>
    /// <param name="childEpisodes">Optional child episodes used to derive media badges for a series.</param>
    /// <returns>The extracted media information.</returns>
    public static ExtractedMediaInfo Extract(
        BaseItem item,
        RatingSourcePreference ratingPreference,
        IEnumerable<BaseItem>? childEpisodes)
    {
        ArgumentNullException.ThrowIfNull(item);

        var resolution = MediaResolution.None;
        var hdrType = VideoHdrType.None;
        var hasHdrFallback = false;
        var hasHdr10PlusFallback = false;
        var audioCodec = AudioCodecType.None;
        var hasTrueHdWithAtmos = false;

        var mediaStreams = item.GetMediaStreams();
        if (mediaStreams is not null && mediaStreams.Count > 0)
        {
            ExtractFromStreams(
                mediaStreams,
                ref resolution,
                ref hdrType,
                ref hasHdrFallback,
                ref hasHdr10PlusFallback,
                ref audioCodec,
                ref hasTrueHdWithAtmos);
        }

        var is3D = Detect3D(item);

        // Series items do not carry their own MediaStreams in Jellyfin; aggregate from child episodes if provided.
        if (resolution == MediaResolution.None && childEpisodes is not null)
        {
            foreach (var episode in childEpisodes)
            {
                var epStreams = episode.GetMediaStreams();
                if (epStreams is not null && epStreams.Count > 0)
                {
                    ExtractFromStreams(
                        epStreams,
                        ref resolution,
                        ref hdrType,
                        ref hasHdrFallback,
                        ref hasHdr10PlusFallback,
                        ref audioCodec,
                        ref hasTrueHdWithAtmos);
                }

                if (!is3D && Detect3D(episode))
                {
                    is3D = true;
                }
            }
        }

        var rating = ExtractRating(item, ratingPreference);
        var (edition, customEditionName) = DetectEdition(item);

        return new ExtractedMediaInfo(
            resolution,
            hdrType,
            audioCodec,
            rating,
            edition,
            customEditionName,
            is3D,
            hasHdrFallback,
            hasHdr10PlusFallback,
            hasTrueHdWithAtmos);
    }

    /// <summary>
    /// Detects the media resolution from video stream dimensions.
    /// </summary>
    /// <param name="stream">The video stream.</param>
    /// <returns>The detected resolution.</returns>
    public static MediaResolution DetectResolution(MediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var width = stream.Width ?? 0;
        var height = stream.Height ?? 0;

        if (width >= 3800 || height >= 2100)
        {
            return MediaResolution.Uhd4K;
        }

        if (width >= 1900 || height >= 1000)
        {
            return MediaResolution.Fhd1080p;
        }

        if (width >= 1200 || height >= 700)
        {
            return MediaResolution.Hd720p;
        }

        if (width > 0 || height > 0)
        {
            return MediaResolution.Sd;
        }

        return MediaResolution.None;
    }

    /// <summary>
    /// Detects HDR details including color range type and fallback layers (e.g. Dolby Vision with HDR10/HDR10+ fallback).
    /// </summary>
    /// <param name="stream">The video stream.</param>
    /// <returns>A tuple containing HDR type and fallback flags.</returns>
    public static (VideoHdrType HdrType, bool HasHdrFallback, bool HasHdr10PlusFallback) DetectHdrDetails(MediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        // 1. Prefer Jellyfin's structured VideoRangeType enum when populated (immune to title/comment false positives).
        var fromEnum = DetectHdrFromRangeType(stream.VideoRangeType);
        if (fromEnum.HdrType != VideoHdrType.None)
        {
            return fromEnum;
        }

        // 2. Fallback to word-boundary text matching on title and comment (and VideoRange if HDR).
        var text = $"{stream.Title} {stream.Comment}";
        if (!string.IsNullOrWhiteSpace(text))
        {
            var hasDv = DolbyVisionRegex().IsMatch(text);
            var hasHdr10Plus = Hdr10PlusRegex().IsMatch(text);
            var hasHdr10 = Hdr10Regex().IsMatch(text);
            var hasHlg = HlgRegex().IsMatch(text);
            var hasHdr = GenericHdrRegex().IsMatch(text);

            if (hasDv)
            {
                if (hasHdr10Plus)
                {
                    return (VideoHdrType.DolbyVision, HasHdrFallback: true, HasHdr10PlusFallback: true);
                }

                if (hasHdr10 || hasHdr)
                {
                    return (VideoHdrType.DolbyVision, HasHdrFallback: true, HasHdr10PlusFallback: false);
                }

                return (VideoHdrType.DolbyVision, HasHdrFallback: false, HasHdr10PlusFallback: false);
            }

            if (hasHdr10Plus)
            {
                return (VideoHdrType.Hdr10Plus, false, false);
            }

            if (hasHdr10)
            {
                return (VideoHdrType.Hdr10, false, false);
            }

            if (hasHlg)
            {
                return (VideoHdrType.Hlg, false, false);
            }

            if (hasHdr)
            {
                return (VideoHdrType.Hdr, false, false);
            }
        }

        if (stream.VideoRange == VideoRange.HDR)
        {
            return (VideoHdrType.Hdr, false, false);
        }

        return (VideoHdrType.None, false, false);
    }

    /// <summary>
    /// Detects the HDR or color range type from video stream properties.
    /// </summary>
    /// <param name="stream">The video stream.</param>
    /// <returns>The detected HDR type.</returns>
    public static VideoHdrType DetectHdrType(MediaStream stream)
    {
        return DetectHdrDetails(stream).HdrType;
    }

    /// <summary>
    /// Detects audio details including primary codec and whether Dolby Atmos is paired with TrueHD.
    /// </summary>
    /// <param name="stream">The audio stream.</param>
    /// <returns>A tuple containing the detected audio codec and whether Atmos has TrueHD base.</returns>
    public static (AudioCodecType Codec, bool HasTrueHdWithAtmos) DetectAudioDetails(MediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var title = stream.Title ?? string.Empty;
        var codec = stream.Codec ?? string.Empty;
        var profile = stream.Profile ?? string.Empty;

        var combined = $"{title} {codec} {profile}";

        var isAtmos = AtmosRegex().IsMatch(combined);
        var isTrueHd = TrueHdRegex().IsMatch(combined);

        if (isAtmos)
        {
            return (AudioCodecType.DolbyAtmos, isTrueHd);
        }

        if (DtsXRegex().IsMatch(combined))
        {
            return (AudioCodecType.DtsX, false);
        }

        if (isTrueHd)
        {
            return (AudioCodecType.TrueHd, false);
        }

        if (DtsHdMaRegex().IsMatch(combined))
        {
            return (AudioCodecType.DtsHdMa, false);
        }

        if (FlacRegex().IsMatch(combined))
        {
            return (AudioCodecType.Flac, false);
        }

        return (AudioCodecType.None, false);
    }

    /// <summary>
    /// Detects the audio codec from audio stream properties.
    /// </summary>
    /// <param name="stream">The audio stream.</param>
    /// <returns>The detected audio codec.</returns>
    public static AudioCodecType DetectAudioCodec(MediaStream stream)
    {
        return DetectAudioDetails(stream).Codec;
    }

    /// <summary>
    /// Selects the highest-tier audio stream details from a collection of media streams.
    /// </summary>
    /// <param name="streams">The media streams to inspect.</param>
    /// <returns>The highest-ranked audio codec and TrueHD+Atmos flag.</returns>
    public static (AudioCodecType Codec, bool HasTrueHdWithAtmos) SelectBestAudioDetails(IEnumerable<MediaStream> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);

        var bestCodec = AudioCodecType.None;
        var bestTrueHdAtmos = false;
        var bestRank = 0;

        foreach (var stream in streams)
        {
            if (stream.Type != MediaStreamType.Audio)
            {
                continue;
            }

            var (codec, hasTrueHdAtmos) = DetectAudioDetails(stream);
            var rank = GetAudioRank(codec, hasTrueHdAtmos);
            if (rank > bestRank)
            {
                bestRank = rank;
                bestCodec = codec;
                bestTrueHdAtmos = hasTrueHdAtmos;
            }
        }

        return (bestCodec, bestTrueHdAtmos);
    }

    /// <summary>
    /// Extracts the rating score for a library item based on source preference.
    /// Supports Community (IMDb/TMDb), Critic (Rotten Tomatoes), and Combined Average.
    /// </summary>
    /// <param name="item">The library item.</param>
    /// <param name="preference">The rating source preference.</param>
    /// <returns>The rating score, or null if unavailable.</returns>
    public static float? ExtractRating(BaseItem item, RatingSourcePreference preference = RatingSourcePreference.Community)
    {
        ArgumentNullException.ThrowIfNull(item);

        var community = item.CommunityRating;
        var critic = item.CriticRating;

        // Normalize Critic Rating to 10-point scale if it's on a 100-point scale (e.g. Rotten Tomatoes 84 -> 8.4)
        if (critic.HasValue && critic.Value > 10.0f)
        {
            critic = critic.Value / 10.0f;
        }

        return preference switch
        {
            RatingSourcePreference.Critic => critic ?? community,
            RatingSourcePreference.CombinedAverage => (community.HasValue && critic.HasValue)
                ? (float)Math.Round((community.Value + critic.Value) / 2f, 1)
                : (community ?? critic),
            _ => community ?? critic
        };
    }

    /// <summary>
    /// Detects edition information from item metadata, path, or title.
    /// Supports tags like {edition-Imax}, [edition-Extended], or standard keywords.
    /// </summary>
    /// <param name="item">The library item.</param>
    /// <returns>A tuple containing the detected edition type and optional custom edition name.</returns>
    public static (EditionType Edition, string? CustomName) DetectEdition(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var path = item.Path ?? string.Empty;
        var name = item.Name ?? string.Empty;
        var originalTitle = item.OriginalTitle ?? string.Empty;

        return ParseEdition(path, name, originalTitle);
    }

    /// <summary>
    /// Parses edition type from path and title strings.
    /// </summary>
    /// <param name="path">The file or folder path.</param>
    /// <param name="name">The item name.</param>
    /// <param name="originalTitle">The original title.</param>
    /// <returns>A tuple containing the detected edition type and optional custom edition name.</returns>
    public static (EditionType Edition, string? CustomName) ParseEdition(string path, string name, string originalTitle = "")
    {
        var combined = $"{path} {name} {originalTitle}";
        if (string.IsNullOrWhiteSpace(combined))
        {
            return (EditionType.None, null);
        }

        // 1. Check for explicit {edition-...} or [edition-...] tags (Jellyfin / Plex / Radarr TRaSH standard)
        var match = EditionTagRegex().Match(combined);
        if (match.Success)
        {
            var rawEdition = match.Groups["edition"].Value.Trim();

            // {edition-3D} is handled by the dedicated 3D badge, not as a custom edition text badge.
            if (string.Equals(rawEdition, "3D", StringComparison.OrdinalIgnoreCase))
            {
                return (EditionType.None, null);
            }

            var normalized = NormalizeEdition(rawEdition, isExplicitTag: true);
            if (normalized != EditionType.None)
            {
                return (normalized, null);
            }

            return (EditionType.Custom, rawEdition.ToUpperInvariant());
        }

        // 2. Fallback keyword matching on combined path and title (strict to prevent false positives like "DC")
        return (NormalizeEdition(combined, isExplicitTag: false), null);
    }

    /// <summary>
    /// Normalizes edition name or keyword to standard EditionType enum.
    /// </summary>
    /// <param name="text">The raw text or keywords to analyze.</param>
    /// <param name="isExplicitTag">True when parsing the value inside an explicit {edition-...} tag.</param>
    /// <returns>The normalized EditionType.</returns>
    public static EditionType NormalizeEdition(string text, bool isExplicitTag = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return EditionType.None;
        }

        if (ImaxRegex().IsMatch(text))
        {
            return EditionType.Imax;
        }

        if (DirectorsCutRegex().IsMatch(text) || (isExplicitTag && DirectorsCutShortTagRegex().IsMatch(text)))
        {
            return EditionType.DirectorsCut;
        }

        if (ExtendedRegex().IsMatch(text))
        {
            return EditionType.Extended;
        }

        if (TheatricalRegex().IsMatch(text))
        {
            return EditionType.Theatrical;
        }

        if (UnratedRegex().IsMatch(text))
        {
            return EditionType.Unrated;
        }

        if (SpecialEditionRegex().IsMatch(text))
        {
            return EditionType.SpecialEdition;
        }

        if (RemasteredRegex().IsMatch(text))
        {
            return EditionType.Remastered;
        }

        if (FinalCutRegex().IsMatch(text))
        {
            return EditionType.FinalCut;
        }

        return EditionType.None;
    }

    /// <summary>
    /// Detects if media is 3D format from video stream properties or filename tags ({edition-3D}, [3D], etc.).
    /// </summary>
    /// <param name="item">The library item.</param>
    /// <returns>True if 3D is detected; otherwise false.</returns>
    public static bool Detect3D(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item is Video video && video.Video3DFormat.HasValue)
        {
            return true;
        }

        var mediaStreams = item.GetMediaStreams();
        if (mediaStreams is not null)
        {
            foreach (var stream in mediaStreams)
            {
                if (stream.Type == MediaStreamType.Video)
                {
                    var comment = stream.Comment ?? string.Empty;
                    var title = stream.Title ?? string.Empty;
                    if (Is3DPathOrTitle($"{comment} {title}"))
                    {
                        return true;
                    }
                }
            }
        }

        var path = item.Path ?? string.Empty;
        var name = item.Name ?? string.Empty;
        return Is3DPathOrTitle($"{path} {name}");
    }

    /// <summary>
    /// Determines whether a path or title contains 3D identifiers.
    /// </summary>
    /// <param name="text">The string to check.</param>
    /// <returns>True if 3D indicators are found; otherwise false.</returns>
    public static bool Is3DPathOrTitle(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return ThreeDEditionTagRegex().IsMatch(text) ||
               ThreeDDelimitedRegex().IsMatch(text) ||
               ThreeDFormatRegex().IsMatch(text);
    }

    private static void ExtractFromStreams(
        IReadOnlyList<MediaStream> mediaStreams,
        ref MediaResolution resolution,
        ref VideoHdrType hdrType,
        ref bool hasHdrFallback,
        ref bool hasHdr10PlusFallback,
        ref AudioCodecType audioCodec,
        ref bool hasTrueHdWithAtmos)
    {
        var videoStream = mediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        if (videoStream is not null)
        {
            var detectedRes = DetectResolution(videoStream);
            if (GetResolutionRank(detectedRes) > GetResolutionRank(resolution))
            {
                resolution = detectedRes;
            }

            var (detectedHdr, detectedHdrFallback, detectedHdr10PlusFallback) = DetectHdrDetails(videoStream);
            if (GetHdrRank(detectedHdr, detectedHdrFallback, detectedHdr10PlusFallback) >
                GetHdrRank(hdrType, hasHdrFallback, hasHdr10PlusFallback))
            {
                hdrType = detectedHdr;
                hasHdrFallback = detectedHdrFallback;
                hasHdr10PlusFallback = detectedHdr10PlusFallback;
            }
        }

        var (bestAudio, bestTrueHdAtmos) = SelectBestAudioDetails(mediaStreams);
        if (GetAudioRank(bestAudio, bestTrueHdAtmos) > GetAudioRank(audioCodec, hasTrueHdWithAtmos))
        {
            audioCodec = bestAudio;
            hasTrueHdWithAtmos = bestTrueHdAtmos;
        }
    }

    private static (VideoHdrType HdrType, bool HasHdrFallback, bool HasHdr10PlusFallback) DetectHdrFromRangeType(VideoRangeType rangeType)
    {
        return rangeType switch
        {
            VideoRangeType.DOVIWithHDR10Plus or VideoRangeType.DOVIWithELHDR10Plus => (VideoHdrType.DolbyVision, true, true),
            VideoRangeType.DOVIWithHDR10 or VideoRangeType.DOVIWithEL => (VideoHdrType.DolbyVision, true, false),
            VideoRangeType.DOVI or VideoRangeType.DOVIWithHLG or VideoRangeType.DOVIWithSDR or VideoRangeType.DOVIInvalid => (VideoHdrType.DolbyVision, false, false),
            VideoRangeType.HDR10Plus => (VideoHdrType.Hdr10Plus, false, false),
            VideoRangeType.HDR10 => (VideoHdrType.Hdr10, false, false),
            VideoRangeType.HLG => (VideoHdrType.Hlg, false, false),
            _ => (VideoHdrType.None, false, false)
        };
    }

    private static int GetResolutionRank(MediaResolution res) => res switch
    {
        MediaResolution.Uhd4K => 4,
        MediaResolution.Fhd1080p => 3,
        MediaResolution.Hd720p => 2,
        MediaResolution.Sd => 1,
        _ => 0
    };

    private static int GetHdrRank(VideoHdrType hdr, bool hasHdrFallback, bool hasHdr10PlusFallback) => hdr switch
    {
        VideoHdrType.DolbyVision when hasHdr10PlusFallback => 7,
        VideoHdrType.DolbyVision when hasHdrFallback => 6,
        VideoHdrType.DolbyVision => 5,
        VideoHdrType.Hdr10Plus => 4,
        VideoHdrType.Hdr10 => 3,
        VideoHdrType.Hlg => 2,
        VideoHdrType.Hdr => 1,
        _ => 0
    };

    private static int GetAudioRank(AudioCodecType codec, bool hasTrueHdWithAtmos) => codec switch
    {
        AudioCodecType.DolbyAtmos when hasTrueHdWithAtmos => 6,
        AudioCodecType.DolbyAtmos => 5,
        AudioCodecType.DtsX => 4,
        AudioCodecType.TrueHd => 3,
        AudioCodecType.DtsHdMa => 2,
        AudioCodecType.Flac => 1,
        _ => 0
    };

    [GeneratedRegex(@"(?:\bDOVI\b|\bDV\b|\bDOLBY[\s._-]*VISION\b|DOVIWITH(?:HDR10PLUS|HDR10|HLG|SDR|EL))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DolbyVisionRegex();

    [GeneratedRegex(@"(?:\bHDR10\+(?!\w)|\bHDR10PLUS\b|DOVIWITHHDR10PLUS)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Hdr10PlusRegex();

    [GeneratedRegex(@"(?:\bHDR10\b|DOVIWITHHDR10)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Hdr10Regex();

    [GeneratedRegex(@"(?:\bHLG\b|DOVIWITHHLG)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HlgRegex();

    [GeneratedRegex(@"\bHDR\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericHdrRegex();

    [GeneratedRegex(@"\bATMOS\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AtmosRegex();

    [GeneratedRegex(@"\bTRUEHD\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrueHdRegex();

    [GeneratedRegex(@"(?:\bDTS:X\b|\bDTSX\b|\bDTS[\s._-]*X\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DtsXRegex();

    [GeneratedRegex(@"(?:\bDTS[\s._-]*HD[\s._-]*MA\b|\bDTSHD(?:[\s._-]*MA)?\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DtsHdMaRegex();

    [GeneratedRegex(@"\bFLAC\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlacRegex();

    [GeneratedRegex(@"[\{\[]edition-(?<edition>[^\}\]]+)[\}\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionTagRegex();

    [GeneratedRegex(@"\bIMAX(\s+ENHANCED)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImaxRegex();

    [GeneratedRegex(@"\bDIRECTOR'?S?\s+CUT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DirectorsCutRegex();

    [GeneratedRegex(@"^(?:D\.?C\.?|DIRECTOR'?S?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DirectorsCutShortTagRegex();

    [GeneratedRegex(@"\bEXTENDED(\s+(CUT|EDITION))?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtendedRegex();

    [GeneratedRegex(@"\bTHEATRICAL(\s+(CUT|EDITION))?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TheatricalRegex();

    [GeneratedRegex(@"\bUNRATED(\s+(CUT|EDITION))?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnratedRegex();

    [GeneratedRegex(@"\bSPECIAL\s+EDITION\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecialEditionRegex();

    [GeneratedRegex(@"\bREMASTER(ED)?(\s+EDITION)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RemasteredRegex();

    [GeneratedRegex(@"\bFINAL\s+CUT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FinalCutRegex();

    [GeneratedRegex(@"[\{\[]edition-3D[\}\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThreeDEditionTagRegex();

    [GeneratedRegex(@"[\. _\-\[\(]3D[\. _\-\]\)]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThreeDDelimitedRegex();

    [GeneratedRegex(@"\b(3D-SBS|3D-TAB|3D-OU|3D-MVC|HSBS|HTAB|Half-SBS|Half-OU)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThreeDFormatRegex();
}
