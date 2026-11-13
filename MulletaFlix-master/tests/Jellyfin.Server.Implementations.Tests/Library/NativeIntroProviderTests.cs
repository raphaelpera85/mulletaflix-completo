using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using MulletaFlix.Database.Implementations.Entities;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Branding;
using Moq;
using Xunit;

namespace MulletaFlix.Server.Implementations.Tests.Library;

public class NativeIntroProviderTests
{
    [Theory]
    [InlineData(".strm")]
    [InlineData(".mkv")]
    public async Task GetIntros_ReturnsConfiguredIntro_ForStrmAndNativeVideo(string itemExtension)
    {
        var introPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        await File.WriteAllTextAsync(introPath, string.Empty, TestContext.Current.CancellationToken);

        try
        {
            var configManager = new Mock<IServerConfigurationManager>();
            configManager.Setup(m => m.GetConfiguration("branding")).Returns(new BrandingOptions
            {
                IntroEnabled = true,
                IntroPath = introPath
            });

            var prebufferManager = new Mock<IStrmPrebufferManager>();
            prebufferManager.Setup(m => m.PrepareAsync(It.IsAny<BaseItem>())).Returns(Task.CompletedTask);

            var provider = new NativeIntroProvider(
                configManager.Object,
                prebufferManager.Object,
                Mock.Of<Microsoft.Extensions.Logging.ILogger<NativeIntroProvider>>());

            var item = new Video
            {
                Id = Guid.NewGuid(),
                Path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{itemExtension}")
            };
            var user = new User("test", "test", "test")
            {
                Id = Guid.NewGuid()
            };

            var intros = await provider.GetIntros(item, user);

            Assert.Single(intros);
            Assert.Equal(introPath, intros.First().Path);
        }
        finally
        {
            File.Delete(introPath);
        }
    }

    [Fact]
    public async Task GetIntros_ReturnsConfiguredIntro_WhenLegacySettingIsDisabled()
    {
        var introPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        await File.WriteAllTextAsync(introPath, "intro video", TestContext.Current.CancellationToken);

        try
        {
            var configManager = new Mock<IServerConfigurationManager>();
            configManager.Setup(m => m.GetConfiguration("branding")).Returns(new BrandingOptions
            {
                IntroEnabled = false,
                IntroPath = introPath
            });

            var prebufferManager = new Mock<IStrmPrebufferManager>();
            prebufferManager.Setup(m => m.PrepareAsync(It.IsAny<BaseItem>())).Returns(Task.CompletedTask);

            var provider = new NativeIntroProvider(
                configManager.Object,
                prebufferManager.Object,
                Mock.Of<Microsoft.Extensions.Logging.ILogger<NativeIntroProvider>>());
            var item = new Video
            {
                Id = Guid.NewGuid(),
                Path = Path.Combine(Path.GetTempPath(), "movie.mkv")
            };
            var user = new User("test", "test", "test") { Id = Guid.NewGuid() };

            var intros = await provider.GetIntros(item, user);

            Assert.Single(intros);
            Assert.Equal(introPath, intros.First().Path);
        }
        finally
        {
            File.Delete(introPath);
        }
    }

    [Fact]
    public async Task GetIntros_ResolvesNativeIntro_WhenNotExplicitlyConfigured()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"intro-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var mediaDir = Path.Combine(tempDir, "media");
        Directory.CreateDirectory(mediaDir);
        var introFile = Path.Combine(mediaDir, "mulletaflix_intro.mp4");
        await File.WriteAllTextAsync(introFile, "dummy video content", TestContext.Current.CancellationToken);

        try
        {
            Environment.SetEnvironmentVariable("MulletaFlix_INTRO_PATH", introFile);

            var configManager = new Mock<IServerConfigurationManager>();
            configManager.Setup(m => m.GetConfiguration("branding")).Returns(new BrandingOptions
            {
                IntroEnabled = true,
                IntroPath = null
            });

            var prebufferManager = new Mock<IStrmPrebufferManager>();
            prebufferManager.Setup(m => m.PrepareAsync(It.IsAny<BaseItem>())).Returns(Task.CompletedTask);

            var provider = new NativeIntroProvider(
                configManager.Object,
                prebufferManager.Object,
                Mock.Of<Microsoft.Extensions.Logging.ILogger<NativeIntroProvider>>());

            var item = new Video
            {
                Id = Guid.NewGuid(),
                Path = Path.Combine(Path.GetTempPath(), "sample_movie.mkv")
            };
            var user = new User("test", "test", "test") { Id = Guid.NewGuid() };

            var intros = await provider.GetIntros(item, user);

            Assert.Single(intros);
            Assert.Equal(introFile, intros.First().Path);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MulletaFlix_INTRO_PATH", null);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void GetDefaultNativeIntroCandidates_UsesOnlyPackagedAndServerOwnedRoots()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"intro-test-{Guid.NewGuid():N}");
        var programDataPath = Path.Combine(tempDir, "program-data");
        var dataPath = Path.Combine(tempDir, "data");
        var applicationPaths = new Mock<MediaBrowser.Common.Configuration.IApplicationPaths>();
        applicationPaths.SetupGet(m => m.ProgramDataPath).Returns(programDataPath);
        applicationPaths.SetupGet(m => m.DataPath).Returns(dataPath);

        var candidates = NativeIntroProvider.GetDefaultNativeIntroCandidates(
            Path.Combine(tempDir, "install"),
            applicationPaths.Object);

        Assert.Equal(
            [
                Path.Combine(tempDir, "install", "media", "mulletaflix_intro.mp4"),
                Path.Combine(tempDir, "install", "mulletaflix_intro.mp4"),
                Path.Combine(programDataPath, "media", "mulletaflix_intro.mp4"),
                Path.Combine(programDataPath, "mulletaflix_intro.mp4"),
                Path.Combine(dataPath, "media", "mulletaflix_intro.mp4"),
                Path.Combine(dataPath, "mulletaflix_intro.mp4")
            ],
            candidates);
    }

    [Fact]
    public async Task GetIntros_UsesBundledIntro_WhenNoPathIsConfigured()
    {
        var originalIntroPath = Environment.GetEnvironmentVariable("MulletaFlix_INTRO_PATH");

        try
        {
            Environment.SetEnvironmentVariable("MulletaFlix_INTRO_PATH", null);

            var configManager = new Mock<IServerConfigurationManager>();
            configManager.Setup(m => m.GetConfiguration("branding")).Returns(new BrandingOptions
            {
                IntroEnabled = true,
                IntroPath = null
            });

            var prebufferManager = new Mock<IStrmPrebufferManager>();
            prebufferManager.Setup(m => m.PrepareAsync(It.IsAny<BaseItem>())).Returns(Task.CompletedTask);

            var provider = new NativeIntroProvider(
                configManager.Object,
                prebufferManager.Object,
                Mock.Of<Microsoft.Extensions.Logging.ILogger<NativeIntroProvider>>());
            var item = new Video
            {
                Id = Guid.NewGuid(),
                Path = Path.Combine(Path.GetTempPath(), "sample_movie.mkv")
            };
            var user = new User("test", "test", "test") { Id = Guid.NewGuid() };

            var intros = await provider.GetIntros(item, user);

            Assert.Single(intros);
            Assert.Equal(
                Path.Combine(AppContext.BaseDirectory, "media", "mulletaflix_intro.mp4"),
                intros.First().Path);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MulletaFlix_INTRO_PATH", originalIntroPath);
        }
    }

    [Fact]
    public async Task GetIntros_ReturnsIntroWithoutWaitingForMainMediaPrebuffer()
    {
        var introPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        await File.WriteAllTextAsync(introPath, "intro video", TestContext.Current.CancellationToken);
        var prebufferStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishPrebuffer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var configManager = new Mock<IServerConfigurationManager>();
            configManager.Setup(m => m.GetConfiguration("branding")).Returns(new BrandingOptions
            {
                IntroPath = introPath
            });

            var prebufferManager = new Mock<IStrmPrebufferManager>();
            prebufferManager
                .Setup(m => m.PrepareAsync(It.IsAny<BaseItem>()))
                .Returns(() =>
                {
                    prebufferStarted.TrySetResult();
                    return finishPrebuffer.Task;
                });

            var provider = new NativeIntroProvider(
                configManager.Object,
                prebufferManager.Object,
                Mock.Of<Microsoft.Extensions.Logging.ILogger<NativeIntroProvider>>());
            var item = new Video { Id = Guid.NewGuid(), Name = "Test media", Path = "N:\\Series\\test.strm" };
            var user = new User("test", "test", "test") { Id = Guid.NewGuid() };

            var introsTask = provider.GetIntros(item, user);
            var completedBeforePrebuffer = await Task.WhenAny(introsTask, Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));

            Assert.Same(introsTask, completedBeforePrebuffer);
            Assert.Single(await introsTask);
            await prebufferStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }
        finally
        {
            finishPrebuffer.TrySetResult();
            File.Delete(introPath);
        }
    }

    [Fact]
    public async Task GetIntros_PreventsRecursion_WhenItemIsTheIntroItself()
    {
        var introPath = Path.Combine(Path.GetTempPath(), "mulletaflix_intro.mp4");
        await File.WriteAllTextAsync(introPath, "dummy video", TestContext.Current.CancellationToken);

        try
        {
            var configManager = new Mock<IServerConfigurationManager>();
            configManager.Setup(m => m.GetConfiguration("branding")).Returns(new BrandingOptions
            {
                IntroEnabled = true,
                IntroPath = introPath
            });

            var prebufferManager = new Mock<IStrmPrebufferManager>();
            var provider = new NativeIntroProvider(
                configManager.Object,
                prebufferManager.Object,
                Mock.Of<Microsoft.Extensions.Logging.ILogger<NativeIntroProvider>>());

            var introItem = new Video
            {
                Id = Guid.NewGuid(),
                Path = introPath
            };
            var user = new User("test", "test", "test") { Id = Guid.NewGuid() };

            var intros = await provider.GetIntros(introItem, user);

            Assert.Empty(intros);
            prebufferManager.Verify(m => m.PrepareAsync(It.IsAny<BaseItem>()), Times.Never);
        }
        finally
        {
            File.Delete(introPath);
        }
    }
}
