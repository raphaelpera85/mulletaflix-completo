using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Plugins;
using Xunit;

namespace MulletaFlix.Server.Implementations.Tests.Plugins;

public sealed class BootstrapPluginCatalogTests
{
    [Fact]
    public void BootstrapRepositories_DoNotIncludeBundledPlugins()
    {
        var blockedIds = new HashSet<Guid>
        {
            Guid.Parse("e9ca8b8e-ca6d-40e7-85dc-58e536df8eb3"),
            Guid.Parse("f5a34f7b-2e8a-4e6a-a722-3a216a81b374"),
            Guid.Parse("f69e946a-4b3c-4e9a-8f0a-8d7c1b2c4d9b"),
            Guid.Parse("dfee3828-01df-49df-85b1-5c2b75e5ea1a")
        };

        Assert.DoesNotContain(
            BootstrapPluginCatalog.BootstrapRepositories.SelectMany(repository => repository.PluginIds),
            pluginId => blockedIds.Contains(pluginId));
    }

    [Fact]
    public void BootstrapRepositories_DoNotInstallThirdPartyPluginsAutomatically()
    {
        Assert.All(
            BootstrapPluginCatalog.BootstrapRepositories,
            repository => Assert.Empty(repository.PluginIds));
        Assert.Empty(BootstrapPluginCatalog.GetRepositoriesWithBootstrapPlugins());
    }

    [Fact]
    public void BootstrapPluginCatalog_DefaultPluginRepositories_DoNotIncludeIntroSkipper()
    {
        Assert.DoesNotContain(
            BootstrapPluginCatalog.DefaultPluginRepositories,
            repo => repo.Name.Contains("Intro Skipper", StringComparison.OrdinalIgnoreCase)
                 || repo.Url.Contains("intro-skipper.org", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("900150983CD24FB0D6963F7D28E17F7")]
    [InlineData("900150983CD24FB0D6963F7D28E17F7G")]
    public async Task VerifyBootstrapPackageChecksumAsync_RejectsMissingOrMalformedChecksum(string? checksum)
    {
        using var archive = new MemoryStream(Encoding.ASCII.GetBytes("abc"));

        Assert.False(await PluginManager.VerifyBootstrapPackageChecksumAsync(checksum, archive, CancellationToken.None));
    }

    [Fact]
    public async Task VerifyBootstrapPackageChecksumAsync_AcceptsMatchingMd5()
    {
        using var archive = new MemoryStream(Encoding.ASCII.GetBytes("abc"));

        Assert.True(await PluginManager.VerifyBootstrapPackageChecksumAsync(
            "900150983CD24FB0D6963F7D28E17F72",
            archive,
            CancellationToken.None));
    }

    [Fact]
    public async Task VerifyBootstrapPackageChecksumAsync_RejectsMismatch()
    {
        using var archive = new MemoryStream(Encoding.ASCII.GetBytes("abc"));

        Assert.False(await PluginManager.VerifyBootstrapPackageChecksumAsync(
            "00000000000000000000000000000000",
            archive,
            CancellationToken.None));
    }
}
