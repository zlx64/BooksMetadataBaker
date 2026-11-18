using BooksMetadataBaker.Controllers;
using BooksMetadataBaker.Models;
using BooksMetadataBaker.Services;
using BooksMetadataBaker.Services.Abstract;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

public class UploadControllerTests
{
    private sealed class FakeFormFile : IFormFile
    {
        private readonly byte[] content;
        public FakeFormFile(string fileName, byte[]? content = null)
        {
            FileName = fileName;
            this.content = content ?? [1, 2, 3];
        }
        public string ContentType => "application/octet-stream";
        public string ContentDisposition => null!;
        public IHeaderDictionary Headers => null!;
        public long Length => content.Length;
        public string Name => "files";
        public string FileName { get; }
        public Stream OpenReadStream() => new MemoryStream(content, writable: false);
        public void CopyTo(Stream target) => OpenReadStream().CopyTo(target);
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) =>
            OpenReadStream().CopyToAsync(target, cancellationToken);
    }

    private sealed class FakeFormFileCollection : List<IFormFile>, IFormFileCollection
    {
        public FakeFormFileCollection(params IFormFile[] files) : base(files) { }
        public string ContentType => string.Empty;
        public string ContentDisposition => string.Empty;
        public IHeaderDictionary Headers => null!;
        public long Length => this.Sum(f => f.Length);
        public string Name => "files";
        public string FileName => string.Join(",", this.Select(f => f.FileName));
        public Stream OpenReadStream() => throw new NotSupportedException();
        public void CopyTo(Stream target) => throw new NotSupportedException();
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        IFormFile? IFormFileCollection.this[string name] =>
            this.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

        IFormFile? IFormFileCollection.GetFile(string name) => ((IFormFileCollection)this)[name];

        IReadOnlyList<IFormFile> IFormFileCollection.GetFiles(string name) =>
            this.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    /// <summary>Records the files routed through it; every file succeeds.</summary>
    private sealed class RecordingProcessor : IUploadProcessingService
    {
        public List<string> ProcessedFileNames { get; } = [];
        public IDictionary<string, string> Metadata { get; } = new Dictionary<string, string> { ["Title"] = "T" };

        public Task<(EBookUploadProcessResult Result, IDictionary<string, string> Metadata, bool Cancelled, string? Error)> ProcessSingleAsync(UploadRequest info, IFormFile file, CancellationToken ct)
        {
            ProcessedFileNames.Add(file.FileName);
            var result = new EBookUploadProcessResult(file.FileName, true, null, 1, Metadata, false, false, false, EBookFormat.Pdf, false, 0, []);
            return Task.FromResult((result, Metadata, false, (string?)null));
        }

        public Task<(EBookUploadProcessResult Result, IDictionary<string, string> Metadata, bool Cancelled, string? Error)> ProcessServerFileAsync(UploadRequest info, string sourcePath, bool moveOriginals, CancellationToken ct) => throw new NotSupportedException();
        public Task<(EBookUploadProcessResult Result, IDictionary<string, string> Metadata, bool Cancelled, string? Error)> ProcessServerImageFolderAsync(UploadRequest info, string sourceFolder, bool moveOriginals, CancellationToken ct) => throw new NotSupportedException();
        public Task<(EBookUploadProcessResult Result, IDictionary<string, string> Metadata, bool Cancelled, string? Error)> ProcessImageFolderUploadAsync(UploadRequest info, IFormFileCollection files, string? folderName, string? relativePathsJson, CancellationToken ct) => throw new NotSupportedException();
    }

    private static (UploadController Controller, RecordingProcessor Processor) Create()
    {
        var config = new ConfigurationBuilder().Build();
        var processor = new RecordingProcessor();
        return (new UploadController(processor, config, NullLogger<UploadController>.Instance), processor);
    }

    private static UploadRequest Info(string title = "My Series") => new() { Title = title, Type = BookType.Manga };

    [Fact]
    public async Task Batch_ValidFiles_ProcessesAllInOrder()
    {
        var (controller, processor) = Create();
        var files = new FakeFormFileCollection(
            new FakeFormFile("My Series v01.cbz"),
            new FakeFormFile("My Series v02.cbz"),
            new FakeFormFile("My Series v03.cbz"));

        var action = await controller.UploadBatch(Info(), files, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(action);
        var value = ok.Value!;

        Assert.Equal(["My Series v01.cbz", "My Series v02.cbz", "My Series v03.cbz"], processor.ProcessedFileNames);

        var results = Assert.IsAssignableFrom<IEnumerable<EBookUploadProcessResult>>(
            value.GetType().GetProperty("Files")!.GetValue(value));
        Assert.Equal(3, results.Count());
        Assert.All(results, r => Assert.True(r.Success));

        // Metadata is surfaced once for the whole batch.
        var metadata = Assert.IsAssignableFrom<IDictionary<string, string>>(
            value.GetType().GetProperty("Metadata")!.GetValue(value));
        Assert.Equal("T", metadata["Title"]);

        Assert.False((bool)value.GetType().GetProperty("Cancelled")!.GetValue(value)!);
    }

    [Fact]
    public async Task Batch_MissingTitle_IsRejected()
    {
        var (controller, processor) = Create();

        var action = await controller.UploadBatch(Info(""), new FakeFormFileCollection(new FakeFormFile("a.pdf")), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(action);
        Assert.Empty(processor.ProcessedFileNames);
    }

    [Fact]
    public async Task Batch_NoFiles_IsRejected()
    {
        var (controller, processor) = Create();

        var action = await controller.UploadBatch(Info(), null, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(action);
        Assert.Empty(processor.ProcessedFileNames);
    }

    [Fact]
    public async Task Batch_UnsupportedExtension_IsRejectedBeforeProcessing()
    {
        var (controller, processor) = Create();
        var files = new FakeFormFileCollection(
            new FakeFormFile("good.pdf"),
            new FakeFormFile("bad.exe"));

        var action = await controller.UploadBatch(Info(), files, CancellationToken.None);
        var bad = Assert.IsType<BadRequestObjectResult>(action);

        Assert.Contains("bad.exe", bad.Value!.ToString());
        Assert.Empty(processor.ProcessedFileNames);
    }

    [Fact]
    public async Task Batch_TooManyFiles_IsRejected()
    {
        var (controller, processor) = Create();
        var files = new FakeFormFileCollection(
            Enumerable.Range(0, 51).Select(i => new FakeFormFile($"file{i:00}.pdf")).ToArray());

        var action = await controller.UploadBatch(Info(), files, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(action);
        Assert.Empty(processor.ProcessedFileNames);
    }

    [Fact]
    public async Task Batch_OversizedInTotal_IsRejected()
    {
        var (controller, processor) = Create();
        // Two "300MB" files together exceed the 512MB request limit even
        // though each is under the 500MB per-file limit.
        var files = new FakeFormFileCollection(new BigFile("big1.pdf", 300 * 1024 * 1024), new BigFile("big2.pdf", 300 * 1024 * 1024));

        var action = await controller.UploadBatch(Info(), files, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(action);
        Assert.Empty(processor.ProcessedFileNames);
    }

    [Fact]
    public void PreviewNames_ValidRequest_ReturnsNamesInOrder()
    {
        var (controller, _) = Create();
        var request = new UploadController.PreviewNamesRequest(
            "My Series", "Manga",
            new List<string> { "My Series v01.cbz", "My Series c053.cbz", "My Series SP02.cbz", "art.zip" });

        var action = controller.PreviewNames(request);
        var ok = Assert.IsType<OkObjectResult>(action);
        var value = ok.Value!;

        var names = Assert.IsAssignableFrom<IEnumerable<string>>(
            value.GetType().GetProperty("names")!.GetValue(value));
        Assert.Equal(
        [
            "My Series - Volume 1.cbz",
            "My Series - Volume 53.cbz",
            "Specials/My Series SP02.cbz",
            "Specials/My Series SP01.cbz"
        ], names);
    }

    [Fact]
    public void PreviewNames_MissingTitle_IsRejected()
    {
        var (controller, _) = Create();
        var request = new UploadController.PreviewNamesRequest("", "Manga", new List<string> { "a.cbz" });

        Assert.IsType<BadRequestObjectResult>(controller.PreviewNames(request));
    }

    [Fact]
    public void PreviewNames_UnknownType_IsRejected()
    {
        var (controller, _) = Create();
        var request = new UploadController.PreviewNamesRequest("My Series", "NotAType", new List<string> { "a.cbz" });

        Assert.IsType<BadRequestObjectResult>(controller.PreviewNames(request));
    }

    [Fact]
    public void PreviewNames_NoNames_IsRejected()
    {
        var (controller, _) = Create();
        var request = new UploadController.PreviewNamesRequest("My Series", "Manga", null);

        Assert.IsType<BadRequestObjectResult>(controller.PreviewNames(request));
    }

    /// <summary>File entry with a declared length and empty content (no bytes are read for validation).</summary>
    private sealed class BigFile : IFormFile
    {
        private readonly long length;
        public BigFile(string fileName, long length) { FileName = fileName; this.length = length; }
        public string ContentType => "application/octet-stream";
        public string ContentDisposition => null!;
        public IHeaderDictionary Headers => null!;
        public long Length => length;
        public string Name => "files";
        public string FileName { get; }
        public Stream OpenReadStream() => new MemoryStream([]);
        public void CopyTo(Stream target) { }
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
