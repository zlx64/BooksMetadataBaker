using System.Text.Json;
using BooksMetadataBaker.Services.Helpers;
using BooksMetadataBaker.Services.Types;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

public class EBookSidecarWriterTests
{
    // EBookSidecarWriter is a static class — use the untyped null logger.
    private static Microsoft.Extensions.Logging.ILogger NullLog =>
        Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sidecar_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Write_CreatesMetaJsonWithFlagsAndFlattenedMetadata()
    {
        var dir = CreateTempDir();
        try
        {
            var file = Path.Combine(dir, "book.pdf");
            File.WriteAllText(file, "x");
            var summary = new SidecarSummary(
                file,
                new Dictionary<string, string> { ["Title"] = "My Book", ["Authors"] = "Author A" },
                "Fallback",
                Success: true,
                Errors: null,
                MetadataApplied: true,
                GhostscriptRan: false);

            EBookSidecarWriter.Write(summary, NullLog);

            var path = file + ".meta.json";
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            Assert.Equal("My Book", root.GetProperty("AppliedTitle").GetString());
            Assert.True(root.GetProperty("Success").GetBoolean());
            Assert.True(root.GetProperty("MetadataApplied").GetBoolean());
            Assert.False(root.GetProperty("GhostscriptRan").GetBoolean());
            // Fetched metadata is flattened into the sidecar.
            Assert.Equal("My Book", root.GetProperty("Title").GetString());
            Assert.Equal("Author A", root.GetProperty("Authors").GetString());
            Assert.Equal(JsonValueKind.String, root.GetProperty("TimestampUtc").ValueKind);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_NoTitleKey_UsesFallbackTitle()
    {
        var dir = CreateTempDir();
        try
        {
            var file = Path.Combine(dir, "book.epub");
            File.WriteAllText(file, "x");
            var summary = new SidecarSummary(
                file, new Dictionary<string, string> { ["Authors"] = "A" }, "Fallback Title",
                Success: false, Errors: "Direct: failed", MetadataApplied: false, GhostscriptRan: true);

            EBookSidecarWriter.Write(summary, NullLog);

            using var doc = JsonDocument.Parse(File.ReadAllText(file + ".meta.json"));
            var root = doc.RootElement;
            Assert.Equal("Fallback Title", root.GetProperty("AppliedTitle").GetString());
            Assert.Equal("Direct: failed", root.GetProperty("Errors").GetString());
            Assert.True(root.GetProperty("GhostscriptRan").GetBoolean());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_UnwritablePath_LogsAndDoesNotThrow()
    {
        // A missing directory must not bubble an exception out of the pipeline.
        var summary = new SidecarSummary(
            Path.Combine(Path.GetTempPath(), $"no_such_dir_{Guid.NewGuid():N}", "book.pdf"),
            new Dictionary<string, string>(), "Fallback",
            Success: true, Errors: null, MetadataApplied: true, GhostscriptRan: false);

        var ex = Record.Exception(() => EBookSidecarWriter.Write(summary, NullLog));
        Assert.Null(ex);
    }
}
