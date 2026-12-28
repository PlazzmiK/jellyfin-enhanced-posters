# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.6.0.3] - 2026-12-28

### Changed
- **Instant Settings Page Load:** Pushed the 20-random-title preview query into SQLite (`ItemSortBy.Random` with `Limit = 20`) instead of hydrating the full library in memory, unblocked `Dashboard.hideLoadingMsg()` from waiting on `GET /EnhancedPosters/Info`, and lazy-loaded + cached `GET /EnhancedPosters/Badges` only when the *Themes & Assets* tab is opened.

## [1.6.0.2] - 2026-12-28

### Added
- **Live Active Badge Thumbnails (`GET /EnhancedPosters/Badges`):** The *Themes & Assets* tab now renders the actual active PNG badge image for all 27 badge keys directly from your selected theme (or custom upload) and refreshes live when switching themes.
- **Revert to Theme Defaults:** Added a `Custom` indicator and per-badge **Revert to theme default** button, plus a **Revert All to Theme** action to restore all custom overrides back to the active/default theme in one click.

## [1.6.0.1] - 2026-12-28

### Added
- **Export & Import Settings:** Added JSON configuration export (`enhanced-posters-settings.json`) and import under *Library & Tasks* so badge layouts, pill styling, rating tiers, and custom badges can be backed up or transferred easily.

### Changed
- **Plugin Icon:** Switched the Jellyfin sidebar and settings header icon from `photo_library` to `auto_awesome`.
- **Random Preview Picker:** Live preview dropdown now selects 20 random Movies/Series from across the entire library instead of only the first alphabetically.
- **Cleaner Preview Card:** Removed the static `"Rendered live by SkiaSharp"` footer caption below the live preview image.

### Fixed
- **3D Badge Scaling:** Removed the baked-in translucent pill padding from `3d.png` (`300×98` → `238×56`) so the 3D glasses icon and text render at full height matching `IMAX`, `4K`, and other badges inside the unified pill.

## [1.6.0] - 2026-12-27

### Changed
- **Jellyfin-Native Settings UI Overhaul:** Redesigned the plugin configuration page with a sticky top header bar (version badge, unsaved-changes indicator, quick Run Update button, and always-accessible Save button), horizontal Material Icon tabs (**Badges & Layout**, **Pill & Ratings**, **Themes & Assets**, **Library & Tasks**), and neutral translucent surfaces that match Jellyfin's native themes.
- **Persistent Live SkiaSharp Preview Rail:** Kept the live server-side SkiaSharp preview pinned on the right across all visual tabs (Badges & Layout, Pill & Ratings, and Themes & Assets) with a library item selector and manual refresh button.
- **Cleaner Layout & Progressive Disclosure:** Consolidated each badge group's anchor picker, offsets, and scale onto a single row, removed redundant anchor dropdowns, collapsed disabled sections automatically, expanded categorized custom badge overrides to 27 keys, and redesigned the Task Runner into a clean action list with a unified progress banner.

## [1.5.1] - 2026-12-27

### Fixed
- **Dashboard API Authentication (401 on Jellyfin 10.11+):** Switched `EnhancedPosters/Info` to `ApiClient.getJSON(...)` and `EnhancedPosters/Preview` to `Authorization: MediaBrowser Token="..."` (replacing deprecated `X-Emby-Token`), fixing the stuck `LOADING...` version badge, library list, theme selector, and live SkiaSharp preview.
- **Live Preview Collection Binding:** Added `[JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]` to `RatingTiers`, `CustomBadges`, and `EnabledLibraryIds` so unsaved rating tier and custom badge edits render immediately in `POST /EnhancedPosters/Preview`.
- **Dashboard Layout:** Fixed Offset X/Y alignment beside the 2:3 anchor widget and aligned badge checkboxes horizontally.

## [1.5.0] - 2026-12-27

### Added
- **Real SkiaSharp Live Preview & REST API (`EnhancedPosters/Info`, `EnhancedPosters/Preview`):** Replaced the CSS mock preview in the dashboard with live server-side SkiaSharp rendering and a library item selector to preview real movies or series with unsaved settings.
- **Per-Library Filtering:** Added selectable Movie and TV Show library checkboxes in Settings & Tasks (empty processes all libraries).
- **Auto-Enhance on Library Import:** Added an opt-in, debounced `LibraryEventWatcher` hosted service that automatically enhances newly added or updated movies and series after metadata fetchers finish.
- **TV Series Media Badges:** Aggregated resolution, HDR, audio, and 3D stream properties from child episodes so series posters display media badges.
- **Dashboard Improvements:** Added dynamic plugin version display, discovered Theme Folder dropdown, and Non-Pill Badge Spacing (`MediaBadgesSpacing`) control.

### Changed
- **Rendering & Batch Performance:** Added thread-safe in-memory `SKImage` badge caching in `ThemeAssetManager`, single-pass crop/upscale compositing in `ImageCompositor`, and bounded parallel processing via a shared `PosterProcessingService` with periodic stamp checkpointing.
- **Cross-Platform Typography:** Replaced per-render `Arial` typeface allocations with a single shared bold sans-serif fallback chain (`Arial` / `DejaVu Sans` / `Liberation Sans` / `Noto Sans` / `Segoe UI`).
- Removed duplicated root `Assets/Badges/` files from the repository.

### Fixed
- **Metadata False Positives & Best Track Selection:** Prioritized Jellyfin's structured `VideoRangeType` enum and word-boundary `[GeneratedRegex]` patterns to eliminate Dolby Vision (`DVD`/`Adventure`) and Director's Cut (`DC`) false positives, ignored `{edition-3D}` as a duplicate custom edition, and ranked all audio streams to select the highest-tier codec.
- **Render Stamp & Backup Reliability:** Included edition, 3D, HDR fallback, and TrueHD+Atmos flags in render stamps, hashed custom badge data content (SHA-256), switched stamp persistence to atomic writes, resolved fallback backup paths and exact MIME types on restore/clean-download, and excluded self-provider results during remote image queries.
- **Scaling & Dashboard Fixes:** Fixed proportional upscaling when auto-crop is disabled, scaled rating badge corner radius and padding on high-resolution posters, fixed `pageshow` duplicate event listeners and falsy-zero config inputs (`0` px/opacity), and removed unsupported SVG from the custom badge file picker.

## [1.4.2] - 2026-09-10

### Added
- Snapshot Current Posters as Originals: added a dedicated scheduled task and dashboard button to capture whatever primary posters are currently assigned in Jellyfin and establish them as pristine `poster-original.jpg` backups.
- Re-download Pristine Original Posters: added a scheduled task and dashboard button to fetch clean, label-free posters directly from remote providers (TMDb, TheTVDB, Fanart.tv) or btttr.cc (IMDb/TMDb ID) to purge contaminated or pre-badged artwork.
- `RemoteProvidersFirst` poster source strategy option added to plugin settings.

### Fixed
- Prevented backup overwrites: eliminated unsafe timestamp fallback comparison in render stamp tracking that previously allowed composited posters to overwrite `poster-original.jpg`.

## [1.4.1] - 2026-09-09

### Added
- Native support for combined resolution and HDR badge assets: automatically unifies resolution and dynamic range into authentic pre-combined badges (e.g. 4K DV, 4K HDR, 4K HDR10+, 4K DV HDR, 1080p DV, 1080p HDR, etc.).
- Audio combo badge support: automatically pairs Dolby Atmos and Dolby TrueHD into unified `truehd_atmos` badges.
- Intelligent HDR fallback detection: detects Dolby Vision media with HDR10 or HDR10+ fallback layers (`DOVIWithHDR10`, `DOVIWithHDR10Plus`, tags) and composites exact multi-format badges (`4kdvhdr`, `4kdvhdrplus`).
- Dashboard toggles for combined badges: easily enable or disable resolution/HDR combining and audio combining under Poster Settings, complete with real-time live preview updates.

## [1.4.0] - 2026-09-09

### Added
- Built-in Kometa badge assets embedded natively for resolution (4K, 1080p, 720p, 480p, 576p), video (Dolby Vision, HDR, HDR10+, HLG), audio (Dolby Atmos, DTS:X, TrueHD, DTS-HD MA, FLAC, Opus), edition (IMAX, Extended, Director's Cut, Theatrical, Unrated, Criterion), and combo badges.
- Glassmorphic translucent pill container with proportional badge scaling, generous top/bottom margins, and configurable tag spacing.
- Unified styling across all badge anchors: edition badges (e.g. IMAX) now render in the matching sleek translucent pill container.

### Changed
- Transitioned project branding, assembly names, solution, and namespaces to "Enhanced Posters" (`EnhancedPosters`) with full backward-compatibility migration for existing disk data and scheduled tasks.
- Updated project logo and catalog assets to the new Enhanced Posters cosmic poster badge design.
- Adjusted default pill container styling for enhanced glassmorphism transparency (65% opacity, soft shadow, subtle white border outline).

## [1.3.0] - 2026-09-09

### Added
- Redesigned plugin configuration UI featuring a modern sidebar layout with 5 categorized tabs and registered in Jellyfin's primary navigation drawer under Plug-ins.
- Direct Task Runner in dashboard: trigger and monitor "Process Posters Now" and "Restore Original Posters" with real-time status and live progress tracking.
- Fully dynamic Score Tiers manager: configure arbitrary score ranges, colors, and tier names with one-click presets (5-tier, 10-tier).
- Rating source preferences: select between Community Rating (IMDb/TMDb), Critic Rating (Rotten Tomatoes/Metacritic), or Combined Average with 10-point normalization.
- Score badge corner radius inheritance: choose between using the default badge corner radius from Global Settings or setting a custom corner radius.
- Automatic low-resolution poster upscaling: upscales small posters to standard 1000×1500 resolution using high-quality filtering so badges never appear oversized.

## [1.2.0] - 2026-09-08

### Added
- Auto-crop to standard 2:3 portrait aspect ratio: automatically center-crops base posters to Jellyfin's official 2:3 (1:1.5) card ratio before applying overlays, permanently eliminating the side margin clipping caused by Jellyfin card containers on wider source posters.
- 2:3 Portrait Frame Anchor Widget: redesigned the position anchor picker into an interactive 2:3 portrait poster frame with 9 directional pin buttons, active glow highlights, and synchronized select dropdowns in the dashboard.

## [1.1.3] - 2026-09-08

### Fixed
- Automatic cache invalidation on plugin update: included assembly version in render stamps so upgrading the plugin automatically forces scheduled tasks to re-render posters with latest engine fixes.

## [1.1.2] - 2026-09-08

### Fixed
- Badges sitting flush against side borders: fixed settings bindings for badge horizontal offsets in Jellyfin dashboard, added automatic fallback to vertical offset when side offset is unspecified/zero, and added proportional resolution scaling.
- Combined pill background: removed duplicate dark solid background box behind HDR10, Dolby Vision, and text badges so badges render cleanly and directly inside the unified translucent pill.

## [1.1.1] - 2026-09-08

### Added
- Automatic detection of refreshed/updated artwork: when posters are refreshed via metadata scans or manually updated in Jellyfin, the pristine backup is automatically updated with the new artwork before re-applying overlays.

## [1.1.0] - 2026-09-08

### Added
- Edition badge detection from filename `{edition-...}` tags (IMAX, Extended, Director's Cut, Theatrical, Unrated, Special Edition, Remastered).
- 3D version badge with 3D glasses icon detected from `{edition-3D}`, `[3D]`, and video stream properties.
- Unified translucent pill container to group co-located badges seamlessly with configurable opacity, corner radius, and padding.
- Interactive 3x3 graphical position anchor pickers for all badge types.
- In-dashboard custom badge asset manager to upload custom PNG/WebP/SVG badge files directly.
- Refined score badge background colors and snug fitting to match media badge dimensions.

## [1.0.0.1] - 2026-09-08

### Fixed
- Fixed `System.InvalidOperationException: An invalid request URI was provided` during poster overlay generation by passing composited image stream with MIME type directly to `ProviderManager.SaveImage`.
- Updated release pipeline to support 4-part version tags.

## [1.0.0-RC1] - 2026-09-08

### Added
- Initial release candidate for Posters Enhanced.
- Non-destructive poster overlays preserving untouched original posters beside media files.
- High-performance SkiaSharp graphics compositing engine.
- Media badges for resolution (4K, 1080p, 720p, SD), video range (Dolby Vision, HDR10+, HDR10, HDR, HLG), and audio codecs (Dolby Atmos, DTS:X, TrueHD, DTS-HD MA, FLAC).
- Dynamic rating pill badge with customizable score-based color tiers (<5 Red, 5-6 Orange, 6-7 Yellow, 7-8 Green, 8+ Blue/Diamond).
- 9-point grid anchor positioning with fine-tuning offsets, scaling, and spacing.
- Smart re-render optimization with SHA-256 state tracking.
- Theme pack support for custom PNG/SVG badge assets.
- Interactive configuration dashboard with real-time live preview.
- One-click restore scheduled task to revert all posters to originals.

[Unreleased]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.6.0.3...HEAD
[1.6.0.3]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.6.0.2...1.6.0.3
[1.6.0.2]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.6.0.1...1.6.0.2
[1.6.0.1]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.6.0...1.6.0.1
[1.6.0]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.5.1...1.6.0
[1.5.1]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.5.0...1.5.1
[1.5.0]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.4.2...1.5.0
[1.4.2]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.4.1...1.4.2
[1.4.1]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.4.0...1.4.1
[1.4.0]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.3.0...1.4.0
[1.3.0]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.2.0...1.3.0
[1.2.0]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.1.3...1.2.0
[1.1.3]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.1.2...1.1.3
[1.1.2]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.1.1...1.1.2
[1.1.1]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.1.0...1.1.1
[1.1.0]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.0.0.1...1.1.0
[1.0.0.1]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/compare/1.0.0-RC1...1.0.0.1
[1.0.0-RC1]: https://github.com/PlazzmiK/jellyfin-enhanced-posters/tree/1.0.0-RC1
