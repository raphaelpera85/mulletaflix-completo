using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Providers;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace MulletaFlix.Providers.Tests.Manager
{
    [Collection("LibraryManagerTests")]
    public partial class ItemImageProviderTests
    {
        [Theory]
        [InlineData(ImageType.Primary, 1, false)]
        [InlineData(ImageType.Backdrop, 2, false)]
        [InlineData(ImageType.Primary, 1, true)]
        [InlineData(ImageType.Backdrop, 2, true)]
        public async Task RefreshImages_PopulatedItemPopulatedProviderDynamic_UpdatesImagesIfForced(ImageType imageType, int imageCount, bool forceRefresh)
        {
            var item = GetItemWithImages(imageType, imageCount, false);

            var libraryOptions = GetLibraryOptions(item, imageType, imageCount);

            var imageResponse = new DynamicImageResponse
            {
                HasImage = true,
                Format = ImageFormat.Jpg,
                Path = "url path",
                Protocol = MediaProtocol.Http
            };

            var dynamicProvider = new Mock<IDynamicImageProvider>(MockBehavior.Strict);
            dynamicProvider.Setup(rp => rp.Name).Returns("MockDynamicProvider");
            dynamicProvider.Setup(rp => rp.GetSupportedImages(item))
                .Returns(new[] { imageType });
            dynamicProvider.Setup(rp => rp.GetImage(item, imageType, It.IsAny<CancellationToken>()))
                .ReturnsAsync(imageResponse);

            var refreshOptions = forceRefresh
                ? new ImageRefreshOptions(Mock.Of<IDirectoryService>())
                {
                    ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                    ReplaceAllImages = true
                }
                : new ImageRefreshOptions(Mock.Of<IDirectoryService>());

            var itemImageProvider = GetItemImageProvider(null, new Mock<IFileSystem>());
            var result = await itemImageProvider.RefreshImages(item, libraryOptions, new List<IImageProvider> { dynamicProvider.Object }, refreshOptions, CancellationToken.None);

            Assert.Equal(forceRefresh, result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            if (forceRefresh)
            {
                // replaces multi-types
                Assert.Single(item.GetImages(imageType));
            }
            else
            {
                // adds to multi-types if room
                Assert.Equal(imageCount, item.GetImages(imageType).Count());
            }
        }

        [Fact]
        public async Task RefreshImages_DynamicHttpImage_SetsProviderName()
        {
            var item = new Video { PreferredMetadataLanguage = "pt-BR" };
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var imageResponse = new DynamicImageResponse
            {
                HasImage = true,
                Format = ImageFormat.Jpg,
                Path = "https://images.example.test/dynamic.jpg",
                Protocol = MediaProtocol.Http
            };
            var dynamicProvider = new Mock<IDynamicImageProvider>(MockBehavior.Strict);
            dynamicProvider.Setup(provider => provider.Name).Returns("MockDynamicProvider");
            dynamicProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            dynamicProvider.Setup(provider => provider.GetImage(item, ImageType.Primary, It.IsAny<CancellationToken>()))
                .ReturnsAsync(imageResponse);

            var itemImageProvider = GetItemImageProvider(null, new Mock<IFileSystem>());
            await itemImageProvider.RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { dynamicProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal("MockDynamicProvider", item.GetImageInfo(ImageType.Primary, 0)!.ProviderName);
        }

        [Fact]
        public async Task RefreshImages_DynamicStreamImage_SetsProviderName()
        {
            var item = new Video { PreferredMetadataLanguage = "pt-BR" };
            var dynamicProvider = new Mock<IDynamicImageProvider>(MockBehavior.Strict);
            dynamicProvider.Setup(provider => provider.Name).Returns("MockDynamicProvider");
            dynamicProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            dynamicProvider.Setup(provider => provider.GetImage(item, ImageType.Primary, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DynamicImageResponse
                {
                    HasImage = true,
                    Format = ImageFormat.Jpg,
                    Stream = new MemoryStream([1, 2, 3])
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Primary,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = "dynamic-primary.jpg", Type = type }, 0))
                .Returns(Task.CompletedTask);

            await GetItemImageProvider(providerManager.Object, new Mock<IFileSystem>()).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Primary, 1),
                [dynamicProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal("MockDynamicProvider", item.GetImageInfo(ImageType.Primary, 0)!.ProviderName);
        }

        [Fact]
        public async Task RefreshImages_DynamicBackdropIsNotClassifiedAsStaleRemoteImage()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "dynamic-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockDynamicProvider"
                },
                0);
            var previousMediaSourceManager = BaseItem.MediaSourceManager;
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            try
            {
                var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
                remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
                remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);

                var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
                providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                        item,
                        It.IsAny<RemoteImageQuery>(),
                        It.IsAny<CancellationToken>()))
                    .ReturnsAsync([
                        new RemoteImageInfo
                        {
                            ProviderName = "MockRemoteProvider",
                            Language = "pt",
                            Type = ImageType.Backdrop,
                            Url = "remote-backdrop"
                        }
                    ]);

                var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
                fileSystem.Setup(fs => fs.DeleteFile(It.IsAny<string>()));
                var result = await GetItemImageProvider(providerManager.Object, fileSystem).RefreshImages(
                    item,
                    GetLibraryOptions(item, ImageType.Backdrop, 1),
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    CancellationToken.None);

                Assert.False(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
                Assert.Equal("dynamic-backdrop.jpg", item.GetImageInfo(ImageType.Backdrop, 0)!.Path);
                remoteProvider.Verify(provider => provider.GetImageResponse(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            }
            finally
            {
                BaseItem.MediaSourceManager = previousMediaSourceManager;
            }
        }

        [Fact]
        public async Task RefreshImages_DynamicImageWithoutPath_SetsProviderName()
        {
            var item = new Video();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var imageResponse = new DynamicImageResponse
            {
                HasImage = true,
                Format = ImageFormat.Jpg,
                Path = string.Format(CultureInfo.InvariantCulture, _testDataImagePath, 0),
                Protocol = MediaProtocol.File
            };
            var dynamicProvider = new Mock<IDynamicImageProvider>(MockBehavior.Strict);
            dynamicProvider.Setup(provider => provider.Name).Returns("MockDynamicProvider");
            dynamicProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            dynamicProvider.Setup(provider => provider.GetImage(item, ImageType.Primary, It.IsAny<CancellationToken>()))
                .ReturnsAsync(imageResponse);
            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    ImageType.Primary,
                    null,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, string, string, ImageType, int?, bool?, CancellationToken>((savedItem, path, _, imageType, _, _, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = path, Type = imageType }, 0))
                .Returns(Task.CompletedTask);

            var itemImageProvider = GetItemImageProvider(providerManager.Object, null);
            await itemImageProvider.RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { dynamicProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal("MockDynamicProvider", item.GetImageInfo(ImageType.Primary, 0)!.ProviderName);
        }

        [Fact]
        public async Task RefreshImages_AllRemoteProvidersFail_ReportsFailureWithoutAdvancingRefresh()
        {
            var item = new Video();
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("FailingRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new AggregateException(new InvalidOperationException("provider unavailable")));

            var result = await GetItemImageProvider(providerManager.Object, new Mock<IFileSystem>()).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Primary, 1),
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal(1, result.Failures);
            Assert.Equal(ItemUpdateType.None, result.UpdateType);
        }

        [Fact]
        public async Task RefreshImages_EmptyItemUsesGlobalPreferredLanguage()
        {
            var item = new Video { Path = "file:///non-empty path" };
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var previousLibraryManager = BaseItem.LibraryManager;
            var previousConfigurationManager = BaseItem.ConfigurationManager;
            var previousFileSystem = BaseItem.FileSystem;
            var previousMediaSourceManager = BaseItem.MediaSourceManager;
            var libraryManager = new Mock<ILibraryManager>();
            libraryManager.Setup(manager => manager.GetCollectionFolders(item)).Returns([]);
            libraryManager.Setup(manager => manager.GetLibraryOptions(item)).Returns(libraryOptions);
            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.SetupGet(manager => manager.Configuration).Returns(new ServerConfiguration
            {
                PreferredMetadataLanguage = "pt-BR",
                MetadataCountryCode = "BR"
            });
            BaseItem.LibraryManager = libraryManager.Object;
            BaseItem.ConfigurationManager = configurationManager.Object;
            BaseItem.FileSystem = Mock.Of<IFileSystem>();
            var mediaSourceManager = new Mock<IMediaSourceManager>();
            mediaSourceManager.Setup(manager => manager.GetPathProtocol(It.IsAny<string>())).Returns(MediaProtocol.File);
            BaseItem.MediaSourceManager = mediaSourceManager.Object;

            Assert.Equal("pt-BR", item.GetPreferredMetadataLanguage());

            try
            {
                var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
                remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
                remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
                remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-primary", It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-primary.jpg"),
                        Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                    });
                var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
                providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                        item,
                        It.IsAny<RemoteImageQuery>(),
                        It.IsAny<CancellationToken>()))
                    .ReturnsAsync([
                        new RemoteImageInfo
                        {
                            ProviderName = "MockRemoteProvider",
                            Language = "en",
                            Type = ImageType.Primary,
                            Url = "english-primary"
                        },
                        new RemoteImageInfo
                        {
                            ProviderName = "MockRemoteProvider",
                            Language = "pt",
                            Type = ImageType.Primary,
                            Url = "portuguese-primary"
                        }
                    ]);
                providerManager.Setup(manager => manager.SaveImage(
                        item,
                        It.IsAny<Stream>(),
                        MediaTypeNames.Image.Jpeg,
                        ImageType.Primary,
                        null,
                        It.IsAny<CancellationToken>()))
                    .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                        savedItem.SetImage(new ItemImageInfo { Path = "portuguese-primary.jpg", Type = type }, 0))
                    .Returns(Task.CompletedTask);

                var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                    item,
                    libraryOptions,
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    CancellationToken.None);

                providerManager.Verify(
                    manager => manager.GetAvailableRemoteImages(
                        item,
                        It.IsAny<RemoteImageQuery>(),
                        It.IsAny<CancellationToken>()),
                    Times.Once());

                Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
                Assert.Equal("portuguese-primary.jpg", item.GetImageInfo(ImageType.Primary, 0)!.Path);
                remoteProvider.Verify(provider => provider.GetImageResponse("portuguese-primary", It.IsAny<CancellationToken>()), Times.Once);
                remoteProvider.Verify(provider => provider.GetImageResponse("english-primary", It.IsAny<CancellationToken>()), Times.Never);
            }
            finally
            {
                BaseItem.LibraryManager = previousLibraryManager;
                BaseItem.ConfigurationManager = previousConfigurationManager;
                BaseItem.FileSystem = previousFileSystem;
                BaseItem.MediaSourceManager = previousMediaSourceManager;
            }
        }

        [Theory]
        [InlineData(ImageType.Primary, 1, true, MediaProtocol.Http)]
        [InlineData(ImageType.Backdrop, 2, true, MediaProtocol.Http)]
        [InlineData(ImageType.Primary, 1, true, MediaProtocol.File)]
        [InlineData(ImageType.Backdrop, 2, true, MediaProtocol.File)]
        [InlineData(ImageType.Primary, 1, false, MediaProtocol.File)]
        [InlineData(ImageType.Backdrop, 2, false, MediaProtocol.File)]
        public async Task RefreshImages_EmptyItemPopulatedProviderDynamic_AddsImages(ImageType imageType, int imageCount, bool responseHasPath, MediaProtocol protocol)
        {
            // Has to exist for querying DateModified time on file, results stored but not checked so not populating
            BaseItem.FileSystem = Mock.Of<IFileSystem>();

            var item = new Video { PreferredMetadataLanguage = "pt-BR" };

            var libraryOptions = GetLibraryOptions(item, imageType, imageCount);

            // Path must exist if set: is read in as a stream by AsyncFile.OpenRead
            var imageResponse = new DynamicImageResponse
            {
                HasImage = true,
                Format = ImageFormat.Jpg,
                Path = responseHasPath ? string.Format(CultureInfo.InvariantCulture, _testDataImagePath, 0) : null,
                Protocol = protocol
            };

            var dynamicProvider = new Mock<IDynamicImageProvider>(MockBehavior.Strict);
            dynamicProvider.Setup(rp => rp.Name).Returns("MockDynamicProvider");
            dynamicProvider.Setup(rp => rp.GetSupportedImages(item))
                .Returns(new[] { imageType });
            dynamicProvider.Setup(rp => rp.GetImage(item, imageType, It.IsAny<CancellationToken>()))
                .ReturnsAsync(imageResponse);

            var refreshOptions = new ImageRefreshOptions(Mock.Of<IDirectoryService>());

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(pm => pm.SaveImage(item, It.IsAny<Stream>(), It.IsAny<string>(), imageType, It.IsAny<int?>(), It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((callbackItem, _, _, callbackType, _, _) => callbackItem.SetImagePath(callbackType, 0, new FileSystemMetadata()))
                .Returns(Task.CompletedTask);
            providerManager.Setup(pm => pm.SaveImage(item, It.IsAny<string>(), It.IsAny<string>(), imageType, 0, null, It.IsAny<CancellationToken>()))
                .Callback<BaseItem, string, string, ImageType, int?, bool?, CancellationToken>((callbackItem, _, _, callbackType, _, _, _) => callbackItem.SetImagePath(callbackType, 0, new FileSystemMetadata()))
                .Returns(Task.CompletedTask);
            var itemImageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await itemImageProvider.RefreshImages(item, libraryOptions, new List<IImageProvider> { dynamicProvider.Object }, refreshOptions, CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            // dynamic provider unable to return multiple images
            Assert.Single(item.GetImages(imageType));
            if (protocol == MediaProtocol.Http)
            {
                Assert.Equal(imageResponse.Path, item.GetImagePath(imageType, 0));
            }
        }

        [Theory]
        [InlineData(ImageType.Primary, 1, false)]
        [InlineData(ImageType.Backdrop, 1, false)]
        [InlineData(ImageType.Backdrop, 2, false)]
        [InlineData(ImageType.Primary, 1, true)]
        [InlineData(ImageType.Backdrop, 1, true)]
        [InlineData(ImageType.Backdrop, 2, true)]
        public async Task RefreshImages_PopulatedItemPopulatedProviderRemote_UpdatesImagesIfForced(ImageType imageType, int imageCount, bool forceRefresh)
        {
            var item = GetItemWithImages(imageType, imageCount, false);

            var libraryOptions = GetLibraryOptions(item, imageType, imageCount);

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(rp => rp.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(rp => rp.GetSupportedImages(item))
                .Returns(new[] { imageType });

            var refreshOptions = forceRefresh
                ? new ImageRefreshOptions(Mock.Of<IDirectoryService>())
                {
                    ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                    ReplaceAllImages = true
                }
                : new ImageRefreshOptions(Mock.Of<IDirectoryService>());

            var remoteInfo = new RemoteImageInfo[imageCount];
            for (int i = 0; i < imageCount; i++)
            {
                remoteInfo[i] = new RemoteImageInfo
                {
                    Type = imageType,
                    Url = "image url " + i
                };
            }

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(pm => pm.GetAvailableRemoteImages(It.IsAny<BaseItem>(), It.IsAny<RemoteImageQuery>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(remoteInfo);
            var itemImageProvider = GetItemImageProvider(providerManager.Object, new Mock<IFileSystem>());
            var result = await itemImageProvider.RefreshImages(item, libraryOptions, new List<IImageProvider> { remoteProvider.Object }, refreshOptions, CancellationToken.None);

            Assert.Equal(forceRefresh, result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(imageCount, item.GetImages(imageType).Count());
            foreach (var image in item.GetImages(imageType))
            {
                if (forceRefresh)
                {
                    Assert.Matches("image url [0-9]", image.Path);
                }
                else
                {
                    Assert.DoesNotMatch("image url [0-9]", image.Path);
                }
            }
        }

        [Fact]
        public async Task RefreshImages_RemoteStubWithoutProviderName_UsesRemoteProviderName()
        {
            var item = new Video { PreferredMetadataLanguage = "pt-BR" };
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        Type = ImageType.Primary,
                        Url = "https://images.example/poster.jpg",
                        Language = "pt"
                    }
                ]);

            await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                libraryOptions,
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal("MockRemoteProvider", item.GetImageInfo(ImageType.Primary, 0)!.ProviderName);
            Assert.Equal("pt", item.GetImageInfo(ImageType.Primary, 0)!.Language);
        }

        [Fact]
        public async Task RefreshImages_SingularNonHttpFailureContinuesWithNextCandidate()
        {
            var item = new Video { Path = "file:///non-empty path", PreferredMetadataLanguage = "pt-BR" };
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var previousMediaSourceManager = BaseItem.MediaSourceManager;
            var mediaSourceManager = new Mock<IMediaSourceManager>();
            mediaSourceManager.Setup(manager => manager.GetPathProtocol(It.IsAny<string>())).Returns(MediaProtocol.File);
            BaseItem.MediaSourceManager = mediaSourceManager.Object;
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            remoteProvider.Setup(provider => provider.GetImageResponse("broken", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new IOException("temporary read failure"));
            remoteProvider.Setup(provider => provider.GetImageResponse("working", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/working.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(item, It.IsAny<RemoteImageQuery>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo { Type = ImageType.Primary, Url = "broken" },
                    new RemoteImageInfo { Type = ImageType.Primary, Url = "working" }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Primary,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = "working.jpg", Type = type }, 0))
                .Returns(Task.CompletedTask);

            try
            {
                var result = await GetItemImageProvider(providerManager.Object, new Mock<IFileSystem>()).RefreshImages(
                    item,
                    libraryOptions,
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    CancellationToken.None);

                Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
                Assert.Equal("working.jpg", item.GetImagePath(ImageType.Primary, 0));
                remoteProvider.Verify(provider => provider.GetImageResponse("broken", It.IsAny<CancellationToken>()), Times.Once);
                remoteProvider.Verify(provider => provider.GetImageResponse("working", It.IsAny<CancellationToken>()), Times.Once);
            }
            finally
            {
                BaseItem.MediaSourceManager = previousMediaSourceManager;
            }
        }

        [Fact]
        public async Task RefreshImages_RemoteProviders_SelectLocalizedCandidateAcrossProviders()
        {
            var item = new Video { PreferredMetadataLanguage = "pt-BR" };
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var englishProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            englishProvider.Setup(provider => provider.Name).Returns("EnglishProvider");
            englishProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            var portugueseProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            portugueseProvider.Setup(provider => provider.Name).Returns("PortugueseProvider");
            portugueseProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages && string.IsNullOrEmpty(query.ProviderName)),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                {
                    ProviderName = "PortugueseProvider",
                    Language = "pt",
                    Type = ImageType.Primary,
                    Url = "localized-image"
                }
                ]);

            var itemImageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await itemImageProvider.RefreshImages(
                item,
                libraryOptions,
                [englishProvider.Object, portugueseProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            providerManager.Verify(
                manager => manager.GetAvailableRemoteImages(
                item,
                It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages && string.IsNullOrEmpty(query.ProviderName)),
                It.IsAny<CancellationToken>()),
                Times.Once);
            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.True(item.HasImage(ImageType.Primary));
        }

        [Theory]
        [InlineData("en")]
        [InlineData(null)]
        public async Task RefreshImages_ReplacesKnownRemotePosterWithoutPreferredLanguageWhenPreferredLanguageIsAvailable(string existingLanguage)
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english.jpg",
                    Type = ImageType.Primary,
                    ProviderName = "MockRemoteProvider",
                    Language = existingLanguage
                },
                0);
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item))
                .Returns([ImageType.Primary]);

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Primary,
                        Url = "https://images.example/portuguese.jpg"
                    }
                ]);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                libraryOptions,
                new[] { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal("https://images.example/portuguese.jpg", item.GetImageInfo(ImageType.Primary, 0)!.Path);
            Assert.Equal("pt", item.GetImageInfo(ImageType.Primary, 0)!.Language);
            Assert.Equal("MockRemoteProvider", item.GetImageInfo(ImageType.Primary, 0)!.ProviderName);
        }

        [Fact]
        public async Task RefreshImages_DownloadsPreferredLanguageImageAndPreservesProvenance()
        {
            var item = new Video { Path = "non-empty path", PreferredMetadataLanguage = "pt-BR" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("PortugueseProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            remoteProvider.Setup(provider => provider.GetImageResponse(
                    "https://images.example/poster-pt.jpg",
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/poster-pt.jpg"),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new RemoteImageInfo
                    {
                        ProviderName = "PortugueseProvider",
                        Language = "pt",
                        Type = ImageType.Primary,
                        Url = "https://images.example/poster-pt.jpg"
                    }
                });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Primary,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((imageItem, _, _, imageType, _, _) =>
                    imageItem.SetImage(new ItemImageInfo { Path = "C:\\metadata\\poster.jpg", Type = imageType }, 0))
                .Returns(Task.CompletedTask);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                libraryOptions,
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            var savedImage = item.GetImageInfo(ImageType.Primary, 0)!;
            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal("C:\\metadata\\poster.jpg", savedImage.Path);
            Assert.Equal("PortugueseProvider", savedImage.ProviderName);
            Assert.Equal("pt", savedImage.Language);
            remoteProvider.Verify(
                provider => provider.GetImageResponse(
                    "https://images.example/poster-pt.jpg",
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task RefreshImages_PrefersLocalizedBackdropOverLanguageNeutralBackdrop()
        {
            var item = new Video
            {
                Path = "non-empty path",
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            var previousMediaSourceManager = BaseItem.MediaSourceManager;
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("neutral-backdrop", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/neutral-backdrop.jpg"),
                    Content = new StringContent("neutral image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop.jpg"),
                    Content = new StringContent("localized image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop"
                    },
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Type = ImageType.Backdrop,
                        Url = "neutral-backdrop"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "localized-backdrop.jpg",
                            Type = type
                        },
                        0))
                .Returns(Task.CompletedTask);

            try
            {
                var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                    item,
                    GetLibraryOptions(item, ImageType.Backdrop, 1),
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    CancellationToken.None);

                Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
                remoteProvider.Verify(
                    provider => provider.GetImageResponse("portuguese-backdrop", It.IsAny<CancellationToken>()),
                    Times.Once);
                remoteProvider.Verify(
                    provider => provider.GetImageResponse("neutral-backdrop", It.IsAny<CancellationToken>()),
                    Times.Never);
            }
            finally
            {
                BaseItem.MediaSourceManager = previousMediaSourceManager;
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public async Task RefreshImages_ReplacesStaleRemoteBackdropAndPreservesManualBackdrop(int backdropLimit)
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "manual-backdrop.jpg",
                    Type = ImageType.Backdrop
                },
                1);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "portuguese-backdrop.jpg",
                            Type = type
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Backdrop, backdropLimit),
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(2, item.GetImages(ImageType.Backdrop).Count());
            Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "manual-backdrop.jpg");
            Assert.Contains(item.GetImages(ImageType.Backdrop), image =>
                image.ProviderName == "MockRemoteProvider" && image.Language == "pt");
            Assert.DoesNotContain(item.GetImages(ImageType.Backdrop), image => image.Language == "en");
        }

        [Fact]
        public async Task RefreshImages_DeletesReplacedRemoteLocalBackdropButPreservesManualFile()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "old-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "manual-backdrop.jpg",
                    Type = ImageType.Backdrop
                },
                1);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var previousLibraryManager = BaseItem.LibraryManager;
            var libraryManager = new Mock<ILibraryManager>(MockBehavior.Strict);
            libraryManager.Setup(manager => manager.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([item]);
            BaseItem.LibraryManager = libraryManager.Object;

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "portuguese-backdrop.jpg",
                            Type = type,
                            ProviderName = "MockRemoteProvider",
                            Language = "pt"
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            fileSystem.Setup(fs => fs.DeleteFile(It.IsAny<string>()));
            var result = await GetItemImageProvider(providerManager.Object, fileSystem).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Backdrop, 1),
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            fileSystem.Verify(fs => fs.DeleteFile("old-backdrop.jpg"), Times.Once);
            fileSystem.Verify(fs => fs.DeleteFile("manual-backdrop.jpg"), Times.Never);
            BaseItem.LibraryManager = previousLibraryManager;
        }

        [Fact]
        public async Task RefreshImages_DoesNotDeleteReplacedImageReferencedByAnotherImageType()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "shared-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "shared-backdrop.jpg",
                    Type = ImageType.Primary,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var otherItem = new Video { Id = Guid.NewGuid() };
            otherItem.SetImage(new ItemImageInfo { Path = "shared-backdrop.jpg", Type = ImageType.Backdrop }, 0);
            var previousLibraryManager = BaseItem.LibraryManager;
            var libraryManager = new Mock<ILibraryManager>(MockBehavior.Strict);
            libraryManager.Setup(manager => manager.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([item, otherItem]);
            BaseItem.LibraryManager = libraryManager.Object;

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "portuguese-backdrop.jpg",
                            Type = type,
                            ProviderName = "MockRemoteProvider",
                            Language = "pt"
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            fileSystem.Setup(fs => fs.DeleteFile(It.IsAny<string>()));
            try
            {
                await GetItemImageProvider(providerManager.Object, fileSystem).RefreshImages(
                    item,
                    GetLibraryOptions(item, ImageType.Backdrop, 1),
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    CancellationToken.None);

                fileSystem.Verify(fs => fs.DeleteFile("shared-backdrop.jpg"), Times.Never);
                Assert.Contains(item.ImageInfos, image => image.Type == ImageType.Primary && image.Path == "shared-backdrop.jpg");
            }
            finally
            {
                BaseItem.LibraryManager = previousLibraryManager;
            }
        }

        [Fact]
        public async Task RefreshImages_DeleteFailureStillDetachesReplacedImage()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "old-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var previousLibraryManager = BaseItem.LibraryManager;
            var libraryManager = new Mock<ILibraryManager>(MockBehavior.Strict);
            libraryManager.Setup(manager => manager.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([item]);
            BaseItem.LibraryManager = libraryManager.Object;

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "portuguese-backdrop.jpg",
                            Type = type,
                            ProviderName = "MockRemoteProvider",
                            Language = "pt"
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            fileSystem.Setup(fs => fs.DeleteFile(It.IsAny<string>())).Throws(new IOException("sharing violation"));
            try
            {
                await GetItemImageProvider(providerManager.Object, fileSystem).RefreshImages(
                    item,
                    GetLibraryOptions(item, ImageType.Backdrop, 1),
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    CancellationToken.None);

                Assert.DoesNotContain(item.GetImages(ImageType.Backdrop), image => image.Path == "old-backdrop.jpg");
                Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "portuguese-backdrop.jpg");
            }
            finally
            {
                BaseItem.LibraryManager = previousLibraryManager;
            }
        }

        [Fact]
        public async Task RefreshImages_DoesNotReplaceNonPreferredBackdropWithEnglishFallback()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "english-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "french-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "fr"
                },
                1);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("english replacement", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/english-replacement.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "en",
                        Type = ImageType.Backdrop,
                        Url = "english replacement"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "english-replacement.jpg",
                            Type = type,
                            ProviderName = "MockRemoteProvider",
                            Language = "en"
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Backdrop, 2),
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            remoteProvider.Verify(provider => provider.GetImageResponse("english replacement", It.IsAny<CancellationToken>()), Times.Never);
            Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "english-backdrop.jpg");
            Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "french-backdrop.jpg");
            Assert.DoesNotContain(item.GetImages(ImageType.Backdrop), image => image.Path == "english-replacement.jpg");
        }

        [Fact]
        public async Task RefreshImages_ReplacesMultipleStaleRemoteBackdropsBeforePruning()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english-backdrop-1.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english-backdrop-2.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                1);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "manual-backdrop.jpg",
                    Type = ImageType.Backdrop
                },
                2);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop-1.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop-2", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop-2.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop-1"
                    },
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop-2"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "portuguese-backdrop-" + savedItem.GetImages(type).Count() + ".jpg",
                            Type = type
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Backdrop, 1),
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(3, item.GetImages(ImageType.Backdrop).Count());
            Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "manual-backdrop.jpg");
            Assert.Equal(2, item.GetImages(ImageType.Backdrop).Count(image => image.Language == "pt"));
            Assert.DoesNotContain(item.GetImages(ImageType.Backdrop), image => image.Language == "en");
        }

        [Fact]
        public async Task RefreshImages_ReplacesStaleBackdropsWithoutExceedingConfiguredLimit()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english-backdrop-1.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english-backdrop-2.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                1);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop-1.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop-2", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop-2.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop-1"
                    },
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop-2"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "portuguese-backdrop-" + savedItem.GetImages(type).Count() + ".jpg",
                            Type = type
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Backdrop, 1),
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(2, item.GetImages(ImageType.Backdrop).Count());
            Assert.Equal(1, item.GetImages(ImageType.Backdrop).Count(image => image.Language == "pt"));
            Assert.Equal(1, item.GetImages(ImageType.Backdrop).Count(image => image.Language == "en"));
            remoteProvider.Verify(provider => provider.GetImageResponse("portuguese-backdrop-1", It.IsAny<CancellationToken>()), Times.Once);
            remoteProvider.Verify(provider => provider.GetImageResponse("portuguese-backdrop-2", It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task RefreshImages_PartialBackdropReplacementKeepsUnreplacedStaleBackdrop()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR",
                Path = "non-empty path"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english-backdrop-1.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english-backdrop-2.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                1);
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "manual-backdrop.jpg",
                    Type = ImageType.Backdrop
                },
                2);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop-1", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/portuguese-backdrop-1.jpg"),
                    Content = new StringContent("image", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });
            remoteProvider.Setup(provider => provider.GetImageResponse("portuguese-backdrop-2", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NotFound));

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop-1"
                    },
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "pt",
                        Type = ImageType.Backdrop,
                        Url = "portuguese-backdrop-2"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(
                        new ItemImageInfo
                        {
                            Path = "portuguese-backdrop.jpg",
                            Type = type
                        },
                        savedItem.GetImages(type).Count()))
                .Returns(Task.CompletedTask);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Backdrop, 1),
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(3, item.GetImages(ImageType.Backdrop).Count());
            Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "manual-backdrop.jpg");
            Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "portuguese-backdrop.jpg");
            Assert.Contains(item.GetImages(ImageType.Backdrop), image => image.Path == "https://images.example/english-backdrop-2.jpg");
            Assert.DoesNotContain(item.GetImages(ImageType.Backdrop), image => image.Path == "https://images.example/english-backdrop-1.jpg");
            remoteProvider.Verify(provider => provider.GetImageResponse("portuguese-backdrop-1", It.IsAny<CancellationToken>()), Times.Once);
            remoteProvider.Verify(provider => provider.GetImageResponse("portuguese-backdrop-2", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData("en")]
        [InlineData(null)]
        public async Task RefreshImages_UsesGlobalPreferredLanguageWhenReplacingKnownRemotePosterWithoutLanguage(string existingLanguage)
        {
            var item = new Video();
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english.jpg",
                    Type = ImageType.Primary,
                    ProviderName = "MockRemoteProvider",
                    Language = existingLanguage
                },
                0);
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var previousLibraryManager = BaseItem.LibraryManager;
            var previousConfigurationManager = BaseItem.ConfigurationManager;
            var libraryManager = new Mock<ILibraryManager>();
            libraryManager.Setup(manager => manager.GetCollectionFolders(item)).Returns([]);
            libraryManager.Setup(manager => manager.GetLibraryOptions(item)).Returns(libraryOptions);
            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.SetupGet(manager => manager.Configuration).Returns(new ServerConfiguration
            {
                PreferredMetadataLanguage = "pt-BR",
                MetadataCountryCode = "BR"
            });
            BaseItem.LibraryManager = libraryManager.Object;
            BaseItem.ConfigurationManager = configurationManager.Object;

            try
            {
                var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
                remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
                remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
                var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
                providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                        item,
                        It.IsAny<RemoteImageQuery>(),
                        It.IsAny<CancellationToken>()))
                    .ReturnsAsync([
                        new RemoteImageInfo
                        {
                            ProviderName = "MockRemoteProvider",
                            Language = "pt",
                            Type = ImageType.Primary,
                            Url = "https://images.example/portuguese.jpg"
                        }
                    ]);

                var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                    item,
                    libraryOptions,
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    CancellationToken.None);

                Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
                Assert.Equal("https://images.example/portuguese.jpg", item.GetImageInfo(ImageType.Primary, 0)!.Path);
            }
            finally
            {
                BaseItem.LibraryManager = previousLibraryManager;
                BaseItem.ConfigurationManager = previousConfigurationManager;
            }
        }

        [Fact]
        public async Task RefreshImages_KeepsKnownEnglishPosterWhenPreferredLanguageIsUnavailable()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/english.jpg",
                    Type = ImageType.Primary,
                    ProviderName = "MockRemoteProvider",
                    Language = "en"
                },
                0);
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "en",
                        Type = ImageType.Primary,
                        Url = "https://images.example/english-new.jpg"
                    }
                ]);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                libraryOptions,
                new[] { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.False(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal("https://images.example/english.jpg", item.GetImageInfo(ImageType.Primary, 0)!.Path);
        }

        [Fact]
        public async Task RefreshImages_DoesNotReplaceKnownNonPreferredPosterWithEnglishFallback()
        {
            var item = new Video
            {
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "https://images.example/korean.jpg",
                    Type = ImageType.Primary,
                    ProviderName = "MockRemoteProvider",
                    Language = "ko"
                },
                0);
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            remoteProvider.Setup(provider => provider.GetImageResponse("english image", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/english.jpg"),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new RemoteImageInfo
                    {
                        ProviderName = "MockRemoteProvider",
                        Language = "en",
                        Type = ImageType.Primary,
                        Url = "english image"
                    }
                ]);
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Primary,
                    null,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = "english.jpg", Type = type }, 0))
                .Returns(Task.CompletedTask);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                libraryOptions,
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            remoteProvider.Verify(provider => provider.GetImageResponse("english image", It.IsAny<CancellationToken>()), Times.Never);
            Assert.False(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal("https://images.example/korean.jpg", item.GetImageInfo(ImageType.Primary, 0)!.Path);
            Assert.Equal("ko", item.GetImageInfo(ImageType.Primary, 0)!.Language);
            Assert.Equal("MockRemoteProvider", item.GetImageInfo(ImageType.Primary, 0)!.ProviderName);
        }

        [Fact]
        public async Task RefreshImages_PreservesExistingImageWithoutKnownRemoteProvenance()
        {
            var item = new Video();
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "manual-poster.jpg",
                    Type = ImageType.Primary
                },
                0);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);

            var result = await GetItemImageProvider(providerManager.Object, null).RefreshImages(
                item,
                GetLibraryOptions(item, ImageType.Primary, 1),
                new[] { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.False(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal("manual-poster.jpg", item.GetImageInfo(ImageType.Primary, 0)!.Path);
            providerManager.VerifyNoOtherCalls();
        }

        [Fact]
        public void SetImage_ClearsRemoteProvenanceWhenReplacingWithManualImage()
        {
            var item = new Video();
            item.SetImage(
                new ItemImageInfo
                {
                    Path = "downloaded-poster.jpg",
                    Type = ImageType.Primary,
                    ProviderName = "TheMovieDb",
                    Language = "en"
                },
                0);

            item.SetImage(
                new ItemImageInfo
                {
                    Path = "manual-poster.jpg",
                    Type = ImageType.Primary
                },
                0);

            Assert.Null(item.GetImageInfo(ImageType.Primary, 0)!.ProviderName);
            Assert.Null(item.GetImageInfo(ImageType.Primary, 0)!.Language);
        }

        [Theory]
        [InlineData(ImageType.Primary, 0, false)] // singular type only fetches if type is missing from item, no caching
        [InlineData(ImageType.Backdrop, 0, false)] // empty item, no cache to check
        [InlineData(ImageType.Backdrop, 1, false)] // populated item, cached so no download
        [InlineData(ImageType.Backdrop, 1, true)] // populated item, forced to download
        public async Task RefreshImages_NonStubItemPopulatedProviderRemote_DownloadsIfNecessary(ImageType imageType, int initialImageCount, bool fullRefresh)
        {
            var targetImageCount = 1;

            // Set path and media source manager so images will be downloaded (EnableImageStub will return false)
            var item = GetItemWithImages(imageType, initialImageCount, false);
            item.Path = "non-empty path";
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

            // seek 2 so it won't short-circuit out of downloading when populated
            var libraryOptions = GetLibraryOptions(item, imageType, 2);

            const string Content = "Content";
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(rp => rp.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(rp => rp.GetSupportedImages(item))
                .Returns(new[] { imageType });
            remoteProvider.Setup(rp => rp.GetImageResponse(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string url, CancellationToken _) => new HttpResponseMessage
                {
                    ReasonPhrase = url,
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent(Content, Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var refreshOptions = fullRefresh
                ? new ImageRefreshOptions(Mock.Of<IDirectoryService>())
                {
                    ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                    ReplaceAllImages = true
                }
                : new ImageRefreshOptions(Mock.Of<IDirectoryService>());

            var remoteInfo = new RemoteImageInfo[targetImageCount];
            for (int i = 0; i < targetImageCount; i++)
            {
                remoteInfo[i] = new RemoteImageInfo
                {
                    Type = imageType,
                    Url = "image url " + i
                };
            }

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(pm => pm.GetAvailableRemoteImages(It.IsAny<BaseItem>(), It.IsAny<RemoteImageQuery>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(remoteInfo);
            providerManager.Setup(pm => pm.SaveImage(item, It.IsAny<Stream>(), It.IsAny<string>(), imageType, It.IsAny<int?>(), It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((callbackItem, _, _, callbackType, _, _) =>
                    callbackItem.SetImagePath(callbackType, callbackItem.AllowsMultipleImages(callbackType) ? callbackItem.GetImages(callbackType).Count() : 0, new FileSystemMetadata()))
                .Returns(Task.CompletedTask);
            var fileSystem = new Mock<IFileSystem>();
            // match reported file size to image content length - condition for skipping already downloaded multi-images
            fileSystem.Setup(fs => fs.GetFileInfo(It.IsAny<string>()))
                .Returns(new FileSystemMetadata { Length = Content.Length });
            var itemImageProvider = GetItemImageProvider(providerManager.Object, fileSystem);
            var result = await itemImageProvider.RefreshImages(item, libraryOptions, new List<IImageProvider> { remoteProvider.Object }, refreshOptions, CancellationToken.None);

            Assert.Equal(initialImageCount == 0 || fullRefresh, result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(targetImageCount, item.GetImages(imageType).Count());
        }

        [Theory]
        [MemberData(nameof(GetImageTypesWithCount))]
        public async Task RefreshImages_EmptyItemPopulatedProviderRemoteExtras_LimitsImages(ImageType imageType, int imageCount)
        {
            var item = new Video();

            var libraryOptions = GetLibraryOptions(item, imageType, imageCount);

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(rp => rp.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(rp => rp.GetSupportedImages(item))
                .Returns(new[] { imageType });

            var refreshOptions = new ImageRefreshOptions(Mock.Of<IDirectoryService>());

            // populate remote with double the required images to verify count is trimmed to the library option count
            var remoteInfoCount = imageCount * 2;
            var remoteInfo = new RemoteImageInfo[remoteInfoCount];
            for (int i = 0; i < remoteInfoCount; i++)
            {
                remoteInfo[i] = new RemoteImageInfo
                {
                    Type = imageType,
                    Url = "image url " + i
                };
            }

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(pm => pm.GetAvailableRemoteImages(It.IsAny<BaseItem>(), It.IsAny<RemoteImageQuery>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(remoteInfo);
            var itemImageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await itemImageProvider.RefreshImages(item, libraryOptions, new List<IImageProvider> { remoteProvider.Object }, refreshOptions, CancellationToken.None);

            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            var actualImages = item.GetImages(imageType).ToList();
            Assert.Equal(imageCount, actualImages.Count);
            // images from the provider manager are sorted by preference (earlier images are higher priority) so we can verify that low url numbers are chosen
            foreach (var image in actualImages)
            {
                var index = int.Parse(NumbersRegex().Match(image.Path).ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture);
                Assert.True(index < imageCount);
            }
        }

        [Theory]
        [MemberData(nameof(GetImageTypesWithCount))]
        public async Task RefreshImages_PopulatedItemEmptyProviderRemoteFullRefresh_DoesntClearImages(ImageType imageType, int imageCount)
        {
            var item = GetItemWithImages(imageType, imageCount, false);

            var libraryOptions = GetLibraryOptions(item, imageType, imageCount);

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(rp => rp.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(rp => rp.GetSupportedImages(item))
                .Returns(new[] { imageType });

            var refreshOptions = new ImageRefreshOptions(Mock.Of<IDirectoryService>())
            {
                ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                ReplaceAllImages = true
            };

            var itemImageProvider = GetItemImageProvider(Mock.Of<IProviderManager>(), null);
            var result = await itemImageProvider.RefreshImages(item, libraryOptions, new List<IImageProvider> { remoteProvider.Object }, refreshOptions, CancellationToken.None);

            Assert.False(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(imageCount, item.GetImages(imageType).Count());
        }

        [Theory]
        [InlineData(9, false)]
        [InlineData(10, true)]
        [InlineData(null, true)]
        public async Task RefreshImages_ProviderRemote_FiltersByWidth(int? remoteImageWidth, bool expectedToUpdate)
        {
            var imageType = ImageType.Primary;

            var item = new Video();

            var libraryOptions = new LibraryOptions
            {
                TypeOptions = new[]
                {
                    new TypeOptions
                    {
                        Type = item.GetType().Name,
                        ImageOptions = new[]
                        {
                            new ImageOption
                            {
                                Type = imageType,
                                MinWidth = 10
                            }
                        }
                    }
                }
            };

            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(rp => rp.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(rp => rp.GetSupportedImages(item))
                .Returns(new[] { imageType });

            var refreshOptions = new ImageRefreshOptions(Mock.Of<IDirectoryService>());

            // set width on image from remote
            var remoteInfo = new[]
            {
                new RemoteImageInfo()
                {
                    Type = imageType,
                    Url = "image url",
                    Width = remoteImageWidth
                }
            };

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(pm => pm.GetAvailableRemoteImages(It.IsAny<BaseItem>(), It.IsAny<RemoteImageQuery>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(remoteInfo);
            var itemImageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await itemImageProvider.RefreshImages(item, libraryOptions, new List<IImageProvider> { remoteProvider.Object }, refreshOptions, CancellationToken.None);

            Assert.Equal(expectedToUpdate, result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RefreshImages_RemoteImageDownloadFailure_IsReportedForRetry(bool throwRequestException)
        {
            var item = new Video
            {
                Path = "non-empty path",
                PreferredMetadataLanguage = "pt-BR",
                PreferredMetadataCountryCode = "BR"
            };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns(new[] { ImageType.Primary });

            if (throwRequestException)
            {
                remoteProvider.Setup(provider => provider.GetImageResponse("image url", It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new HttpRequestException("Remote image request failed."));
            }
            else
            {
                remoteProvider.Setup(provider => provider.GetImageResponse("image url", It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = ImageType.Primary, Url = "image url" } });

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await imageProvider.RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.True(result.Failures > 0);
            Assert.False(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.False(item.HasImage(ImageType.Primary));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RefreshImages_RemoteImageFailure_RedactsUrlFromLogsAndError(bool throwRequestException)
        {
            var item = new Video { Path = "non-empty path" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            const string url = "https://alice:secret@provider.example/poster.jpg?api_key=token";
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns(new[] { ImageType.Primary });
            if (throwRequestException)
            {
                remoteProvider.Setup(provider => provider.GetImageResponse(url, It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new HttpRequestException($"Remote image request failed for {url}"));
            }
            else
            {
                remoteProvider.Setup(provider => provider.GetImageResponse(url, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = ImageType.Primary, Url = url } });

            var logger = new CapturingLogger();
            var result = await GetItemImageProvider(providerManager.Object, null, logger).RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            var logs = string.Join(Environment.NewLine, logger.Messages);
            Assert.Contains("[REDACTED_URL]", logs, StringComparison.Ordinal);
            Assert.DoesNotContain("alice", logs, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", logs, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("api_key=token", logs, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("alice", result.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", result.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("api_key=token", result.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData(ImageType.Primary, false)]
        [InlineData(ImageType.Primary, true)]
        [InlineData(ImageType.Backdrop, false)]
        [InlineData(ImageType.Backdrop, true)]
        public async Task RefreshImages_RemoteImageFailure_UsesNextCandidate(ImageType imageType, bool throwRequestException)
        {
            var item = new Video { Path = "non-empty path" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, imageType, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns(new[] { imageType });
            if (throwRequestException)
            {
                remoteProvider.Setup(provider => provider.GetImageResponse("unavailable image url", It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new HttpRequestException("Remote image request failed."));
            }
            else
            {
                remoteProvider.Setup(provider => provider.GetImageResponse("unavailable image url", It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }

            remoteProvider.Setup(provider => provider.GetImageResponse("fallback image url", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/poster.jpg"),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new RemoteImageInfo { Type = imageType, Url = "unavailable image url" },
                    new RemoteImageInfo { Type = imageType, Url = "fallback image url" }
                });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    imageType,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await imageProvider.RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            remoteProvider.Verify(
                provider => provider.GetImageResponse("fallback image url", It.IsAny<CancellationToken>()),
                Times.Once);
            providerManager.Verify(
                manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    imageType,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(imageType == ImageType.Primary ? 0 : 1, result.Failures);
        }

        [Fact]
        public async Task RefreshImages_FailedPreferredLanguageImage_DoesNotUseEnglishFromAnotherProvider()
        {
            var item = new Video { Path = "non-empty path", PreferredMetadataLanguage = "pt-BR" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var englishProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            englishProvider.Setup(provider => provider.Name).Returns("EnglishProvider");
            englishProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            englishProvider.Setup(provider => provider.GetImageResponse("english image", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/english.jpg"),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var portugueseProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            portugueseProvider.Setup(provider => provider.Name).Returns("PortugueseProvider");
            portugueseProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            portugueseProvider.Setup(provider => provider.GetImageResponse("portuguese image", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.BadGateway));

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new RemoteImageInfo { ProviderName = "EnglishProvider", Language = "en", Type = ImageType.Primary, Url = "english image" },
                    new RemoteImageInfo { ProviderName = "PortugueseProvider", Language = "pt", Type = ImageType.Primary, Url = "portuguese image" }
                });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    ImageType.Primary,
                    null,
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [englishProvider.Object, portugueseProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            portugueseProvider.Verify(
                provider => provider.GetImageResponse("portuguese image", It.IsAny<CancellationToken>()),
                Times.Once);
            englishProvider.Verify(
                provider => provider.GetImageResponse("english image", It.IsAny<CancellationToken>()),
                Times.Never);
            providerManager.Verify(
                manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Primary,
                    null,
                    It.IsAny<CancellationToken>()),
                Times.Never);
            Assert.False(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
        }

        [Theory]
        [InlineData(ImageType.Primary)]
        [InlineData(ImageType.Backdrop)]
        public async Task RefreshImages_RemoteImageTimeout_UsesNextCandidate(ImageType imageType)
        {
            var item = new Video { Path = "non-empty path" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, imageType, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([imageType]);
            remoteProvider.Setup(provider => provider.GetImageResponse("timed out image url", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TaskCanceledException("Request timed out", new TimeoutException()));
            remoteProvider.Setup(provider => provider.GetImageResponse("fallback image url", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/poster.jpg"),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new RemoteImageInfo { Type = imageType, Url = "timed out image url" },
                    new RemoteImageInfo { Type = imageType, Url = "fallback image url" }
                });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    imageType,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await imageProvider.RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            remoteProvider.Verify(
                provider => provider.GetImageResponse("fallback image url", It.IsAny<CancellationToken>()),
                Times.Once);
            providerManager.Verify(
                manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    imageType,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(imageType == ImageType.Backdrop ? 1 : 0, result.Failures);
        }

        [Fact]
        public async Task RefreshImages_ImageProviderDiscoveryTimeout_ContinuesWithOtherProviders()
        {
            var item = new Video { Path = "non-empty path" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            var timedOutProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            timedOutProvider.Setup(provider => provider.Name).Returns("TimedOutProvider");
            timedOutProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            var availableProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            availableProvider.Setup(provider => provider.Name).Returns("AvailableProvider");
            availableProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            availableProvider.Setup(provider => provider.GetImageResponse("fallback image url", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/poster.jpg"),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "TimedOutProvider"),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TaskCanceledException("Request timed out", new TimeoutException()));
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "AvailableProvider"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = ImageType.Primary, Url = "fallback image url" } });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    ImageType.Primary,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await imageProvider.RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { timedOutProvider.Object, availableProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            providerManager.Verify(
                manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    ImageType.Primary,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(1, result.Failures);
        }

        [Fact]
        public async Task RefreshImages_CallerCancellation_StillPropagates()
        {
            var item = new Video { Path = "non-empty path" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            using var cancellationTokenSource = new CancellationTokenSource();
            cancellationTokenSource.Cancel();
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException(cancellationTokenSource.Token));

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => imageProvider.RefreshImages(
                item,
                libraryOptions,
                new List<IImageProvider> { remoteProvider.Object },
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                cancellationTokenSource.Token));
        }

        [Theory]
        [InlineData(ImageType.Primary)]
        [InlineData(ImageType.Backdrop)]
        public async Task RefreshImages_RemoteResponseWithNonImageContentType_UsesNextCandidate(ImageType imageType)
        {
            var item = new Video { Path = "non-empty path" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, imageType, 1);
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([imageType]);
            remoteProvider.Setup(provider => provider.GetImageResponse("html image url", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/error"),
                    Content = new StringContent("<html>not an image</html>", Encoding.UTF8, MediaTypeNames.Text.Html)
                });
            remoteProvider.Setup(provider => provider.GetImageResponse("valid image url", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/poster.jpg"),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new RemoteImageInfo { Type = imageType, Url = "html image url" },
                    new RemoteImageInfo { Type = imageType, Url = "valid image url" }
                });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    imageType,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            remoteProvider.Verify(
                provider => provider.GetImageResponse("valid image url", It.IsAny<CancellationToken>()),
                Times.Once);
            providerManager.Verify(
                manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    imageType,
                    0,
                    It.IsAny<CancellationToken>()),
                Times.Once);
            Assert.True(result.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            Assert.Equal(imageType == ImageType.Primary ? 0 : 1, result.Failures);
        }

        [Fact]
        public async Task RefreshImages_RemoteBackdrop_PrefersPreferredLanguageOverEnglishAndUnlabeledImages()
        {
            var item = new Video { Path = "non-empty path", PreferredMetadataLanguage = "pt-BR", PreferredMetadataCountryCode = "BR" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Backdrop, 1);
            var requestedUrls = new List<string>();
            var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            remoteProvider.Setup(provider => provider.Name).Returns("MockRemoteProvider");
            remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            remoteProvider.Setup(provider => provider.GetImageResponse(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, CancellationToken>((url, _) => requestedUrls.Add(url))
                .ReturnsAsync((string url, CancellationToken _) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, url),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new RemoteImageInfo { Type = ImageType.Backdrop, Url = "https://images.example/unlabeled.jpg", Language = null },
                    new RemoteImageInfo { Type = ImageType.Backdrop, Url = "https://images.example/english.jpg", Language = "en" },
                    new RemoteImageInfo { Type = ImageType.Backdrop, Url = "https://images.example/portuguese.jpg", ProviderName = "TheMovieDb", Language = "pt-BR" }
                });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Backdrop,
                    0,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, imageType, _, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = requestedUrls[^1], Type = imageType }, 0))
                .Returns(Task.CompletedTask);
            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [remoteProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal("https://images.example/portuguese.jpg", item.GetImageInfo(ImageType.Backdrop, 0)?.Path);
            Assert.Equal("TheMovieDb", item.GetImageInfo(ImageType.Backdrop, 0)?.ProviderName);
            Assert.Equal("pt-br", item.GetImageInfo(ImageType.Backdrop, 0)?.Language);
        }

        [Theory]
        [InlineData("en", "pt-BR", true, false)]
        [InlineData("en", "en", false, false)]
        [InlineData("pt-PT", "pt-BR", true, false)]
        [InlineData("pt-PT", "pt-PT", false, false)]
        [InlineData("en", "pt-BR", false, true)]
        public async Task RefreshImages_NormalRefresh_ReplacesMismatchedBackdropOnlyWhenPreferredLanguageExists(string existingLanguage, string candidateLanguage, bool shouldReplace, bool existingImageIsLocal)
        {
            var item = new Video { Path = "non-empty path" };
            item.SetImage(
                new ItemImageInfo
                {
                    Path = existingImageIsLocal ? "C:\\manual backdrop.jpg" : "https://images.example/existing-backdrop.jpg",
                    Type = ImageType.Backdrop,
                    ProviderName = "TheMovieDb",
                    Language = existingLanguage
                },
                0);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Backdrop, 1);
            libraryOptions.PreferredMetadataLanguage = "pt";
            libraryOptions.MetadataCountryCode = "BR";
            const string imageUrl = "https://images.example/backdrop.jpg";
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(imageProvider => imageProvider.Name).Returns("Images");
            provider.Setup(imageProvider => imageProvider.GetSupportedImages(item)).Returns([ImageType.Backdrop]);
            provider.Setup(imageProvider => imageProvider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, imageUrl),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "Images"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new RemoteImageInfo
                    {
                        Type = ImageType.Backdrop,
                        Url = imageUrl,
                        Language = candidateLanguage
                    }
                });
            if (shouldReplace)
            {
                providerManager.Setup(manager => manager.SaveImage(
                        item,
                        It.IsAny<Stream>(),
                        MediaTypeNames.Image.Jpeg,
                        ImageType.Backdrop,
                        0,
                        It.IsAny<CancellationToken>()))
                    .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                        savedItem.SetImage(new ItemImageInfo { Path = "saved localized backdrop", Type = type }, 0))
                    .Returns(Task.CompletedTask);
            }

            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.GetFileInfo(It.IsAny<string>())).Returns(new FileSystemMetadata { Length = "image content".Length });
            var imageProvider = GetItemImageProvider(providerManager.Object, fileSystem);
            await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [provider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            providerManager.Verify(
                manager => manager.GetAvailableRemoteImages(
                    item,
                    It.IsAny<RemoteImageQuery>(),
                    It.IsAny<CancellationToken>()),
                existingImageIsLocal ? Times.Never() : Times.Once());
            Assert.Equal(shouldReplace ? "saved localized backdrop" : existingImageIsLocal ? "C:\\manual backdrop.jpg" : "https://images.example/existing-backdrop.jpg", item.GetImageInfo(ImageType.Backdrop, 0)?.Path);
            Assert.Equal(shouldReplace ? candidateLanguage.ToLowerInvariant() : existingLanguage, item.GetImageInfo(ImageType.Backdrop, 0)?.Language);
            provider.Verify(imageProvider => imageProvider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()), shouldReplace ? Times.Once() : Times.Never());
        }

        [Theory]
        [InlineData(false, ImageType.Primary, false)]
        [InlineData(true, ImageType.Primary, false)]
        [InlineData(false, ImageType.Primary, true)]
        [InlineData(true, ImageType.Primary, true)]
        [InlineData(false, ImageType.Backdrop, false)]
        [InlineData(true, ImageType.Backdrop, false)]
        [InlineData(false, ImageType.Backdrop, true)]
        [InlineData(true, ImageType.Backdrop, true)]
        [InlineData(false, ImageType.Logo, false)]
        [InlineData(true, ImageType.Logo, false)]
        [InlineData(false, ImageType.Logo, true)]
        [InlineData(true, ImageType.Logo, true)]
        [InlineData(false, ImageType.Thumb, false)]
        [InlineData(true, ImageType.Thumb, false)]
        [InlineData(false, ImageType.Thumb, true)]
        [InlineData(true, ImageType.Thumb, true)]
        public async Task RefreshImages_RemoteImages_PrefersLibraryLanguageForMoviesAndSeries(bool isSeries, ImageType imageType, bool preferredImageFails)
        {
            BaseItem item = isSeries
                ? new Series { Path = "series path" }
                : new Movie { Path = "movie path" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, imageType, 1);
            libraryOptions.PreferredMetadataLanguage = "pt";
            libraryOptions.MetadataCountryCode = "BR";
            const string englishUrl = "https://images.example/english.jpg";
            const string portugueseUrl = "https://images.example/portuguese.jpg";
            var englishProvider = CreateImageProvider("EnglishFirst", englishUrl, false, imageType);
            var portugueseProvider = CreateImageProvider("PortugueseSecond", portugueseUrl, preferredImageFails, imageType);

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "EnglishFirst"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = imageType, Url = englishUrl, Language = "en" } });
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "PortugueseSecond"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = imageType, Url = portugueseUrl, Language = "pt-BR" } });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    imageType,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, imageType, imageIndex, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = "saved localized image", Type = imageType }, imageIndex ?? 0))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [englishProvider.Object, portugueseProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal(preferredImageFails ? "EnglishFirst" : "PortugueseSecond", item.GetImageInfo(imageType, 0)?.ProviderName);
            Assert.Equal(preferredImageFails ? "en" : "pt-br", item.GetImageInfo(imageType, 0)?.Language);
            Assert.Equal("saved localized image", item.GetImageInfo(imageType, 0)?.Path);
            portugueseProvider.Verify(provider => provider.GetImageResponse(portugueseUrl, It.IsAny<CancellationToken>()), Times.Once);
            englishProvider.Verify(
                provider => provider.GetImageResponse(englishUrl, It.IsAny<CancellationToken>()),
                preferredImageFails ? Times.Once() : Times.Never());

            static Mock<IRemoteImageProvider> CreateImageProvider(string name, string imageUrl, bool fail, ImageType imageType)
            {
                var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
                provider.Setup(imageProvider => imageProvider.Name).Returns(name);
                provider.Setup(imageProvider => imageProvider.GetSupportedImages(It.IsAny<BaseItem>())).Returns([imageType]);
                provider.Setup(imageProvider => imageProvider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(fail ? HttpStatusCode.BadGateway : HttpStatusCode.OK)
                    {
                        RequestMessage = new HttpRequestMessage(HttpMethod.Get, imageUrl),
                        Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                    });
                return provider;
            }
        }

        [Fact]
        public async Task RefreshImages_FullRefresh_ReplacesExistingEnglishPosterWithPreferredLanguage()
        {
            var item = new Movie { Path = "movie path" };
            item.SetImage(new ItemImageInfo { Path = "existing English poster", Type = ImageType.Primary, Language = "en" }, 0);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            libraryOptions.PreferredMetadataLanguage = "pt";
            libraryOptions.MetadataCountryCode = "BR";
            const string englishUrl = "https://images.example/english.jpg";
            const string portugueseUrl = "https://images.example/portuguese.jpg";
            var englishProvider = CreateImageProvider("EnglishFirst", englishUrl);
            var portugueseProvider = CreateImageProvider("PortugueseSecond", portugueseUrl);

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "EnglishFirst"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = ImageType.Primary, Url = englishUrl, Language = "en" } });
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "PortugueseSecond"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = ImageType.Primary, Url = portugueseUrl, Language = "pt-BR" } });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Primary,
                    0,
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = "saved localized poster", Type = type, Language = "pt-br" }, 0))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [englishProvider.Object, portugueseProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>())
                {
                    ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                    ReplaceAllImages = true
                },
                CancellationToken.None);

            Assert.Equal("saved localized poster", item.GetImageInfo(ImageType.Primary, 0)?.Path);
            Assert.Equal("pt-br", item.GetImageInfo(ImageType.Primary, 0)?.Language);
            portugueseProvider.Verify(provider => provider.GetImageResponse(portugueseUrl, It.IsAny<CancellationToken>()), Times.Once);
            englishProvider.Verify(provider => provider.GetImageResponse(englishUrl, It.IsAny<CancellationToken>()), Times.Never());

            static Mock<IRemoteImageProvider> CreateImageProvider(string name, string imageUrl)
            {
                var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
                provider.Setup(imageProvider => imageProvider.Name).Returns(name);
                provider.Setup(imageProvider => imageProvider.GetSupportedImages(It.IsAny<BaseItem>())).Returns([ImageType.Primary]);
                provider.Setup(imageProvider => imageProvider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = new HttpRequestMessage(HttpMethod.Get, imageUrl),
                        Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                    });
                return provider;
            }
        }

        [Theory]
        [InlineData("en", "pt-BR", true, false)]
        [InlineData("en", "en", false, false)]
        [InlineData("pt-PT", "pt-BR", true, false)]
        [InlineData("pt-PT", "pt-PT", false, false)]
        [InlineData("en", "pt-BR", false, true)]
        public async Task RefreshImages_NormalRefresh_ReplacesMismatchedPosterOnlyWhenPreferredLanguageExists(string existingLanguage, string candidateLanguage, bool shouldReplace, bool existingImageIsLocal)
        {
            var item = new Movie { Path = "movie path" };
            item.SetImage(new ItemImageInfo { Path = existingImageIsLocal ? "C:\\manual poster.jpg" : "https://images.example/existing-poster.jpg", Type = ImageType.Primary, Language = existingLanguage }, 0);
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            libraryOptions.PreferredMetadataLanguage = "pt";
            libraryOptions.MetadataCountryCode = "BR";
            const string imageUrl = "https://images.example/poster.jpg";
            var provider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            provider.Setup(imageProvider => imageProvider.Name).Returns("Images");
            provider.Setup(imageProvider => imageProvider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            provider.Setup(imageProvider => imageProvider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, imageUrl),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "Images"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = ImageType.Primary, Url = imageUrl, Language = candidateLanguage } });
            if (shouldReplace)
            {
                providerManager.Setup(manager => manager.SaveImage(
                        item,
                        It.IsAny<Stream>(),
                        MediaTypeNames.Image.Jpeg,
                        ImageType.Primary,
                        0,
                        It.IsAny<CancellationToken>()))
                    .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, type, _, _) =>
                        savedItem.SetImage(new ItemImageInfo { Path = "saved localized poster", Type = type }, 0))
                    .Returns(Task.CompletedTask);
            }

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [provider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal(shouldReplace ? "saved localized poster" : existingImageIsLocal ? "C:\\manual poster.jpg" : "https://images.example/existing-poster.jpg", item.GetImageInfo(ImageType.Primary, 0)?.Path);
            Assert.Equal(shouldReplace ? candidateLanguage.ToLowerInvariant() : existingLanguage, item.GetImageInfo(ImageType.Primary, 0)?.Language);
            provider.Verify(imageProvider => imageProvider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()), shouldReplace ? Times.Once() : Times.Never());
        }

        [Fact]
        public async Task RefreshImages_RemoteProviderSupportedImagesFailure_DoesNotBlockOtherProviders()
        {
            var item = new Movie { Path = "movie path", PreferredMetadataLanguage = "pt-BR", PreferredMetadataCountryCode = "BR" };
            BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
            var libraryOptions = GetLibraryOptions(item, ImageType.Primary, 1);
            const string imageUrl = "https://images.example/portuguese.jpg";
            var failingProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            failingProvider.Setup(provider => provider.Name).Returns("BrokenProvider");
            failingProvider.Setup(provider => provider.GetSupportedImages(item)).Throws(new InvalidOperationException("Provider failed"));

            var workingProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
            workingProvider.Setup(provider => provider.Name).Returns("WorkingProvider");
            workingProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
            workingProvider.Setup(provider => provider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, imageUrl),
                    Content = new StringContent("image content", Encoding.UTF8, MediaTypeNames.Image.Jpeg)
                });

            var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
            providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                    item,
                    It.Is<RemoteImageQuery>(query => query.ProviderName == "WorkingProvider"),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { new RemoteImageInfo { Type = ImageType.Primary, Url = imageUrl, Language = "pt-BR" } });
            providerManager.Setup(manager => manager.SaveImage(
                    item,
                    It.IsAny<Stream>(),
                    MediaTypeNames.Image.Jpeg,
                    ImageType.Primary,
                    It.IsAny<int?>(),
                    It.IsAny<CancellationToken>()))
                .Callback<BaseItem, Stream, string, ImageType, int?, CancellationToken>((savedItem, _, _, imageType, imageIndex, _) =>
                    savedItem.SetImage(new ItemImageInfo { Path = "saved image", Type = imageType }, imageIndex ?? 0))
                .Returns(Task.CompletedTask);

            var imageProvider = GetItemImageProvider(providerManager.Object, null);
            var result = await imageProvider.RefreshImages(
                item,
                libraryOptions,
                [failingProvider.Object, workingProvider.Object],
                new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                CancellationToken.None);

            Assert.Equal("WorkingProvider", item.GetImageInfo(ImageType.Primary, 0)?.ProviderName);
            Assert.Equal("pt-br", item.GetImageInfo(ImageType.Primary, 0)?.Language);
            Assert.Equal(1, result.Failures);
            workingProvider.Verify(provider => provider.GetImageResponse(imageUrl, It.IsAny<CancellationToken>()), Times.Once);
            failingProvider.Verify(provider => provider.GetImageResponse(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public void GetPreferredImageLanguage_UsesServerLocaleAndNormalizesBrazilianPortuguese()
        {
            var language = ItemImageProvider.GetPreferredImageLanguage(
                new Video(),
                new LibraryOptions(),
                null,
                new ServerConfiguration { PreferredMetadataLanguage = "pt", MetadataCountryCode = "BR" });

            Assert.Equal("pt-BR", language);
        }

        [Fact]
        public void GetPreferredImageLanguage_PrefersServerLocaleOverExplicitItemAndLibrary()
        {
            var language = ItemImageProvider.GetPreferredImageLanguage(
                new Video { PreferredMetadataLanguage = "pt-PT", PreferredMetadataCountryCode = "BR" },
                new LibraryOptions { PreferredMetadataLanguage = "en", MetadataCountryCode = "US" },
                null,
                new ServerConfiguration { PreferredMetadataLanguage = "pt", MetadataCountryCode = "BR" });

            Assert.Equal("pt-BR", language);
        }

        [Theory]
        [InlineData("pt", "BR", "pt-BR")]
        [InlineData("es", "MX", "es-MX")]
        [InlineData("en", "US", "en-US")]
        [InlineData("zh-Hant", "TW", "zh-Hant")]
        [InlineData("pt-BR", "BR", "pt-BR")]
        [InlineData("de", "", "de")]
        public void GetPreferredImageLanguage_UsesConfiguredServerLocale(string language, string country, string expected)
        {
            var result = ItemImageProvider.GetPreferredImageLanguage(
                new Video(),
                new LibraryOptions(),
                null,
                new ServerConfiguration { PreferredMetadataLanguage = language, MetadataCountryCode = country },
                out var preferredCountryCode);

            Assert.Equal(expected, result);
            Assert.Equal(country, preferredCountryCode);
        }
    }
}
