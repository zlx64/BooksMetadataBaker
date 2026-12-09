using System.Text.Json;
using BooksMetadataBaker.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

public class KavitaMetadataWriterTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"kavita_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static KavitaMetadataWriter CreateWriter() => new(NullLogger<KavitaMetadataWriter>.Instance);

    private static Dictionary<string, string> Meta() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Title"] = "My Series",
        ["Description"] = "A great story.",
        ["Publisher"] = "Kodansha",
        ["PublishedDate"] = "2021-06-15",
        ["Genres"] = "Action, Comedy",
        ["Authors"] = "Author A, Author B",
        ["Language"] = "ja",
        ["SourceUrl"] = "https://example.com/series"
    };

    [Fact]
    public async Task WriteAsync_Special_WritesSeriesJsonToTitleFolder()
    {
        var dir = CreateTempDir();
        try
        {
            var specials = Directory.CreateDirectory(Path.Combine(dir, "Specials")).FullName;

            await CreateWriter().WriteAsync(Path.Combine(specials, "My Series SP01.cbz"), Meta(), "Fallback");

            Assert.True(File.Exists(Path.Combine(dir, "series.json")));
            Assert.False(File.Exists(Path.Combine(specials, "series.json")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task WriteAsync_CreatesSeriesJsonWithMappedFields()
    {
        var dir = CreateTempDir();
        try
        {
            var file = Path.Combine(dir, "My Series - Volume 1.cbz");

            await CreateWriter().WriteAsync(file, Meta(), "Fallback");

            var path = Path.Combine(dir, "series.json");
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var root = doc.RootElement;
            Assert.Equal("My Series", root.GetProperty("Title").GetString());
            Assert.Equal("A great story.", root.GetProperty("Summary").GetString());
            Assert.Equal("Kodansha", root.GetProperty("Publisher").GetString());
            Assert.Equal(2021, root.GetProperty("ReleaseYear").GetInt32());
            Assert.Equal("ja", root.GetProperty("Language").GetString());
            Assert.Equal("https://example.com/series", root.GetProperty("SourceUrl").GetString());
            Assert.Equal(["Author A", "Author B"], root.GetProperty("Authors").EnumerateArray().Select(a => a.GetString()));
            Assert.Equal(["Action", "Comedy"], root.GetProperty("Genres").EnumerateArray().Select(g => g.GetString()));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_NoMetadata_FallsBackToTitleAndLeavesNoTempFiles()
    {
        // The atomic write (temp file + move) must not leave .tmp- leftovers.
        var dir = CreateTempDir();
        try
        {
            var file = Path.Combine(dir, "Some Book.pdf");

            await CreateWriter().WriteAsync(file, new Dictionary<string, string>(), "Fallback Title");

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "series.json")));
            Assert.Equal("Fallback Title", doc.RootElement.GetProperty("Title").GetString());
            Assert.Empty(Directory.GetFiles(dir, "*.tmp-*"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_MergesWithExistingSeriesJson()
    {
        // Keys the writer does not produce survive; conflicting keys are
        // overwritten with fresh values.
        var dir = CreateTempDir();
        try
        {
            var seriesJson = Path.Combine(dir, "series.json");
            await File.WriteAllTextAsync(seriesJson,
                """{ "Title": "Old Title", "Webhook": "https://example.com/hook", "AgeRating": "Unknown" }""");

            await CreateWriter().WriteAsync(Path.Combine(dir, "My Series - Volume 1.cbz"), Meta(), "Fallback");

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(seriesJson));
            var root = doc.RootElement;
            Assert.Equal("My Series", root.GetProperty("Title").GetString());                    // overwritten
            Assert.Equal("https://example.com/hook", root.GetProperty("Webhook").GetString());  // preserved
            Assert.Equal(0, root.GetProperty("AgeRating").GetInt32());                          // overwritten (no age signals)
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_OverwritesInvalidSeriesJsonWithoutThrowing()
    {
        var dir = CreateTempDir();
        try
        {
            var seriesJson = Path.Combine(dir, "series.json");
            await File.WriteAllTextAsync(seriesJson, "{ this is not json");

            await CreateWriter().WriteAsync(Path.Combine(dir, "My Series - Volume 1.cbz"), Meta(), "Fallback");

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(seriesJson));
            Assert.Equal("My Series", doc.RootElement.GetProperty("Title").GetString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_AdultGenre_InfersAgeRating18()
    {
        var dir = CreateTempDir();
        try
        {
            var meta = Meta();
            meta["Genres"] = "Hentai";

            await CreateWriter().WriteAsync(Path.Combine(dir, "My Series - Volume 1.cbz"), meta, "Fallback");

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "series.json")));
            Assert.Equal(18, doc.RootElement.GetProperty("AgeRating").GetInt32());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WriteAsync_SecondWriteForSameSeries_ProducesValidJson()
    {
        // Simulates baking volumes 1 and 2 back to back: the merged file must
        // stay valid JSON after every write.
        var dir = CreateTempDir();
        try
        {
            var writer = CreateWriter();
            await writer.WriteAsync(Path.Combine(dir, "My Series - Volume 1.cbz"), Meta(), "Fallback");
            await writer.WriteAsync(Path.Combine(dir, "My Series - Volume 2.cbz"), Meta(), "Fallback");

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "series.json")));
            Assert.Equal("My Series", doc.RootElement.GetProperty("Title").GetString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
