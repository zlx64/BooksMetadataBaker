using BooksMetadataBaker.Services.Types;

namespace BooksMetadataBaker.Services.Helpers;

public static class EBookSidecarWriter
{
    /// <summary>Sidecar key holding the original (uploaded/source) file name.</summary>
    public const string SourceFileNameKey = "SourceFileName";

    /// <summary>
    /// Writes a minimal sidecar that records which source file a library file
    /// came from. Written right after the file is committed so concurrent
    /// uploads of other numberless ebooks see the name as taken; the full
    /// summary written after the metadata pipeline replaces it.
    /// </summary>
    public static void WriteSourceMarker(string filePath, string sourceFileName, ILogger logger)
    {
        try
        {
            var json = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                [SourceFileNameKey] = sourceFileName,
                ["TimestampUtc"] = DateTime.UtcNow
            });
            File.WriteAllText(filePath + ".meta.json", json);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed writing source marker for {File}", filePath);
        }
    }

    /// <summary>
    /// Source file name recorded in a library file's sidecar, or null when
    /// there is no sidecar or it predates source tracking.
    /// </summary>
    public static string? ReadSourceFileName(string filePath)
    {
        try
        {
            var sidecar = filePath + ".meta.json";
            if (!File.Exists(sidecar))
                return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(sidecar));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty(SourceFileNameKey, out var v)
                   && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void Write(SidecarSummary summary, ILogger logger)
    {
        try
        {
            var sidecar = summary.FilePath + ".meta.json";
            var obj = new Dictionary<string, object?>
            {
                ["AppliedTitle"] = MetadataHelpers.GetFirst(summary.Metadata, summary.FallbackTitle, "Title", "TitleEnglish", "TitleRomaji", "TitleNative"),
                ["Success"] = summary.Success,
                ["MetadataApplied"] = summary.MetadataApplied,
                ["GhostscriptRan"] = summary.GhostscriptRan,
                ["Errors"] = summary.Errors,
                ["TimestampUtc"] = DateTime.UtcNow
            };
            if (!string.IsNullOrWhiteSpace(summary.SourceFileName))
                obj[SourceFileNameKey] = summary.SourceFileName;
            foreach (var kv in summary.Metadata) obj[kv.Key] = kv.Value;
            var json = JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(sidecar, json);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed writing sidecar metadata for {File}", summary.FilePath);
        }
    }
}
