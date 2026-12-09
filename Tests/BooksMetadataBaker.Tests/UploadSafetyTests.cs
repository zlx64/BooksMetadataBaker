using BooksMetadataBaker.Models;
using BooksMetadataBaker.Services;
using BooksMetadataBaker.Services.Abstract;
using BooksMetadataBaker.Services.Comic;
using BooksMetadataBaker.Services.Helpers;
using BooksMetadataBaker.Services.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

/// <summary>
/// Atomic library writes, concurrent special numbering and collision-safe
/// naming of numberless ebooks.
/// </summary>
public sealed class UploadSafetyTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"upl_safety_{Guid.NewGuid():N}");

    public UploadSafetyTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    // Writes `content`, optionally after a delay, then optionally fails/cancels.
    private sealed class ScriptedFormFile(string fileName, byte[] content, int delayMs = 0, Exception? failAfterWrite = null) : IFormFile
    {
        public string ContentType => "application/octet-stream";
        public string ContentDisposition => null!;
        public IHeaderDictionary Headers => null!;
        public long Length => content.Length;
        public string Name => "file";
        public string FileName { get; } = fileName;
        public Stream OpenReadStream() => new MemoryStream(content);
        public void CopyTo(Stream target) => target.Write(content);

        public async Task CopyToAsync(Stream target, CancellationToken cancellationToken = default)
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, CancellationToken.None);
            await target.WriteAsync(content, cancellationToken);
            if (failAfterWrite is not null)
                throw failAfterWrite;
        }
    }

    private sealed class NoopEBookUpdater : IEBookMetadataUpdater
    {
        public Task<IReadOnlyList<EBookMetadataAttemptResult>> RunPipelineAsync(string filePath, IDictionary<string, string> metadata, string fallbackTitle, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<EBookMetadataAttemptResult>>(
                [new EBookMetadataAttemptResult(filePath, EBookMetadataAttemptStage.Direct, true, null, false, true, [])]);

        public void WriteSidecarSummary(string filePath, IDictionary<string, string> metadata, string fallbackTitle, bool success, string? errors, bool metadataApplied, bool ghostscriptRan, string? sourceFileName = null)
        {
        }
    }

    private sealed class NoopComicUpdater : IComicMetadataUpdater
    {
        public Task<IReadOnlyList<EBookMetadataAttemptResult>> RunPipelineAsync(string filePath, IDictionary<string, string> metadata, string fallbackTitle, ParsedComicFilename parsed, BookType type, CancellationToken ct, Func<string, string>? splitFileNameForVolume = null)
            => Task.FromResult<IReadOnlyList<EBookMetadataAttemptResult>>(
                [new EBookMetadataAttemptResult(filePath, EBookMetadataAttemptStage.ComicInfo, true, null, false, true, [])]);
    }

    private sealed class NoopKavitaWriter : IKavitaMetadataWriter
    {
        public Task WriteAsync(string filePath, IDictionary<string, string> metadata, string fallbackTitle) => Task.CompletedTask;
    }

    private sealed class EmptyMetadata : IAggregatedMetadataService
    {
        public Task<Dictionary<string, string>> FetchMetadataAsync(string title, BookType type, CancellationToken ct = default)
            => Task.FromResult(new Dictionary<string, string>());
    }

    private UploadProcessingService CreateService() =>
        new(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["PdfLibrary:RootFolder"] = root })
                .Build(),
            new EmptyMetadata(), new NoopEBookUpdater(), new NoopComicUpdater(), new NoopKavitaWriter(),
            new MemoryCache(new MemoryCacheOptions()), NullLogger<UploadProcessingService>.Instance);

    private string TitleFolder(string typeFolder, string title) => Path.Combine(root, typeFolder, title);

    private static string[] HiddenTempFiles(string dir) =>
        Directory.Exists(dir)
            ? Directory.GetFiles(dir, ".*.part-*", SearchOption.AllDirectories)
            : [];

    // --- Atomic writes -------------------------------------------------------

    [Fact]
    public async Task FailedUpload_KeepsExistingFile_AndLeavesNoPartialFile()
    {
        var service = CreateService();
        var info = new UploadRequest { Title = "Series", Type = BookType.Manga };
        var first = await service.ProcessSingleAsync(info, new ScriptedFormFile("Series v01.cbz", [1, 2, 3]), CancellationToken.None);
        var saved = Path.Combine(TitleFolder("Manga", "Series"), first.Result.File);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(saved));

        var (result, _, _, _) = await service.ProcessSingleAsync(info,
            new ScriptedFormFile("Series v01.cbz", [9, 9], failAfterWrite: new IOException("connection dropped")),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(saved));
        Assert.Empty(HiddenTempFiles(root));
    }

    [Fact]
    public async Task CancelledUpload_LeavesNoFileInLibrary()
    {
        var service = CreateService();
        var info = new UploadRequest { Title = "Book", Type = BookType.Book };

        var (_, _, cancelled, _) = await service.ProcessSingleAsync(info,
            new ScriptedFormFile("Book 3.pdf", [1, 2], failAfterWrite: new OperationCanceledException()),
            CancellationToken.None);

        Assert.True(cancelled);
        var folder = TitleFolder("Novel", "Book");
        Assert.False(File.Exists(Path.Combine(folder, "Book - Volume 3.pdf")));
        Assert.Empty(HiddenTempFiles(root));
    }

    [Fact]
    public void AtomicFile_TempPathIsHiddenSibling()
    {
        var target = Path.Combine(root, "x", "Book.pdf");
        var tmp = AtomicFile.TempPathFor(target);

        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(target)), Path.GetDirectoryName(tmp));
        Assert.StartsWith(".Book.pdf.part-", Path.GetFileName(tmp));
    }

    // --- Specials numbering under concurrency --------------------------------

    [Fact]
    public async Task ConcurrentUnnumberedSpecials_GetDistinctNumbers()
    {
        var service = CreateService();
        var info = new UploadRequest { Title = "Series", Type = BookType.Manga };

        var uploads = Enumerable.Range(1, 4)
            .Select(i => service.ProcessSingleAsync(info,
                new ScriptedFormFile($"Bonus Art {(char)('A' + i)}.cbz", [(byte)i], delayMs: 50),
                CancellationToken.None))
            .ToArray();
        var results = await Task.WhenAll(uploads);

        var names = results.Select(r => r.Result.File).ToList();
        Assert.Equal(4, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var specials = Directory.GetFiles(Path.Combine(TitleFolder("Manga", "Series"), "Specials"), "*.cbz");
        Assert.Equal(4, specials.Length);
        var contents = specials.Select(f => File.ReadAllBytes(f)[0]).OrderBy(b => b).ToArray();
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, contents);
    }

    // --- Numberless ebooks ---------------------------------------------------

    [Fact]
    public async Task NumberlessEbooks_DifferentSources_DoNotOverwrite_SameSourceReplaces()
    {
        var service = CreateService();
        var info = new UploadRequest { Title = "Dune", Type = BookType.Book };
        var folder = TitleFolder("Novel", "Dune");

        await service.ProcessSingleAsync(info, new ScriptedFormFile("dune_main.pdf", [1]), CancellationToken.None);
        await service.ProcessSingleAsync(info, new ScriptedFormFile("dune_extras.pdf", [2]), CancellationToken.None);

        Assert.Equal([1], await File.ReadAllBytesAsync(Path.Combine(folder, "Dune.pdf")));
        Assert.Equal([2], await File.ReadAllBytesAsync(Path.Combine(folder, "Dune (2).pdf")));

        // Re-uploading the first source replaces its own file only.
        await service.ProcessSingleAsync(info, new ScriptedFormFile("dune_main.pdf", [3]), CancellationToken.None);
        Assert.Equal([3], await File.ReadAllBytesAsync(Path.Combine(folder, "Dune.pdf")));
        Assert.Equal([2], await File.ReadAllBytesAsync(Path.Combine(folder, "Dune (2).pdf")));
        Assert.Equal(2, Directory.GetFiles(folder, "*.pdf").Length);
    }

    [Fact]
    public async Task ConcurrentNumberlessEbooks_DoNotOverwriteEachOther()
    {
        var service = CreateService();
        var info = new UploadRequest { Title = "Dune", Type = BookType.Book };

        await Task.WhenAll(
            service.ProcessSingleAsync(info, new ScriptedFormFile("a.pdf", [1], delayMs: 50), CancellationToken.None),
            service.ProcessSingleAsync(info, new ScriptedFormFile("b.pdf", [2], delayMs: 50), CancellationToken.None));

        var files = Directory.GetFiles(TitleFolder("Novel", "Dune"), "*.pdf");
        Assert.Equal(2, files.Length);
    }

    [Fact]
    public void GetUniqueEBookPath_LegacyFileWithoutSidecar_IsReplaced()
    {
        var folder = Path.Combine(root, "legacy");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Dune.pdf"), "old");

        var path = UploadProcessingService.GetUniqueEBookPath(folder, "Dune", "anything.pdf");

        Assert.Equal(Path.Combine(folder, "Dune.pdf"), path);
    }

    [Fact]
    public void GetUniqueEBookPath_SourceIsTarget_ReprocessesInPlace()
    {
        var folder = Path.Combine(root, "inplace");
        Directory.CreateDirectory(folder);
        var existing = Path.Combine(folder, "Dune.pdf");
        File.WriteAllText(existing, "x");
        EBookSidecarWriter.WriteSourceMarker(existing, "original.pdf", NullLogger.Instance);

        var path = UploadProcessingService.GetUniqueEBookPath(folder, "Dune", "Dune.pdf", Path.GetFullPath(existing));

        Assert.Equal(existing, path);
    }

    [Fact]
    public void GetUniqueEBookPath_NumberedVolume_IsDeterministic()
    {
        var folder = Path.Combine(root, "numbered");
        Directory.CreateDirectory(folder);
        var existing = Path.Combine(folder, "Dune - Volume 1.pdf");
        File.WriteAllText(existing, "x");
        EBookSidecarWriter.WriteSourceMarker(existing, "other.pdf", NullLogger.Instance);

        var path = UploadProcessingService.GetUniqueEBookPath(folder, "Dune", "Dune v01.pdf");

        Assert.Equal(existing, path);
    }
}
