using BooksMetadataBaker.Services.Helpers;
using Xunit;

namespace BooksMetadataBaker.Tests;

public class MetadataHelpersTests
{
    [Theory]
    [InlineData("2020-05-01", "2020-05-01")]
    [InlineData("20200501", "2020-05-01")]
    [InlineData("202005", "2020-05-01")]
    [InlineData("2020", "2020")]
    [InlineData("May 1, 2020", "2020-05-01")]
    [InlineData("", "")]
    public void NormDate_NormalizesToIso(string raw, string expected)
    {
        Assert.Equal(expected, MetadataHelpers.NormDate(raw));
    }

    [Theory]
    [InlineData("One Piece - Volume 10", 10.0)]
    [InlineData("book 5", 5.0)]
    [InlineData("Vol. 3.5", 3.5)]
    [InlineData("no number", null)]
    public void ParseVolumeNumber_Parses(string title, double? expected)
    {
        Assert.Equal(expected, MetadataHelpers.ParseVolumeNumber(title));
    }

    [Theory]
    [InlineData("hentai", 18)]
    [InlineData("nsfw", 18)]
    [InlineData("seinen", 16)]
    [InlineData("horror", 16)]
    [InlineData("shounen", 13)]
    [InlineData("romance", 13)]
    [InlineData("adventure", 0)]
    public void InferAgeRating_ByGenreToken(string genre, int expected)
    {
        var meta = new Dictionary<string, string>();
        Assert.Equal(expected, MetadataHelpers.InferAgeRating(meta, new[] { genre }, new List<string>()));
    }

    [Theory]
    [InlineData("2020-05-01", 2020)]
    [InlineData("1999", 1999)]
    [InlineData("", 0)]
    public void ExtractYear_Parses(string date, int expected)
    {
        var meta = new Dictionary<string, string> { ["PublishedDate"] = date };
        Assert.Equal(expected, MetadataHelpers.ExtractYear(meta));
    }

    [Fact]
    public void ExtractYear_SeriesStartDateOutesEditionPublishedDate()
    {
        // e2e finding: with a Google Books key, a LightNovel matched on AniList
        // carries both the series StartDate (2013) and an edition PublishedDate
        // (2018) — series.json ReleaseYear must be the series start year.
        var meta = new Dictionary<string, string>
        {
            ["PublishedDate"] = "2018-10-30",
            ["StartDate"] = "2013-06-25"
        };
        Assert.Equal(2013, MetadataHelpers.ExtractYear(meta));
    }

    [Fact]
    public void ExtractYear_UsesPublishedDate_WhenNoSeriesStartDate()
    {
        // Pure Google Books books have no StartDate — the edition date stands.
        var meta = new Dictionary<string, string> { ["PublishedDate"] = "2006-01-01" };
        Assert.Equal(2006, MetadataHelpers.ExtractYear(meta));
    }

    [Fact]
    public void GetFirst_ReturnsFirstNonEmptyKey()
    {
        var meta = new Dictionary<string, string> { ["A"] = "", ["B"] = "value", ["C"] = "other" };
        Assert.Equal("value", MetadataHelpers.GetFirst(meta, "fallback", "A", "B", "C"));
        Assert.Equal("fallback", MetadataHelpers.GetFirst(meta, "fallback", "X", "Y"));
    }

    [Theory]
    [InlineData(null, "b", "b")]
    [InlineData("a", null, "a")]
    [InlineData("a", "b", "a; b")]
    [InlineData("", "", "")]
    public void Combine_JoinsErrors(string? a, string? b, string expected)
    {
        Assert.Equal(expected, MetadataHelpers.Combine(a, b));
    }

    [Fact]
    public void GetTags_IncludesFormatStatusSourceLanguageAndGenres()
    {
        var meta = new Dictionary<string, string>
        {
            ["Format"] = "MANGA",
            ["Status"] = "Ongoing",
            ["Source"] = "AniList",
            ["Language"] = "ja",
            ["Genres"] = "Action, Comedy"
        };
        var tags = MetadataHelpers.GetTags(meta);
        Assert.Contains("MANGA", tags);
        Assert.Contains("Ongoing", tags);
        Assert.Contains("AniList", tags);
        Assert.Contains("ja", tags);
        Assert.Contains("Action", tags);
        Assert.Contains("Comedy", tags);
    }
}
