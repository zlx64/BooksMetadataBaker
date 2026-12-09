using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using BooksMetadataBaker.Services;
using BooksMetadataBaker.Services.Helpers;
using BooksMetadataBaker.Services.Types;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

/// <summary>
/// Runs the real Calibre (ebook-meta) and Ghostscript on small generated
/// PDF and EPUB files, then reads the metadata back with ebook-meta.
/// No-op where the tools are missing (e.g. Windows dev machines); required
/// in the Linux test image (BMB_REQUIRE_TOOLS=1).
/// </summary>
public sealed class CalibreIntegrationTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), $"calibre_it_{Guid.NewGuid():N}");

    public CalibreIntegrationTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
    }

    private static readonly Dictionary<string, string> Metadata = new()
    {
        ["Authors"] = "Ao Jyumonji",
        ["Description"] = "Haruhiro wakes up in a world he does not remember.",
        ["Publisher"] = "J-Novel Club",
        ["PublishedDate"] = "2014-06-25",
        ["Genres"] = "Fantasy, Adventure",
        ["AverageScore"] = "78",
    };

    private static EBookMetadataUpdater NewUpdater(bool ghostscript = true) => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Tools:SidecarMetadataEnabled"] = "false",
            ["Tools:GhostscriptEnabled"] = ghostscript ? "true" : "false",
        }).Build(),
        NullLogger<EBookMetadataUpdater>.Instance);

    private static string? EbookMeta => CalibreMetadataUpdater.ResolveEbookMeta("ebook-meta");

    [Fact]
    public async Task Epub_DirectAttempt_WritesMetadataReadableByCalibre()
    {
        if (!TestEnv.Has(EbookMeta is not null, "Calibre (ebook-meta)"))
            return;
        var path = Path.Combine(dir, "Grimgar - Volume 1.epub");
        WriteMinimalEpub(path);

        var attempts = await NewUpdater().RunPipelineAsync(path, Metadata, "Grimgar", CancellationToken.None);

        Assert.True(attempts[0].Success, attempts[0].ErrorMessage);
        var meta = await ReadMetaAsync(path);
        Assert.Contains("Grimgar - Volume 1", meta["Title"]);
        Assert.Contains("Ao Jyumonji", meta["Author(s)"]);
        Assert.Contains("Grimgar", meta["Series"]);
        Assert.Contains("J-Novel Club", meta["Publisher"]);
    }

    [Fact]
    public async Task Pdf_DirectAttempt_WritesTitleAndAuthor()
    {
        if (!TestEnv.Has(EbookMeta is not null, "Calibre (ebook-meta)"))
            return;
        var path = Path.Combine(dir, "Grimgar - Volume 2.pdf");
        WriteMinimalPdf(path);

        var attempts = await NewUpdater().RunPipelineAsync(path, Metadata, "Grimgar", CancellationToken.None);

        Assert.True(attempts[0].Success, attempts[0].ErrorMessage);
        var meta = await ReadMetaAsync(path);
        Assert.Contains("Grimgar - Volume 2", meta["Title"]);
        Assert.Contains("Ao Jyumonji", meta["Author(s)"]);
    }

    [Fact]
    public async Task Pdf_RepairAttempt_RunsGhostscriptThenCalibre()
    {
        var gs = ToolResolver.Resolve("gs", ["gs"]);
        if (!TestEnv.Has(EbookMeta is not null && gs is not null, "Calibre (ebook-meta) and Ghostscript (gs)"))
            return;
        var path = Path.Combine(dir, "Grimgar - Volume 3.pdf");
        WriteMinimalPdf(path);

        var repair = await NewUpdater().RepairAttemptAsync(
            new MetadataRequest(path, Metadata, "Grimgar"), CancellationToken.None);

        Assert.True(repair.Success, repair.ErrorMessage);
        Assert.True(repair.GhostscriptRan);
        var meta = await ReadMetaAsync(path);
        Assert.Contains("Grimgar - Volume 3", meta["Title"]);
        Assert.Contains("Ao Jyumonji", meta["Author(s)"]);
    }

    // `ebook-meta <file>` prints "Field   : value" lines.
    private static async Task<Dictionary<string, string>> ReadMetaAsync(string path)
    {
        var psi = new ProcessStartInfo(EbookMeta!) { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(path);
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in stdout.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            result.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
        }
        return result;
    }

    // One blank page; the xref offsets are computed so the file is valid.
    private static void WriteMinimalPdf(string path)
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        ];
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets)
            sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
    }

    private static void WriteMinimalEpub(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add("mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Add("META-INF/container.xml",
            """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
        Add("content.opf",
            """<?xml version="1.0" encoding="UTF-8"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="id"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>Placeholder</dc:title><dc:identifier id="id">urn:uuid:00000000-0000-0000-0000-000000000001</dc:identifier><dc:language>en</dc:language></metadata><manifest><item id="c1" href="c1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/></spine></package>""");
        Add("c1.xhtml",
            """<?xml version="1.0" encoding="UTF-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title>1</title></head><body><p>Chapter 1</p></body></html>""");

        void Add(string name, string content, CompressionLevel level = CompressionLevel.Optimal)
        {
            using var w = new StreamWriter(zip.CreateEntry(name, level).Open(), new UTF8Encoding(false));
            w.Write(content);
        }
    }
}
