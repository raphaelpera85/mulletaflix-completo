using System;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Providers.Plugins.Tmdb;
using Xunit;

namespace MulletaFlix.Providers.Tests.Tmdb
{
    public static class TmdbUtilsTests
    {
        [Theory]
        [InlineData("de", "de")]
        [InlineData("En", "En")]
        [InlineData("de-de", "de-DE")]
        [InlineData("en-US", "en-US")]
        [InlineData("de-CH", "de")]
        public static void NormalizeLanguage_Valid_Success(string input, string expected)
        {
            Assert.Equal(expected, TmdbUtils.NormalizeLanguage(input));
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData("", "")]
        public static void NormalizeLanguage_Invalid_Equal(string? input, string? expected)
        {
            Assert.Equal(expected, TmdbUtils.NormalizeLanguage(input!));
        }

        [Theory]
        // A regional request is only answered with a region when the image contradicts it.
        [InlineData("pt", "BR", "pt-BR", "pt-BR")]
        [InlineData("pt", "PT", "pt-BR", "pt-PT")]
        [InlineData("en", "GB", "en-US", "en-GB")]
        [InlineData("en", "US", "en-US", "en-US")]
        [InlineData("en", null, "en-US", "en-US")]
        // TMDb files nearly every image under a region, which must not stop a plain request matching.
        [InlineData("en", "US", "en", "en")]
        [InlineData("pt", "PT", "pt", "pt")]
        // An image in another language keeps its bare code, so the English fallback still resolves.
        [InlineData("en", "US", "pt-BR", "en")]
        [InlineData("de", "DE", "en-US", "de")]
        // TMDb returns xx rather than an empty string for an image with no text.
        [InlineData("xx", "US", "en-US", "")]
        [InlineData("", "US", "en-US", "")]
        [InlineData(null, null, "en-US", "")]
        public static void GetImageLanguage_Valid_Success(string? imageLanguage, string? imageRegion, string? requestLanguage, string expected)
        {
            Assert.Equal(expected, TmdbUtils.GetImageLanguage(imageLanguage, imageRegion, requestLanguage));
        }

        [Theory]
        [InlineData("pt-BR", "BR", "pt-BR,pt,null,en")]
        [InlineData("fr-CA", "CA", "fr-CA,fr,null,en")]
        [InlineData("ja-JP", "JP", "ja-JP,ja,null,en")]
        [InlineData("zh-Hant", "TW", "zh-HANT,zh,null,en")]
        [InlineData("es-419", "MX", "es-MX,es,null,en")]
        [InlineData("ar", "SA", "ar,null,en")]
        [InlineData("en-US", "US", "en-US,en,null")]
        [InlineData("", "", "null,en")]
        public static void GetImageLanguagesParam_IncludesRegionalAndBaseLanguageWithFallbacks(string language, string country, string expected)
        {
            Assert.Equal(expected, TmdbUtils.GetImageLanguagesParam(language, country));
        }

        [Fact]
        public static void GetImageLanguagesParam_IncludesAllLanguagesOnlyWhenRequested()
        {
            Assert.Equal(string.Empty, TmdbUtils.GetImageLanguagesParam("pt-BR", "BR", includeAllLanguages: true));
            Assert.Equal("pt-BR,pt,null,en", TmdbUtils.GetImageLanguagesParam("pt-BR", "BR", includeAllLanguages: false));
        }

        [Fact]
        public static void GetImageLanguage_PreservesImageRegionWhenQueryIncludesAllLanguages()
        {
            Assert.Equal(string.Empty, TmdbUtils.GetImageQueryLanguage("pt-BR", includeAllLanguages: true));
            Assert.Equal("pt-PT", TmdbUtils.GetImageLanguage("pt", "PT", "pt-BR"));
        }

        [Theory]
        [InlineData("pt-BR")]
        [InlineData("en-US")]
        [InlineData("ja-JP")]
        public static void GetImageQueryLanguage_OmitsLanguageFilterOnlyWhenAllLanguagesRequested(string language)
        {
            Assert.Equal(string.Empty, TmdbUtils.GetImageQueryLanguage(language, includeAllLanguages: true));
            Assert.Equal(language, TmdbUtils.GetImageQueryLanguage(language, includeAllLanguages: false));
        }

        [Fact]
        public static void GetImageLanguagesParam_UsesPortugueseThenNullAndEnglishFallback()
        {
            var result = TmdbUtils.GetImageLanguagesParam("pt-BR", "BR");

            Assert.Equal("pt,null,en", result);
        }

        [Fact]
        public static void ServerConfiguration_DefaultsToBrazilianPortugueseWithEnglishImageFallback()
        {
            var configuration = new ServerConfiguration();

            Assert.Equal("pt-BR", configuration.PreferredMetadataLanguage);
            Assert.Equal("BR", configuration.MetadataCountryCode);
            Assert.Equal("pt,null,en", TmdbUtils.GetImageLanguagesParam(
                configuration.PreferredMetadataLanguage,
                configuration.MetadataCountryCode));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public static void ServerConfiguration_EmptyPreferredMetadataLanguageFallsBackToBrazilianPortuguese(string language)
        {
            var configuration = new ServerConfiguration
            {
                PreferredMetadataLanguage = language
            };

            Assert.Equal("pt-BR", configuration.PreferredMetadataLanguage);
            Assert.Equal("pt,null,en", TmdbUtils.GetImageLanguagesParam(
                configuration.PreferredMetadataLanguage,
                configuration.MetadataCountryCode));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public static void ServerConfiguration_DeserializingEmptyPreferredMetadataLanguageUsesBrazilianPortuguese(string language)
        {
            var serializer = new XmlSerializer(typeof(ServerConfiguration));
            using var reader = new StringReader($"<ServerConfiguration><PreferredMetadataLanguage>{language}</PreferredMetadataLanguage></ServerConfiguration>");
            var configuration = (ServerConfiguration)serializer.Deserialize(reader)!;

            Assert.Equal("pt-BR", configuration.PreferredMetadataLanguage);
            Assert.Equal("pt,null,en", TmdbUtils.GetImageLanguagesParam(
                configuration.PreferredMetadataLanguage,
                configuration.MetadataCountryCode));
        }

        [Fact]
        public static void ServerConfiguration_PreservesExplicitPreferredMetadataLanguage()
        {
            var configuration = new ServerConfiguration
            {
                PreferredMetadataLanguage = "en"
            };

            Assert.Equal("en", configuration.PreferredMetadataLanguage);
            Assert.Equal("en,null", TmdbUtils.GetImageLanguagesParam(
                configuration.PreferredMetadataLanguage,
                configuration.MetadataCountryCode));
        }

        [Fact]
        public static void GetImageLanguagesParam_ExcludesUnrequestedLanguages()
        {
            var result = TmdbUtils.GetImageLanguagesParam("pt-BR", "BR");

            Assert.DoesNotContain("ko", result, StringComparison.Ordinal);
            Assert.DoesNotContain("fr", result, StringComparison.Ordinal);
        }

        [Fact]
        public static void BuildCacheKey_DistinguishesRequestedImageLanguagesAndCountry()
        {
            var portuguese = TmdbClientManager.BuildCacheKey("movie", "123", "pt-BR", "pt,null,en", "BR");

            Assert.NotEqual(portuguese, TmdbClientManager.BuildCacheKey("movie", "123", "en", "pt,null,en", "BR"));
            Assert.NotEqual(portuguese, TmdbClientManager.BuildCacheKey("movie", "123", "pt-BR", "en,null", "BR"));
            Assert.NotEqual(portuguese, TmdbClientManager.BuildCacheKey("movie", "123", "pt-BR", "pt,null,en", "US"));
            Assert.Equal(portuguese, TmdbClientManager.BuildCacheKey("movie", "123", "pt-BR", "pt,null,en", "BR"));
        }

        [Theory]
        [InlineData("series-images", 1, "42", "pt,null,en", "en,null")]
        [InlineData("season-images", 2, "42", "1", "pt,null,en", "en,null")]
        [InlineData("episode", 5, "42", "1", "2", "dvd", "pt-BR", "pt,null,en", "BR", "en,null")]
        public static void BuildCacheKey_DistinguishesTvArtworkLanguageLists(string entity, int imageLanguagesIndex, string id, params string[] dimensions)
        {
            var preferredLanguageDimensions = new[] { id }.Concat(dimensions.Take(dimensions.Length - 1)).ToArray();
            var fallbackLanguageDimensions = (string[])preferredLanguageDimensions.Clone();
            fallbackLanguageDimensions[imageLanguagesIndex] = dimensions[^1];

            Assert.NotEqual(
                TmdbClientManager.BuildCacheKey(entity, preferredLanguageDimensions),
                TmdbClientManager.BuildCacheKey(entity, fallbackLanguageDimensions));
        }

        [Fact]
        public static void BuildSearchNameVariants_StripsLeadingArticles_AndDiacritics()
        {
            var variants = TmdbUtils.BuildSearchNameVariants("A Fada dos Dentes").ToArray();

            Assert.Equal(new[] { "A Fada dos Dentes", "Fada dos Dentes" }, variants);
        }

        [Fact]
        public static void BuildSearchNameVariants_IncludesDiacriticsFreeVariant()
        {
            var variants = TmdbUtils.BuildSearchNameVariants("Árvore").ToArray();

            Assert.Equal(new[] { "Árvore", "Arvore" }, variants);
        }

        [Fact]
        public static void BuildSearchNameVariants_ExpandsFolderSafeEToAmpersand()
        {
            var variants = TmdbUtils.BuildSearchNameVariants("Bonnie e Clyde").ToArray();

            Assert.Contains("Bonnie e Clyde", variants);
            Assert.Contains("Bonnie & Clyde", variants);
        }

        [Fact]
        public static void BuildSearchNameVariants_ExpandsAmpersandToFolderSafeE()
        {
            var variants = TmdbUtils.BuildSearchNameVariants("Bonnie & Clyde").ToArray();

            Assert.Contains("Bonnie & Clyde", variants);
            Assert.Contains("Bonnie e Clyde", variants);
        }
    }
}
