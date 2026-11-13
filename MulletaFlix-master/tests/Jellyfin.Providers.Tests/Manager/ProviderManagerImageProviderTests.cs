using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

// Allow Moq to see internal class
[assembly: InternalsVisibleTo("DynamicProxyGenAssembly2")]

namespace MulletaFlix.Providers.Tests.Manager
{
    public partial class ProviderManagerTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task GetAvailableRemoteImages_PrioritizesPreferredLanguageAcrossProviders(bool isSeries)
        {
            BaseItem item = isSeries ? new Series() : new Movie();
            item.PreferredMetadataLanguage = "pt-BR";
            item.PreferredMetadataCountryCode = "BR";
            var fanartProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            fanartProvider.Setup(provider => provider.Name).Returns("Fanart");
            fanartProvider.Setup(provider => provider.Supports(item)).Returns(true);
            fanartProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            fanartProvider.Setup(provider => provider.GetImages(item, It.IsAny<CancellationToken>()))
                .ReturnsAsync([new RemoteImageInfo { Type = ImageType.Primary, Language = "en", Url = "fanart-en" }]);

            var tmdbProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            tmdbProvider.Setup(provider => provider.Name).Returns("TheMovieDb");
            tmdbProvider.Setup(provider => provider.Supports(item)).Returns(true);
            tmdbProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            tmdbProvider.Setup(provider => provider.GetImages(item, It.IsAny<CancellationToken>()))
                .ReturnsAsync([new RemoteImageInfo { Type = ImageType.Primary, Language = "pt-br", Url = "tmdb-pt-br" }]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), It.IsAny<string>()))
                .Returns(true);

            using var providerManager = GetProviderManager(
                serverConfiguration: new ServerConfiguration { PreferredMetadataLanguage = "pt", MetadataCountryCode = "BR" },
                libraryOptions: new LibraryOptions(),
                baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [fanartProvider.Object, tmdbProvider.Object]);

            var images = await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty) { IncludeAllLanguages = true },
                CancellationToken.None);

            Assert.Equal(new[] { "tmdb-pt-br", "fanart-en" }, images.Select(image => image.Url));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task GetAvailableRemoteImages_UsesServerLocaleAndLanguageSettingForLanguageAwareProviders(bool includeAllLanguages)
        {
            var item = new Movie { PreferredMetadataLanguage = "pt-BR", PreferredMetadataCountryCode = "BR" };
            var provider = new Mock<ILanguageAwareRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(imageProvider => imageProvider.Name).Returns("TheMovieDb");
            provider.Setup(imageProvider => imageProvider.Supports(item)).Returns(true);
            provider.Setup(imageProvider => imageProvider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            provider.Setup(imageProvider => imageProvider.GetImages(item, "es-MX", "MX", includeAllLanguages, It.IsAny<CancellationToken>()))
                .ReturnsAsync([new RemoteImageInfo { Type = ImageType.Primary, Language = "es-MX", Url = "server-locale" }]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), It.IsAny<string>()))
                .Returns(true);

            using var providerManager = GetProviderManager(
                serverConfiguration: new ServerConfiguration { PreferredMetadataLanguage = "es", MetadataCountryCode = "MX" },
                libraryOptions: new LibraryOptions(),
                baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [provider.Object]);

            var images = await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery("TheMovieDb") { IncludeAllLanguages = includeAllLanguages },
                CancellationToken.None);

            Assert.Equal("server-locale", Assert.Single(images).Url);
            provider.Verify(imageProvider => imageProvider.GetImages(item, "es-MX", "MX", includeAllLanguages, It.IsAny<CancellationToken>()), Times.Once);
            provider.Verify(imageProvider => imageProvider.GetImages(item, It.IsAny<CancellationToken>()), Times.Never);
        }

        public static TheoryData<int, int[]?, int[]?, int?[]?, int[]> GetImageProvidersOrderData()
            => new()
            {
                { 3, null, null, null, new[] { 0, 1, 2 } }, // no order options set

                // library options ordering
                { 3, Array.Empty<int>(), null, null, new[] { 0, 1, 2 } }, // no order provided
                { 3, new[] { 1 }, null, null, new[] { 1, 0, 2 } }, // one item in order
                { 3, new[] { 2, 1, 0 }, null, null, new[] { 2, 1, 0 } }, // full reverse order

                // server options ordering
                { 3, null, Array.Empty<int>(), null, new[] { 0, 1, 2 } }, // no order provided
                { 3, null, new[] { 1 }, null, new[] { 1, 0, 2 } }, // one item in order
                { 3, null, new[] { 2, 1, 0 }, null, new[] { 2, 1, 0 } }, // full reverse order

                // IHasOrder ordering
                { 3, null, null, new int?[] { null, 1, null }, new[] { 1, 0, 2 } }, // one item with defined order
                { 3, null, null, new int?[] { 2, 1, 0 }, new[] { 2, 1, 0 } }, // full reverse order

                // multiple orders set
                { 3, new[] { 1 }, new[] { 2, 0, 1 }, null, new[] { 1, 0, 2 } }, // partial library order first, server order ignored
                { 3, new[] { 1 }, null, new int?[] { 2, 0, 1 }, new[] { 1, 2, 0 } }, // library order first, then orderby
                { 3, new[] { 2, 1, 0 }, new[] { 1, 2, 0 }, new int?[] { 2, 0, 1 }, new[] { 2, 1, 0 } }, // library order wins
            };

        [Fact]
        public async Task GetAvailableRemoteImages_IncludeAllLanguages_ReturnsEveryProviderLanguage()
        {
            var item = new Movie
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(p => p.Name).Returns("all-language-provider");
            provider.Setup(p => p.Supports(item)).Returns(true);
            provider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            provider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>())).ReturnsAsync(
            [
                new RemoteImageInfo { Language = "pt-BR", Type = ImageType.Primary },
                new RemoteImageInfo { Language = "en", Type = ImageType.Primary },
                new RemoteImageInfo { Language = "ko", Type = ImageType.Primary }
            ]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "all-language-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [provider.Object]);

            var result = await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty) { IncludeAllLanguages = true },
                TestContext.Current.CancellationToken);

            Assert.Equal(new[] { "pt-BR", "en", "ko" }, result.Select(image => image.Language));
        }

        [Fact]
        public async Task GetAvailableRemoteImages_PropagatesProviderCancellation()
        {
            var item = new Movie
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(p => p.Name).Returns("cancelling-provider");
            provider.Setup(p => p.Supports(item)).Returns(true);
            provider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            provider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "cancelling-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [provider.Object]);

            await Assert.ThrowsAsync<OperationCanceledException>(() => providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty),
                TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task GetAvailableRemoteImages_ExtraDoesNotUseRemoteImageProviders()
        {
            var item = new Movie
            {
                ExtraType = ExtraType.Trailer,
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(p => p.Name).Returns("remote-provider");
            provider.Setup(p => p.Supports(item)).Returns(true);
            provider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            provider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>())).ReturnsAsync(
                [new RemoteImageInfo { Type = ImageType.Primary, Language = "pt-BR" }]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "remote-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [provider.Object]);

            var result = await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty),
                TestContext.Current.CancellationToken);

            Assert.Empty(result);
            provider.Verify(p => p.GetImages(item, It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task GetAvailableRemoteImages_PortugueseArtworkFromOneProviderSuppressesEnglishFromOthers()
        {
            var item = new Movie
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            var englishProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            englishProvider.Setup(p => p.Name).Returns("english-provider");
            englishProvider.Setup(p => p.Supports(item)).Returns(true);
            englishProvider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            englishProvider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>())).ReturnsAsync(
            [new RemoteImageInfo { ProviderName = string.Empty, Language = "en", Type = ImageType.Primary, CommunityRating = 10 }]);

            var portugueseProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            portugueseProvider.Setup(p => p.Name).Returns("portuguese-provider");
            portugueseProvider.Setup(p => p.Supports(item)).Returns(true);
            portugueseProvider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            portugueseProvider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>())).ReturnsAsync(
            [
                new RemoteImageInfo { Language = "pt", Type = ImageType.Primary, CommunityRating = 1 },
                new RemoteImageInfo { Language = null, Type = ImageType.Primary, CommunityRating = 8 },
                new RemoteImageInfo { Language = "ko", Type = ImageType.Primary, CommunityRating = 9 }
            ]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "english-provider"))
                .Returns(true);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "portuguese-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [englishProvider.Object, portugueseProvider.Object]);

            var result = (await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty),
                TestContext.Current.CancellationToken)).ToList();

            Assert.Equal(new string?[] { "pt" }, result.Select(image => image.Language));
            Assert.Equal(new[] { "portuguese-provider" }, result.Select(image => image.ProviderName));
        }

        [Fact]
        public async Task GetAvailableRemoteImages_LocalizedPosterDoesNotSuppressEnglishBackdrop()
        {
            var item = new Movie { PreferredMetadataLanguage = "pt-BR", PreferredMetadataCountryCode = "BR" };
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(imageProvider => imageProvider.Name).Returns("mixed-language-provider");
            provider.Setup(imageProvider => imageProvider.Supports(item)).Returns(true);
            provider.Setup(imageProvider => imageProvider.GetSupportedImages(item)).Returns([ImageType.Primary, ImageType.Backdrop]);
            provider.Setup(imageProvider => imageProvider.GetImages(item, It.IsAny<CancellationToken>())).ReturnsAsync(
            [
                new RemoteImageInfo { Type = ImageType.Primary, Language = "pt" },
                new RemoteImageInfo { Type = ImageType.Primary, Language = "en" },
                new RemoteImageInfo { Type = ImageType.Backdrop, Language = "en" }
            ]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "mixed-language-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [provider.Object]);

            var result = (await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty),
                TestContext.Current.CancellationToken)).ToList();

            Assert.Contains(result, image => image.Type == ImageType.Primary && image.Language == "pt");
            Assert.DoesNotContain(result, image => image.Type == ImageType.Primary && image.Language == "en");
            Assert.Contains(result, image => image.Type == ImageType.Backdrop && image.Language == "en");
        }

        [Fact]
        public async Task GetAvailableRemoteImages_UsesEnglishWhenPreferredLanguageIsUnavailable()
        {
            var item = new Movie { PreferredMetadataLanguage = "pt-BR", PreferredMetadataCountryCode = "BR" };
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(p => p.Name).Returns("english-fallback-provider");
            provider.Setup(p => p.Supports(item)).Returns(true);
            provider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            provider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>())).ReturnsAsync(
            [
                new RemoteImageInfo { Language = "ko", Type = ImageType.Primary },
                new RemoteImageInfo { Language = null, Type = ImageType.Primary },
                new RemoteImageInfo { Language = "en", Type = ImageType.Primary }
            ]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "english-fallback-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [provider.Object]);

            var result = await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty),
                TestContext.Current.CancellationToken);

            Assert.Equal(new string?[] { "en", null }, result.Select(image => image.Language));
        }

        [Fact]
        public async Task GetAvailableRemoteImages_SelectedProviderFailureIsNotReportedAsEmpty()
        {
            var item = new Movie
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(p => p.Name).Returns("failing-provider");
            provider.Setup(p => p.Supports(item)).Returns(true);
            provider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            provider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("provider unavailable"));

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "failing-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [provider.Object]);

            var exception = await Assert.ThrowsAsync<AggregateException>(() => providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery("failing-provider"),
                TestContext.Current.CancellationToken));

            Assert.IsType<InvalidOperationException>(Assert.Single(exception.InnerExceptions));
        }

        [Fact]
        public async Task GetAvailableRemoteImages_ContinuesWithHealthyProviderWhenAnotherFails()
        {
            var item = new Movie
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            var failingProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            failingProvider.Setup(p => p.Name).Returns("failing-provider");
            failingProvider.Setup(p => p.Supports(item)).Returns(true);
            failingProvider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            failingProvider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("provider unavailable"));

            var healthyProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            healthyProvider.Setup(p => p.Name).Returns("healthy-provider");
            healthyProvider.Setup(p => p.Supports(item)).Returns(true);
            healthyProvider.Setup(p => p.GetSupportedImages(item)).Returns([ImageType.Primary]);
            healthyProvider.Setup(p => p.GetImages(item, It.IsAny<CancellationToken>())).ReturnsAsync(
                [new RemoteImageInfo { Type = ImageType.Primary, Language = "pt-BR" }]);

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "failing-provider"))
                .Returns(true);
            baseItemManager.Setup(manager => manager.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), "healthy-provider"))
                .Returns(true);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: [failingProvider.Object, healthyProvider.Object]);

            var result = (await providerManager.GetAvailableRemoteImages(
                item,
                new RemoteImageQuery(string.Empty),
                TestContext.Current.CancellationToken)).ToArray();

            var image = Assert.Single(result);
            Assert.Equal("healthy-provider", image.ProviderName);
        }

        [Theory]
        [MemberData(nameof(GetImageProvidersOrderData))]
        public void GetImageProviders_ProviderOrder_MatchesExpected(int providerCount, int[]? libraryOrder, int[]? serverOrder, int?[]? hasOrderOrder, int[] expectedOrder)
        {
            var item = new Movie();

            var nameProvider = new Func<int, string>(i => "Provider" + i);

            var providerList = new List<IImageProvider>();
            for (var i = 0; i < providerCount; i++)
            {
                var order = hasOrderOrder?[i];
                providerList.Add(MockIImageProvider<ILocalImageProvider>(nameProvider(i), item, order: order));
            }

            var libraryOptions = CreateLibraryOptions(item.GetType().Name, imageFetcherOrder: libraryOrder?.Select(nameProvider).ToArray());
            var serverConfiguration = CreateServerConfiguration(item.GetType().Name, imageFetcherOrder: serverOrder?.Select(nameProvider).ToArray());

            using var providerManager = GetProviderManager(serverConfiguration: serverConfiguration, libraryOptions: libraryOptions);
            AddParts(providerManager, imageProviders: providerList);

            var refreshOptions = new ImageRefreshOptions(Mock.Of<IDirectoryService>(MockBehavior.Strict));
            var actualProviders = providerManager.GetImageProviders(item, refreshOptions).ToList();

            Assert.Equal(providerList.Count, actualProviders.Count);
            var actualOrder = actualProviders.Select(i => providerList.IndexOf(i)).ToArray();
            Assert.Equal(expectedOrder, actualOrder);
        }

        [Theory]
        [InlineData(true, false, true)]
        [InlineData(false, false, false)]
        [InlineData(true, true, false)]
        public void GetImageProviders_CanRefreshImagesBasic_WhenSupportsWithoutError(bool supports, bool errorOnSupported, bool expected)
        {
            GetImageProviders_CanRefreshImages_Tester(nameof(IImageProvider), supports, expected, errorOnSupported: errorOnSupported);
        }

        [Theory]
        [InlineData(nameof(ILocalImageProvider), false, true)]
        [InlineData(nameof(ILocalImageProvider), true, true)]
        [InlineData(nameof(IImageProvider), false, false)]
        [InlineData(nameof(IImageProvider), true, true)]
        public void GetImageProviders_CanRefreshImagesLocked_WhenLocalOrFullRefresh(string providerType, bool fullRefresh, bool expected)
        {
            GetImageProviders_CanRefreshImages_Tester(providerType, true, expected, itemLocked: true, fullRefresh: fullRefresh);
        }

        [Theory]
        [InlineData(nameof(ILocalImageProvider), false, true)]
        [InlineData(nameof(IRemoteImageProvider), true, true)]
        [InlineData(nameof(IDynamicImageProvider), true, true)]
        [InlineData(nameof(IRemoteImageProvider), false, false)]
        [InlineData(nameof(IDynamicImageProvider), false, false)]
        public void GetImageProviders_CanRefreshImagesBaseItemEnabled_WhenLocalOrEnabled(string providerType, bool enabled, bool expected)
        {
            GetImageProviders_CanRefreshImages_Tester(providerType, true, expected, baseItemEnabled: enabled);
        }

        private static void GetImageProviders_CanRefreshImages_Tester(
            string providerType,
            bool supports,
            bool expected,
            bool errorOnSupported = false,
            bool itemLocked = false,
            bool fullRefresh = false,
            bool baseItemEnabled = true)
        {
            var item = new Movie
            {
                IsLocked = itemLocked
            };

            var providerName = "provider";
            IImageProvider provider = providerType switch
            {
                "IImageProvider" => MockIImageProvider<IImageProvider>(providerName, item, supports: supports, errorOnSupported: errorOnSupported),
                "ILocalImageProvider" => MockIImageProvider<ILocalImageProvider>(providerName, item, supports: supports, errorOnSupported: errorOnSupported),
                "IRemoteImageProvider" => MockIImageProvider<IRemoteImageProvider>(providerName, item, supports: supports, errorOnSupported: errorOnSupported),
                "IDynamicImageProvider" => MockIImageProvider<IDynamicImageProvider>(providerName, item, supports: supports, errorOnSupported: errorOnSupported),
                _ => throw new ArgumentException("Unexpected provider type")
            };

            var refreshOptions = new ImageRefreshOptions(Mock.Of<IDirectoryService>(MockBehavior.Strict))
            {
                ImageRefreshMode = fullRefresh ? MetadataRefreshMode.FullRefresh : MetadataRefreshMode.Default
            };

            var baseItemManager = new Mock<IBaseItemManager>(MockBehavior.Strict);
            baseItemManager.Setup(i => i.IsImageFetcherEnabled(item, It.IsAny<TypeOptions>(), providerName))
                .Returns(baseItemEnabled);

            using var providerManager = GetProviderManager(baseItemManager: baseItemManager.Object);
            AddParts(providerManager, imageProviders: new[] { provider });

            var actualProviders = providerManager.GetImageProviders(item, refreshOptions).ToArray();

            Assert.Equal(expected ? 1 : 0, actualProviders.Length);
        }

        public static TheoryData<string[], int[]?, int[]?, int[]?, int[]?, int?[]?, int[]> GetMetadataProvidersOrderData()
        {
            var l = nameof(ILocalMetadataProvider);
            var r = nameof(IRemoteMetadataProvider);
            return new()
            {
                { new[] { l, l, r, r }, null, null, null, null, null, new[] { 0, 1, 2, 3 } }, // no order options set

                // library options ordering
                { new[] { l, l, r, r }, Array.Empty<int>(), Array.Empty<int>(), null, null, null, new[] { 0, 1, 2, 3 } }, // no order provided
                // local only
                { new[] { r, l, l, l }, new[] { 2 }, null, null, null, null, new[] { 2, 0, 1, 3 } }, // one item in order
                { new[] { r, l, l, l }, new[] { 3, 2, 1 }, null, null, null, null, new[] { 3, 2, 1, 0 } }, // full reverse order
                // remote only
                { new[] { l, r, r, r }, null, new[] { 2 }, null, null, null, new[] { 2, 0, 1, 3 } }, // one item in order
                { new[] { l, r, r, r }, null, new[] { 3, 2, 1 }, null, null, null, new[] { 3, 2, 1, 0 } }, // full reverse order
                // local and remote, note that results will be interleaved (odd but expected)
                { new[] { l, l, r, r }, new[] { 1 }, new[] { 3 }, null, null, null, new[] { 1, 3, 0, 2 } }, // one item in each order
                { new[] { l, l, l, r, r, r }, new[] { 2, 1, 0 }, new[] { 5, 4, 3 }, null, null, null, new[] { 2, 5, 1, 4, 0, 3 } }, // full reverse order

                // // server options ordering
                { new[] { l, l, r, r }, null, null, Array.Empty<int>(), Array.Empty<int>(), null, new[] { 0, 1, 2, 3 } }, // no order provided
                // local only
                { new[] { r, l, l, l }, null, null, new[] { 2 }, null, null, new[] { 2, 0, 1, 3 } }, // one item in order
                { new[] { r, l, l, l }, null, null, new[] { 3, 2, 1 }, null, null, new[] { 3, 2, 1, 0 } }, // full reverse order
                // remote only
                { new[] { l, r, r, r }, null, null, null, new[] { 2 }, null, new[] { 2, 0, 1, 3 } }, // one item in order
                { new[] { l, r, r, r }, null, null, null, new[] { 3, 2, 1 }, null, new[] { 3, 2, 1, 0 } }, // full reverse order
                // local and remote, note that results will be interleaved (odd but expected)
                { new[] { l, l, r, r }, null, null, new[] { 1 }, new[] { 3 }, null, new[] { 1, 3, 0, 2 } }, // one item in each order
                { new[] { l, l, l, r, r, r }, null, null, new[] { 2, 1, 0 }, new[] { 5, 4, 3 }, null, new[] { 2, 5, 1, 4, 0, 3 } }, // full reverse order

                // IHasOrder ordering (not interleaved, doesn't care about types)
                { new[] { l, l, r, r }, null, null, null, null, new int?[] { 2, null, 1, null }, new[] { 2, 0, 1, 3 } }, // partially defined
                { new[] { l, l, r, r }, null, null, null, null, new int?[] { 3, 2, 1, 0 }, new[] { 3, 2, 1, 0 } }, // full reverse order

                // multiple orders set
                { new[] { l, l, l, r, r, r }, new[] { 1 }, new[] { 4 }, new[] { 2, 1, 0 }, new[] { 5, 4, 3 }, null, new[] { 1, 4, 0, 2, 3, 5 } }, // partial library order first, server order ignored
                { new[] { l, l, l }, new[] { 1 }, null, null, null, new int?[] { 2, 0, 1 }, new[] { 1, 2, 0 } }, // library order first, then orderby
                { new[] { l, l, l, r, r, r }, new[] { 2, 1, 0 }, new[] { 5, 4, 3 }, new[] { 1, 2, 0 }, new[] { 4, 5, 3 }, new int?[] { 5, 4, 1, 6, 3, 2 }, new[] { 2, 5, 4, 1, 0, 3 } }, // library order wins (with orderby between local/remote)
            };
        }

    }
}
