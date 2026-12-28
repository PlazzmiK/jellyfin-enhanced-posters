using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using EnhancedPosters.Api;
using EnhancedPosters.Configuration;
using EnhancedPosters.Services;
using EnhancedPosters.Storage;
using EnhancedPosters.Themes;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SkiaSharp;
using Xunit;

namespace EnhancedPosters.Tests;

public class EnhancedPostersControllerTests
{
    [Fact]
    public void GetInfo_ReturnsVersionThemesLibrariesAndSampleItems()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "posters_api_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempDir, "EnhancedPosters", "themes", "custom-neon"));

        try
        {
            var mockPaths = new Mock<IApplicationPaths>();
            mockPaths.Setup(p => p.PluginConfigurationsPath).Returns(tempDir);

            var mockLibraryManager = new Mock<ILibraryManager>();
            mockLibraryManager
                .Setup(m => m.GetVirtualFolders())
                .Returns(new List<VirtualFolderInfo>
                {
                    new() { ItemId = "lib-movies", Name = "Movies", CollectionType = CollectionTypeOptions.movies },
                    new() { ItemId = "lib-tv", Name = "TV Shows", CollectionType = CollectionTypeOptions.tvshows },
                    new() { ItemId = "lib-music", Name = "Music", CollectionType = CollectionTypeOptions.music }
                });

            var sampleMovie = new Movie { Id = Guid.NewGuid(), Name = "Dune", ProductionYear = 2021 };
            mockLibraryManager
                .Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>()))
                .Returns(new List<BaseItem> { sampleMovie });

            var mockProviderManager = new Mock<IProviderManager>();
            var mockHttpFactory = new Mock<IHttpClientFactory>();
            using var themeManager = new ThemeAssetManager(mockPaths.Object);
            var backupManager = new PosterBackupManager(mockPaths.Object, mockHttpFactory.Object, NullLogger<PosterBackupManager>.Instance);
            var stampTracker = new RenderStampTracker(mockPaths.Object, NullLogger<RenderStampTracker>.Instance);
            var processingService = new PosterProcessingService(
                mockLibraryManager.Object,
                mockProviderManager.Object,
                backupManager,
                stampTracker,
                themeManager,
                NullLogger<PosterProcessingService>.Instance);

            var controller = new EnhancedPostersController(
                mockLibraryManager.Object,
                themeManager,
                backupManager,
                processingService);

            var actionResult = controller.GetInfo();
            var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
            var payload = Assert.IsType<PluginInfoResponse>(okResult.Value);

            Assert.False(string.IsNullOrWhiteSpace(payload.Version));
            Assert.Contains("default", payload.Themes);
            Assert.Contains("custom-neon", payload.Themes);
            Assert.Equal(2, payload.Libraries.Count);
            Assert.DoesNotContain(payload.Libraries, l => l.Name == "Music");
            Assert.Single(payload.SampleItems);
            Assert.Equal("Dune", payload.SampleItems[0].Name);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void RenderPreview_WithoutItemId_ReturnsValidCompositedJpeg()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "posters_preview_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var mockPaths = new Mock<IApplicationPaths>();
            mockPaths.Setup(p => p.PluginConfigurationsPath).Returns(tempDir);

            var mockLibraryManager = new Mock<ILibraryManager>();
            var mockProviderManager = new Mock<IProviderManager>();
            var mockHttpFactory = new Mock<IHttpClientFactory>();
            using var themeManager = new ThemeAssetManager(mockPaths.Object);
            var backupManager = new PosterBackupManager(mockPaths.Object, mockHttpFactory.Object, NullLogger<PosterBackupManager>.Instance);
            var stampTracker = new RenderStampTracker(mockPaths.Object, NullLogger<RenderStampTracker>.Instance);
            var processingService = new PosterProcessingService(
                mockLibraryManager.Object,
                mockProviderManager.Object,
                backupManager,
                stampTracker,
                themeManager,
                NullLogger<PosterProcessingService>.Instance);

            var controller = new EnhancedPostersController(
                mockLibraryManager.Object,
                themeManager,
                backupManager,
                processingService);

            var config = new PluginConfiguration
            {
                ResizeLowResolutionPosters = false,
                ShowResolutionBadges = true,
                Show4K = true,
                ShowVideoRangeBadges = true,
                ShowDolbyVision = true,
                ShowRatingBadge = true
            };

            var result = controller.RenderPreview(config, itemId: null);
            var fileResult = Assert.IsType<FileContentResult>(result);
            Assert.Equal("image/jpeg", fileResult.ContentType);
            Assert.True(fileResult.FileContents.Length > 0);

            using var bitmap = SKBitmap.Decode(fileResult.FileContents);
            Assert.NotNull(bitmap);
            Assert.Equal(600, bitmap.Width);
            Assert.Equal(900, bitmap.Height);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void GetThemeBadges_ReturnsBase64PngsForRequestedKeys()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "posters_badges_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var mockPaths = new Mock<IApplicationPaths>();
            mockPaths.Setup(p => p.PluginConfigurationsPath).Returns(tempDir);

            var mockLibraryManager = new Mock<ILibraryManager>();
            var mockProviderManager = new Mock<IProviderManager>();
            var mockHttpFactory = new Mock<IHttpClientFactory>();
            using var themeManager = new ThemeAssetManager(mockPaths.Object);
            var backupManager = new PosterBackupManager(mockPaths.Object, mockHttpFactory.Object, NullLogger<PosterBackupManager>.Instance);
            var stampTracker = new RenderStampTracker(mockPaths.Object, NullLogger<RenderStampTracker>.Instance);
            var processingService = new PosterProcessingService(
                mockLibraryManager.Object,
                mockProviderManager.Object,
                backupManager,
                stampTracker,
                themeManager,
                NullLogger<PosterProcessingService>.Instance);

            var controller = new EnhancedPostersController(
                mockLibraryManager.Object,
                themeManager,
                backupManager,
                processingService);

            var actionResult = controller.GetThemeBadges("default", "4k,3d,imax");
            var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
            var map = Assert.IsType<Dictionary<string, string>>(okResult.Value);

            Assert.Equal(3, map.Count);
            Assert.StartsWith("data:image/png;base64,", map["4k"], StringComparison.Ordinal);
            Assert.StartsWith("data:image/png;base64,", map["3d"], StringComparison.Ordinal);
            Assert.StartsWith("data:image/png;base64,", map["imax"], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }
}
