using System.Linq;
using MediaBrowser.Model.Extensions;
using MediaBrowser.Model.Providers;
using Xunit;

namespace MulletaFlix.Model.Tests.Extensions;

public class EnumerableExtensionsTests
{
    [Fact]
    public void OrderByLanguageDescending_PreferredLanguageFirst()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = "en", CommunityRating = 5.0, VoteCount = 100 },
            new RemoteImageInfo { Language = "de", CommunityRating = 9.0, VoteCount = 200 },
            new RemoteImageInfo { Language = null, CommunityRating = 7.0, VoteCount = 50 },
            new RemoteImageInfo { Language = "fr", CommunityRating = 8.0, VoteCount = 150 },
        };

        var result = images.OrderByLanguageDescending("de").ToList();

        Assert.Equal("de", result[0].Language);
        Assert.Equal("en", result[1].Language);
        Assert.Null(result[2].Language);
        Assert.Equal("fr", result[3].Language);
    }

    [Fact]
    public void OrderByLanguageDescending_PortugueseBaseCodeBeforeEnglishForBrazilianPreference()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = "en", CommunityRating = 10.0, VoteCount = 1000 },
            new RemoteImageInfo { Language = "pt", CommunityRating = 4.0, VoteCount = 10 },
            new RemoteImageInfo { Language = "pt-BR", CommunityRating = 3.0, VoteCount = 5 },
            new RemoteImageInfo { Language = null, CommunityRating = 9.0, VoteCount = 500 },
        };

        var result = images.OrderByLanguageDescending("pt-BR").ToList();

        Assert.Equal("pt-BR", result[0].Language);
        Assert.Equal("pt", result[1].Language);
        Assert.Equal("en", result[2].Language);
        Assert.Null(result[3].Language);
    }

    [Fact]
    public void OrderByLanguageDescending_EnglishBeforeNoLanguage()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = null, CommunityRating = 9.0, VoteCount = 500 },
            new RemoteImageInfo { Language = "en", CommunityRating = 3.0, VoteCount = 10 },
        };

        var result = images.OrderByLanguageDescending("de").ToList();

        // English should come before no-language, even with lower rating
        Assert.Equal("en", result[0].Language);
        Assert.Null(result[1].Language);
    }

    [Fact]
    public void OrderByLanguageDescending_EnglishRegionalVariantIsFallback()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = null, CommunityRating = 9.0 },
            new RemoteImageInfo { Language = "en-US", CommunityRating = 1.0 },
        };

        var result = images.OrderByLanguageDescending("fr-FR").ToList();

        Assert.Equal("en-US", result[0].Language);
        Assert.Null(result[1].Language);
    }

    [Fact]
    public void OrderByLanguageDescending_SameLanguageSortedByRatingThenVoteCount()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = "de", CommunityRating = 5.0, VoteCount = 100 },
            new RemoteImageInfo { Language = "de", CommunityRating = 9.0, VoteCount = 50 },
            new RemoteImageInfo { Language = "de", CommunityRating = 9.0, VoteCount = 200 },
        };

        var result = images.OrderByLanguageDescending("de").ToList();

        Assert.Equal(200, result[0].VoteCount);
        Assert.Equal(50, result[1].VoteCount);
        Assert.Equal(100, result[2].VoteCount);
    }

    [Fact]
    public void OrderByLanguageDescending_NullRequestedLanguage_DefaultsToEnglish()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = "fr", CommunityRating = 9.0, VoteCount = 500 },
            new RemoteImageInfo { Language = "en", CommunityRating = 5.0, VoteCount = 10 },
        };

        var result = images.OrderByLanguageDescending(null!).ToList();

        // With null requested language, English becomes the preferred language (score 4)
        Assert.Equal("en", result[0].Language);
        Assert.Equal("fr", result[1].Language);
    }

    [Fact]
    public void OrderByLanguageDescending_EnglishRequested_NoDoubleBoost()
    {
        // When requested language IS English, "en" gets score 4 (requested match),
        // no-language gets score 2, others get score 0
        var images = new[]
        {
            new RemoteImageInfo { Language = null, CommunityRating = 9.0, VoteCount = 500 },
            new RemoteImageInfo { Language = "en", CommunityRating = 3.0, VoteCount = 10 },
            new RemoteImageInfo { Language = "fr", CommunityRating = 8.0, VoteCount = 300 },
        };

        var result = images.OrderByLanguageDescending("en").ToList();

        Assert.Equal("en", result[0].Language);
        Assert.Null(result[1].Language);
        Assert.Equal("fr", result[2].Language);
    }

    [Fact]
    public void OrderByLanguageDescending_FullPriorityOrder()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = "fr", CommunityRating = 9.0, VoteCount = 500 },
            new RemoteImageInfo { Language = null, CommunityRating = 8.0, VoteCount = 400 },
            new RemoteImageInfo { Language = "en", CommunityRating = 7.0, VoteCount = 300 },
            new RemoteImageInfo { Language = "de", CommunityRating = 6.0, VoteCount = 200 },
        };

        var result = images.OrderByLanguageDescending("de").ToList();

        // Expected order: de (requested) > en > no-language > fr (other)
        Assert.Equal("de", result[0].Language);
        Assert.Equal("en", result[1].Language);
        Assert.Null(result[2].Language);
        Assert.Equal("fr", result[3].Language);
    }

    [Theory]
    [InlineData("pt-BR", "pt-br", true)]
    [InlineData("pt-BR", "pt", true)]
    [InlineData("pt-BR", "pt-PT", true)]
    [InlineData("pt-BR", "en", false)]
    [InlineData("en-US", "en", true)]
    [InlineData("zh-Hans", "zh-Hant", true)]
    public void IsLanguageMatch_RecognizesLanguageAcrossRegionAndScript(string requestedLanguage, string imageLanguage, bool expected)
    {
        Assert.Equal(expected, EnumerableExtensions.IsLanguageMatch(imageLanguage, requestedLanguage));
    }

    [Theory]
    [InlineData("pt", "BR", "pt-BR")]
    [InlineData("es", "mx", "es-MX")]
    [InlineData("en", "US", "en-US")]
    [InlineData("zh-Hant", "TW", "zh-Hant")]
    [InlineData("zh_Hant", "TW", "zh-Hant")]
    [InlineData("de", "", "de")]
    [InlineData("", "BR", "")]
    public void NormalizeLanguageTag_UsesRegionOnlyWhenLanguageHasNoSubtag(string language, string countryCode, string expected)
    {
        Assert.Equal(expected, EnumerableExtensions.NormalizeLanguageTag(language, countryCode));
    }

    [Fact]
    public void OrderByLanguageDescending_RegionalMatchComesBeforeEnglishFallback()
    {
        var images = new[]
        {
            new RemoteImageInfo { Language = "en", CommunityRating = 10 },
            new RemoteImageInfo { Language = "pt-PT", CommunityRating = 3 },
            new RemoteImageInfo { Language = "pt", CommunityRating = 2 },
            new RemoteImageInfo { Language = "pt-br", CommunityRating = 1 },
            new RemoteImageInfo { Language = null, CommunityRating = 9 },
        };

        var result = images.OrderByLanguageDescending("pt-BR").ToList();

        Assert.Equal("pt-br", result[0].Language);
        Assert.Equal("pt-PT", result[1].Language);
        Assert.Equal("pt", result[2].Language);
        Assert.Equal("en", result[3].Language);
        Assert.Null(result[4].Language);
    }
}

