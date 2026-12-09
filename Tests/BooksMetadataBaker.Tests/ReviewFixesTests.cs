using BooksMetadataBaker.Services;
using BooksMetadataBaker.Services.Comic;
using BooksMetadataBaker.Services.Helpers;
using BooksMetadataBaker.Startup;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BooksMetadataBaker.Tests;

/// <summary>Author splitting, star ratings, ebook-meta args and config validation.</summary>
public class ReviewFixesTests
{
    // --- Authors -------------------------------------------------------------

    [Theory]
    [InlineData("J. R. R. Tolkien", new[] { "J. R. R. Tolkien" })]
    [InlineData("Tolkien, J. R. R.", new[] { "J. R. R. Tolkien" })]
    [InlineData("Rowling, J.K.", new[] { "J.K. Rowling" })]
    [InlineData("Neil Gaiman, Terry Pratchett", new[] { "Neil Gaiman", "Terry Pratchett" })]
    [InlineData("Martin Luther King, Jr.", new[] { "Martin Luther King Jr." })]
    [InlineData("Tolkien, J. R. R.; Gaiman, N.", new[] { "J. R. R. Tolkien", "N. Gaiman" })]
    [InlineData("A & B | C", new[] { "A", "B", "C" })]
    [InlineData("", new string[0])]
    public void SplitAuthorNames_RespectsLastFirstAndSuffixes(string raw, string[] expected)
    {
        Assert.Equal(expected, MetadataHelpers.SplitAuthorNames(raw));
    }

    [Fact]
    public void ComicInfoWriter_NormalizesLastFirstAuthor()
    {
        var meta = new Dictionary<string, string> { ["Authors"] = "Tolkien, J. R. R." };
        var model = ComicInfoMapper.Map(null, meta, new ParsedComicFilename("1", null, false, null, null), BooksMetadataBaker.Models.BookType.Manga, "Hobbit");

        Assert.Equal("J. R. R. Tolkien", model.Writer);
    }

    // --- Ratings -------------------------------------------------------------

    [Theory]
    [InlineData("78", "4")]
    [InlineData("85", "4.5")]
    [InlineData("100", "5")]
    [InlineData("3", "0")]
    public void GetStarRating_ScalesAniListScore(string score, string expected)
    {
        Assert.Equal(expected, MetadataHelpers.GetStarRating(new Dictionary<string, string> { ["AverageScore"] = score }));
    }

    [Theory]
    [InlineData("78", "8")]
    [InlineData("85", "9")]
    [InlineData("100", "10")]
    public void GetCalibreRating_UsesHalfStarScale(string score, string expected)
    {
        Assert.Equal(expected, MetadataHelpers.GetCalibreRating(new Dictionary<string, string> { ["AverageScore"] = score }));
    }

    [Fact]
    public void GetStarRating_IgnoresAgeRating()
    {
        Assert.Equal("", MetadataHelpers.GetStarRating(new Dictionary<string, string> { ["Rating"] = "Teen" }));
    }

    [Fact]
    public void EbookMetaArgs_UseScaledRating_AndExplicitTitle()
    {
        var meta = new Dictionary<string, string>
        {
            ["AverageScore"] = "78",
            ["Rating"] = "Mature",
            ["Authors"] = "Tolkien, J. R. R."
        };

        var args = CalibreMetadataUpdater.BuildEbookMetaArgs("/tmp/0f3a9c.pdf", meta, "The Hobbit", bookTitle: "The Hobbit - Volume 1");

        // ebook-meta counts half stars: 78/100 -> 4 stars -> 8.
        Assert.Equal("8", args[args.IndexOf("--rating") + 1]);
        Assert.DoesNotContain("Mature", args);
        Assert.Equal("The Hobbit - Volume 1", args[args.IndexOf("--title") + 1]);
        Assert.Equal("J. R. R. Tolkien", args[args.IndexOf("--authors") + 1]);
    }

    // --- Config validation ---------------------------------------------------

    private static IConfiguration Config(string? value) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["X:Y"] = value }).Build();

    [Theory]
    [InlineData(null, 7)]
    [InlineData("", 7)]
    [InlineData("12", 12)]
    public void ReadPositiveInt_ParsesOrDefaults(string? value, int expected)
    {
        Assert.Equal(expected, ConfigValues.ReadPositiveInt(Config(value), "X:Y", 7));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    public void ReadPositiveInt_InvalidValue_ThrowsClearMessage(string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ConfigValues.ReadPositiveInt(Config(value), "X:Y", 7));
        Assert.Contains("X:Y", ex.Message);
        Assert.Contains(value, ex.Message);
    }
}
